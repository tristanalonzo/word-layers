using System.Text.Json.Nodes;
using static WordLayers.Engine.Draft;

namespace WordLayers.Engine;

public sealed partial class Editor
{
    // ---------------------------------------------------------------- what the window shows

    /// <summary>Parsed text contents by their JSON text. Only View() uses these, and never changes them.</summary>
    readonly Dictionary<string, JsonObject?> _contentCache = new(StringComparer.Ordinal);

    JsonObject? CachedContent(JsonObject mat)
    {
        if (Json.AsStr(mat["content"]) is not { } raw) return ReadContent(mat);
        if (!_contentCache.TryGetValue(raw, out var content)) _contentCache[raw] = content = ReadContent(mat);
        return content;
    }

    public ProjectView View()
    {
        var texts = Texts();
        if (_contentCache.Count > 4 * texts.Count + 1000) _contentCache.Clear();
        var index = MatIndex();
        var groupOf = GroupIndex();
        var cfg = Json.ObjOrEmpty(Data["canvas_config"]);
        var tracks = new List<TrackView>();
        foreach (var t in TextTracks())
        {
            var clips = new List<ClipView>();
            foreach (var s in Segments(t).OfType<JsonObject>())
            {
                if (!HasTime(s) || Json.AsStr(s["id"]) is not { } id) continue;
                var mat = Json.AsStr(s["material_id"]) is { } mid && texts.TryGetValue(mid, out var m) ? m : new JsonObject();
                var content = CachedContent(mat);
                if (content is null) continue;
                var (x, y) = Pos(s);
                var clip = Json.ObjOrEmpty(s["clip"]);
                clips.Add(new ClipView(
                    id, SegStart(s), SegDur(s), Json.AsStr(content["text"])!, x, y,
                    Json.ToFloat(Json.ObjOrEmpty(clip["scale"])["y"], 1.0),
                    Json.ToFloat(clip["rotation"], 0.0),
                    _locks.Contains(id), groupOf.GetValueOrDefault(id),
                    StyleOf(content, mat, s, index), IsHidden(s)));
            }
            tracks.Add(new TrackView(Json.AsStr(t["id"]), clips));
        }
        var duration = Json.Truthy(Data["duration"]) ? Json.AsInt(Data["duration"]) : 0;
        foreach (var c in tracks.SelectMany(t => t.Clips)) duration = Math.Max(duration, c.End);
        return new ProjectView(
            Path.GetFileName(Project.TrimEnd('\\', '/')), Project, DocLabels, DocIndex,
            Json.Truthy(cfg["width"]) ? (int)Json.AsNum(cfg["width"]) : 1920,
            Json.Truthy(cfg["height"]) ? (int)Json.AsNum(cfg["height"]) : 1080,
            1_000_000 / Frame, duration, tracks, Settings.Clone(), Dirty,
            CanUndo, CanRedo, _clipboard is not null, GlowTemplate() is not null);
    }

    // ---------------------------------------------------------------- split

    /// <summary>One clip per word, back to back. Returns how many clips were split.</summary>
    public SplitResult Split(IEnumerable<string>? ids = null, string? coalesce = null) => Run(coalesce, () =>
    {
        var texts = Texts();
        var index = MatIndex();
        var textList = Materials()["texts"] as JsonArray;
        var chosen = Pick(ids, Segs());
        chosen.ExceptWith(_locks);
        var oldIds = new HashSet<string?>();
        var newIds = new List<string>();
        var count = 0;
        foreach (var track in TextTracks())
        {
            var output = new List<JsonNode?>();
            foreach (var node in Segments(track))
            {
                var seg = node as JsonObject;
                var mat = seg is not null && Json.AsStr(seg["material_id"]) is { } mid ? texts.GetValueOrDefault(mid) : null;
                var content = mat is { Count: > 0 } ? ReadContent(mat) : null;
                var parts = content is { Count: > 0 } ? SplitContent(content) : [];
                if (seg is null || Json.AsStr(seg["id"]) is not { } sid || !chosen.Contains(sid) || parts.Count < 2
                    || SegDur(seg) < parts.Count)
                {
                    output.Add(node);
                    continue;
                }
                var tr = Range(seg);
                var fullText = Json.AsStr(content!["text"])!;
                var n = parts.Count;
                long start = Json.AsInt(tr["start"]), dur0 = Json.AsInt(tr["duration"]);
                var cuts = Enumerable.Range(0, n + 1).Select(i => start + dur0 * i / n).ToList();
                var snapped = new List<long> { cuts[0] };
                snapped.AddRange(cuts.Skip(1).Take(n - 1).Select(c => Snap(c)));
                snapped.Add(cuts[^1]);
                if (snapped.Zip(snapped.Skip(1)).All(p => p.Second > p.First)) cuts = snapped;
                for (var i = 0; i < n; i++)
                {
                    var (word, contentStr) = parts[i];
                    var dur = cuts[i + 1] - cuts[i];
                    var nmat = (JsonObject)mat!.DeepClone();
                    nmat["id"] = NewId();
                    nmat["content"] = contentStr;
                    foreach (var key in nmat.Select(kv => kv.Key).ToList())  // other fields holding a plain copy of the text
                        if (key != "content" && Json.AsStr(nmat[key]) == fullText) nmat[key] = word;
                    textList!.Add(nmat);
                    var nseg = (JsonObject)seg.DeepClone();
                    var ntr = (JsonObject)tr.DeepClone();
                    ntr["start"] = Json.Int(cuts[i]);
                    ntr["duration"] = Json.Int(dur);
                    nseg["id"] = NewId();
                    nseg["material_id"] = nmat["id"]!.DeepClone();
                    nseg["target_timerange"] = ntr;
                    if (nseg["source_timerange"] is JsonObject src) src["duration"] = Json.Int(dur);
                    var refs = new JsonArray();
                    foreach (var r in seg["extra_material_refs"] as JsonArray ?? [])
                    {
                        if (Json.AsStr(r) is { } rid && index.TryGetValue(rid, out var entry))
                        {
                            var c = (JsonObject)entry.Obj.DeepClone();
                            c["id"] = NewId();
                            FitAnimations(c, dur);
                            entry.List.Add(c);
                            refs.Add(c["id"]!.DeepClone());
                        }
                        else refs.Add(r?.DeepClone());
                    }
                    nseg["extra_material_refs"] = refs;
                    output.Add(nseg);
                    newIds.Add(Json.AsStr(nseg["id"])!);
                }
                oldIds.Add(Json.AsStr(mat!["id"]));
                foreach (var r in Json.Strings(seg["extra_material_refs"]))
                    if (index.ContainsKey(r)) oldIds.Add(r);
                count++;
            }
            Json.ReplaceItems(Segments(track), output);
        }
        DropMaterials(oldIds);
        return new SplitResult(count, newIds);
    });

    // ---------------------------------------------------------------- layering

    /// <summary>(sideways, downward) step between stacked words, in transform units.</summary>
    (double Dx, double Dy) LineStep(JsonObject seg, double size)
    {
        var cfg = Json.ObjOrEmpty(Data["canvas_config"]);
        double w = Json.Truthy(cfg["width"]) ? Json.AsNum(cfg["width"]) : 1920;
        double h = Json.Truthy(cfg["height"]) ? Json.AsNum(cfg["height"]) : 1080;
        var scale = Json.ToFloat(Json.ObjOrEmpty(Json.ObjOrEmpty(seg["clip"])["scale"])["y"], 1.0);
        var px = size * Settings.PreviewScale * Math.Min(w, h) / 1080 * scale;
        return (Settings.ShiftX * px / (w / 2), Settings.Gap * px * 1.2 / (h / 2));
    }

    /// <summary>Place a group's unlocked words around the group's base position.</summary>
    void LayoutGroup(Group group, Dictionary<string, (JsonObject Track, JsonObject Seg)> segs,
                     Dictionary<string, JsonObject> texts)
    {
        var ids = group.Ids;
        var firstId = ids.FirstOrDefault(segs.ContainsKey);
        if (firstId is null) return;
        if (Settings.AutoOffset && Settings.Direction == Settings.Horizontal)
        {
            LayoutRow(group, segs, texts);
            return;
        }
        var first = segs[firstId].Seg;
        var mat = Json.AsStr(first["material_id"]) is { } mid && texts.TryGetValue(mid, out var m) ? m : null;
        var content = ReadContent(mat) ?? new JsonObject();
        var styles = content["styles"] is JsonArray { Count: > 0 } sa ? sa : null;
        var st0 = styles?[0] is JsonObject { Count: > 0 } so ? so : null;
        var size = st0 is not null && st0.ContainsKey("size") ? Json.AsNum(st0["size"]) : 15;
        var (dx, dy) = LineStep(first, size);
        var (bx, by) = (group.Base[0], group.Base[1]);
        var mid2 = (ids.Count - 1) / 2.0;
        for (var i = 0; i < ids.Count; i++)
        {
            var sid = ids[i];
            if (!segs.TryGetValue(sid, out var entry) || _locks.Contains(sid)) continue;
            if (Settings.AutoOffset) SetPos(entry.Seg, bx + (i - mid2) * dx, by + (mid2 - i) * dy);
            else SetPos(entry.Seg, bx, by);
        }
    }

    /// <summary>Measures words for side-by-side layering. The window replaces this with real font measuring.</summary>
    public ITextMeasurer Measurer { get; set; } = new ApproxMeasurer();

    /// <summary>Place a group's words side by side, centred on the group's base, each spaced by its own width.</summary>
    void LayoutRow(Group group, Dictionary<string, (JsonObject Track, JsonObject Seg)> segs,
                   Dictionary<string, JsonObject> texts)
    {
        var cfg = Json.ObjOrEmpty(Data["canvas_config"]);
        double w = Json.Truthy(cfg["width"]) ? Json.AsNum(cfg["width"]) : 1920;
        double h = Json.Truthy(cfg["height"]) ? Json.AsNum(cfg["height"]) : 1080;
        var words = new List<(string Id, JsonObject Seg, double Width, double Gap)>();
        foreach (var sid in group.Ids)
        {
            if (!segs.TryGetValue(sid, out var entry)) continue;
            var seg = entry.Seg;
            var mat = Json.AsStr(seg["material_id"]) is { } mid && texts.TryGetValue(mid, out var m) ? m : null;
            var content = ReadContent(mat);
            var text = content is null ? "" : Json.AsStr(content["text"]) ?? "";
            var st0 = content?["styles"] is JsonArray { Count: > 0 } sa && sa[0] is JsonObject so ? so : new JsonObject();
            var size = st0.ContainsKey("size") ? Json.ToFloat(st0["size"], 15) : 15;
            var font = Json.AsStr(Json.ObjOrEmpty(st0["font"])["path"]) ?? "";
            var scale = Json.ToFloat(Json.ObjOrEmpty(Json.ObjOrEmpty(seg["clip"])["scale"])["y"], 1.0);
            var px = size * Settings.PreviewScale * Math.Min(w, h) / 1080 * scale;
            words.Add((sid, seg, Measurer.Width(text, font, px) / (w / 2), Settings.WordGap * px / (w / 2)));
        }
        if (words.Count == 0) return;
        var total = words.Sum(x => x.Width) + words.Take(words.Count - 1).Sum(x => x.Gap);
        var left = group.Base[0] - total / 2;
        foreach (var word in words)
        {
            if (!_locks.Contains(word.Id)) SetPos(word.Seg, left + word.Width / 2, group.Base[1]);
            left += word.Width + word.Gap;
        }
    }

    /// <summary>
    /// Stack runs of short words. Each word still appears at its own time but
    /// stays until the last word of its group ends, on its own track.
    /// </summary>
    public int Layer(IEnumerable<string>? ids = null, string? coalesce = null) => Run(coalesce, () =>
    {
        var texts = Texts();
        var segs = Segs();
        var chosen = Pick(ids, segs);
        chosen.ExceptWith(_locks);
        var groupOf = GroupIndex();
        var made = 0;

        bool ShortWord(JsonObject seg)
        {
            if (Json.AsStr(seg["id"]) is not { } id || !chosen.Contains(id) || groupOf.ContainsKey(id)) return false;
            var mat = Json.AsStr(seg["material_id"]) is { } mid && texts.TryGetValue(mid, out var m) ? m : null;
            var content = ReadContent(mat);
            var words = content is null ? [] : SplitWords(Json.AsStr(content["text"])!);
            return words.Count == 1 && Letters(words[0]) is var n && n > 0 && n <= Settings.ShortMax;
        }

        // Time spans already taken on each track, so overlap checks do not re-read the draft.
        // Only tracks above the current base track are ever checked, and words only move up.
        var taken = new Dictionary<JsonObject, List<(long Start, long End)>>(ReferenceEqualityComparer.Instance);
        List<(long Start, long End)> Taken(JsonObject t)
        {
            if (!taken.TryGetValue(t, out var list))
                taken[t] = list = Segments(t).Where(HasTime).Cast<JsonObject>().Select(s => (SegStart(s), SegEnd(s))).ToList();
            return list;
        }
        bool IsFree(JsonObject t, long start, long end)
        {
            foreach (var (s, e) in Taken(t))
                if (s < end && e > start) return false;
            return true;
        }

        var tracks = TracksArr();
        foreach (var baseTrack in TextTracks())
        {
            taken.Remove(baseTrack);
            var ordered = Segments(baseTrack).Where(HasTime).Cast<JsonObject>().OrderBy(SegStart).ToList();
            var runs = new List<List<JsonObject>>();
            var run = new List<JsonObject>();
            foreach (var s in ordered)
            {
                var touching = run.Count > 0 && Math.Abs(SegStart(s) - SegEnd(run[^1])) <= Frame * 1.5;
                var isShort = ShortWord(s);
                if (isShort && (run.Count == 0 || touching))
                {
                    run.Add(s);
                    continue;
                }
                runs.Add(run);
                run = isShort ? [s] : [];
            }
            runs.Add(run);

            foreach (var r in runs)
            {
                if (r.Count < 2) continue;
                var pos = 0;
                foreach (var size in ChunkSizes(r.Count, Math.Max(2, Settings.GroupMax)))
                {
                    var members = r.Skip(pos).Take(size).ToList();
                    pos += size;
                    if (members.Count < 2) continue;
                    var end = SegEnd(members[^1]);
                    var (px, py) = Pos(members[0]);
                    var group = new Group
                    {
                        Ids = members.Select(mm => Json.AsStr(mm["id"])!).ToList(),
                        Base = [px, py],
                        Track = Json.AsStr(baseTrack["id"]),
                        Ends = members.ToDictionary(mm => Json.AsStr(mm["id"])!, SegEnd),
                    };
                    foreach (var mm in members) Range(mm)["duration"] = Json.Int(end - SegStart(mm));
                    // every later word goes one track higher than the word before it
                    var at = TrackIndex(tracks, baseTrack);
                    foreach (var mm in members.Skip(1))
                    {
                        JsonObject? target = null;
                        for (var i = at + 1; i < tracks.Count; i++)
                        {
                            if (tracks[i] is JsonObject t && Json.AsStr(t["type"]) == "text"
                                && IsFree(t, SegStart(mm), end))
                            {
                                target = t;
                                break;
                            }
                        }
                        target ??= NewTextTrack(baseTrack);
                        MoveToTrack(mm, baseTrack, target);
                        Taken(target).Add((SegStart(mm), end));
                        at = TrackIndex(tracks, target);
                    }
                    var gid = NewId()[..8];
                    _groups[gid] = group;
                    foreach (var id in group.Ids) groupOf.TryAdd(id, gid);
                    LayoutGroup(group, segs, texts);
                    made++;
                }
            }
        }
        return made;
    });

    /// <summary>Undo layering: words go back to back on their original track.</summary>
    public int Unlayer(IEnumerable<string>? ids = null, string? coalesce = null) => Run(coalesce, () =>
    {
        var segs = Segs();
        var chosen = Pick(ids, segs);
        var count = 0;
        foreach (var (gid, g) in _groups.ToList())
        {
            if (!g.Ids.Any(chosen.Contains)) continue;
            var baseTrack = TextTracks().FirstOrDefault(t => Json.AsStr(t["id"]) == g.Track);
            var free = g.Ids.Where(sid => segs.ContainsKey(sid) && !_locks.Contains(sid)).ToList();
            foreach (var sid in free)  // first give every word its own time span back
            {
                var seg = segs[sid].Seg;
                var end = g.Ends.GetValueOrDefault(sid, 0);
                if (end > SegStart(seg)) Range(seg)["duration"] = Json.Int(end - SegStart(seg));
                SetPos(seg, g.Base[0], g.Base[1]);
            }
            foreach (var sid in free)  // then return it to the original track if there is room
            {
                var (track, seg) = segs[sid];
                if (baseTrack is not null && Free(baseTrack, SegStart(seg), SegEnd(seg), [sid]))
                    MoveToTrack(seg, track, baseTrack);
            }
            _groups.Remove(gid);
            count++;
        }
        return count;
    });

    /// <summary>Re-place every group using the current offset settings.</summary>
    public int Relayout(string? coalesce = null) => Run(coalesce, () =>
    {
        var segs = Segs();
        var texts = Texts();
        foreach (var g in _groups.Values) LayoutGroup(g, segs, texts);
        return _groups.Count;
    });

    /// <summary>Change settings from a patch of snake_case keys. Re-lays groups if their layout changed.</summary>
    public void SetSettings(JsonObject? patch)
    {
        var before = Settings.LayoutKey;
        var next = Settings.Clone();
        next.Apply(patch);
        next.Clamp();
        Settings = next;
        Files.SaveSettings(Settings);
        if (_groups.Count > 0 && before != Settings.LayoutKey) Relayout("relayout");
    }

    // ---------------------------------------------------------------- manual edits

    /// <summary>Move or trim one clip. trackId may be another text track or "new". Locked clips are refused.</summary>
    public void SetTime(string segId, long? start = null, long? dur = null, string? trackId = null,
                        string? coalesce = null)
    {
        var segs = Segs();
        if (!segs.TryGetValue(segId, out var entry)) throw new EditException("That clip no longer exists.");
        if (_locks.Contains(segId)) throw new EditException("This clip is locked. Unlock it first (L).");
        RunSmall(coalesce, [entry.Seg], [], () =>
        {
            var (track, seg) = entry;
            var tr = Range(seg);
            var s = Math.Max(0, start ?? Json.AsInt(tr["start"]));
            var d = Math.Max((long)Frame, dur ?? Json.AsInt(tr["duration"]));
            JsonObject target;
            if (trackId == "new") target = NewTextTrack(track);
            else if (trackId is null || trackId == Json.AsStr(track["id"])) target = track;
            else target = TextTracks().FirstOrDefault(t => Json.AsStr(t["id"]) == trackId)
                          ?? throw new EditException("That track no longer exists.");
            if (!Free(target, s, s + d, [segId])) throw new EditException("Clips on the same track cannot overlap.");
            tr["start"] = Json.Int(s);
            tr["duration"] = Json.Int(d);
            if (seg["source_timerange"] is JsonObject src) src["duration"] = Json.Int(d);
            MoveToTrack(seg, track, target);
        });
    }

    /// <summary>Slide several clips together along the timeline. Locked clips are skipped. Returns the number of clips actually moved.</summary>
    public int ShiftTime(IEnumerable<string>? ids, long delta, string? coalesce = null)
    {
        var segs = Segs();
        var moving = Pick(ids, segs);
        moving.ExceptWith(_locks);
        var touchedSegs = moving.Select(sid => segs[sid].Seg).ToList();
        return RunSmall(coalesce, touchedSegs, [], () =>
        {
            foreach (var sid in moving)
                if (SegStart(segs[sid].Seg) + delta < 0) throw new EditException("Cannot move before the start of the timeline.");
            foreach (var sid in moving)
                Range(segs[sid].Seg)["start"] = Json.Int(SegStart(segs[sid].Seg) + delta);
            foreach (var sid in moving)
            {
                var (track, seg) = segs[sid];
                if (!Free(track, SegStart(seg), SegEnd(seg), moving))
                    throw new EditException("Clips on the same track cannot overlap.");
            }
            return moving.Count;
        });
    }

    /// <summary>Move clips on screen. Locked clips are skipped. Returns the number of clips actually moved.</summary>
    public int NudgePos(IEnumerable<string>? ids, double dx, double dy, string? coalesce = null)
    {
        var segs = Segs();
        var chosen = Pick(ids, segs);
        chosen.ExceptWith(_locks);
        var touchedSegs = chosen.Select(sid => segs[sid].Seg).ToList();
        return RunSmall(coalesce, touchedSegs, [], () =>
        {
            foreach (var (sid, (_, seg)) in segs)
            {
                if (!chosen.Contains(sid)) continue;
                var (x, y) = Pos(seg);
                SetPos(seg, x + dx, y + dy);
            }
            return chosen.Count;
        });
    }

    /// <summary>Change a clip's text. Locked clips are refused.</summary>
    public void SetText(string segId, string text, string? coalesce = null)
    {
        var segs = Segs();
        text = Strip(text);
        if (!segs.TryGetValue(segId, out var entry) || text.Length == 0) throw new EditException("Text cannot be empty.");
        if (_locks.Contains(segId)) throw new EditException("This clip is locked. Unlock it first (L).");
        var mat = Json.AsStr(entry.Seg["material_id"]) is { } mid ? Texts().GetValueOrDefault(mid) : null;
        if (mat is null) throw new EditException("This clip's text cannot be edited here.");
        RunSmall(coalesce, [], [mat], () =>
        {
            var content = mat is { Count: > 0 } ? ReadContent(mat) : null;
            if (content is null) throw new EditException("This clip's text cannot be edited here.");
            var old = Json.AsStr(content["text"])!;
            var styles = (content["styles"] as JsonArray ?? []).Where(ValidRange).Cast<JsonObject>().ToList();
            var measure = DetectUnit(old, styles);
            content["text"] = text;
            if (styles.Count > 0)
            {
                styles[0]["range"] = new JsonArray(Json.Int(0), Json.Int(measure(text)));
                var keep = styles[0];
                Json.Detach(keep);
                content["styles"] = new JsonArray(keep);
            }
            mat!["content"] = Json.Dumps(content);
            foreach (var key in mat.Select(kv => kv.Key).ToList())
                if (key != "content" && old.Length > 0 && Json.AsStr(mat[key]) == old) mat[key] = text;
        });
    }

    /// <summary>Remove clips. Locked clips are skipped. Returns the number of clips actually deleted.</summary>
    public int Delete(IEnumerable<string>? ids, string? coalesce = null) => Run(coalesce, () =>
    {
        var segs = Segs();
        var chosen = Pick(ids, segs);
        chosen.ExceptWith(_locks);
        var gone = new List<string?>();
        foreach (var sid in chosen)
        {
            var (track, seg) = segs[sid];
            Segments(track).Remove(seg);
            gone.Add(Json.AsStr(seg["material_id"]));
            gone.AddRange(Json.Strings(seg["extra_material_refs"]));
        }
        DropMaterials(gone);
        return chosen.Count;
    });

    /// <summary>
    /// CapCut's disable/enable: the segment's own "visible" field (CapCut 9.7.1 sets it to false and changes
    /// nothing else; seen by comparing a draft saved with one text clip enabled and then disabled).
    /// </summary>
    static bool IsHidden(JsonObject seg) => seg["visible"] is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.False;

    /// <summary>Disable or enable clips. With no value: enable if all are disabled, else disable. Locked clips are skipped.</summary>
    public VisibleResult SetVisible(IEnumerable<string>? ids, bool? value = null, string? coalesce = null)
    {
        var segs = Segs();
        var chosen = Pick(ids, segs);
        chosen.ExceptWith(_locks);
        var touchedSegs = chosen.Select(sid => segs[sid].Seg).ToList();
        return RunSmall(coalesce, touchedSegs, [], () =>
        {
            var v = value ?? (chosen.Count > 0 && chosen.All(sid => IsHidden(segs[sid].Seg)));
            foreach (var sid in chosen)
            {
                var seg = segs[sid].Seg;
                if (v && seg["visible"] is null) continue;
                seg["visible"] = v;
            }
            return new VisibleResult(v, chosen.Count);
        });
    }

    /// <summary>Lock or unlock clips. With no value: unlock if all are locked, else lock.</summary>
    public LockResult Lock(IEnumerable<string>? ids, bool? value = null, string? coalesce = null)
    {
        var chosen = Pick(ids, Segs());
        return RunSmall(coalesce, [], [], () =>
        {
            var v = value ?? !(chosen.Count > 0 && chosen.IsSubsetOf(_locks));
            if (v) _locks.UnionWith(chosen);
            else _locks.ExceptWith(chosen);
            return new LockResult(v, chosen.Count);
        });
    }
}
