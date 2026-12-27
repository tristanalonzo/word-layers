using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using static WordLayers.Engine.Draft;

namespace WordLayers.Engine;

/// <summary>A layered group: words that stay on screen together, one track each.</summary>
public sealed class Group
{
    public List<string> Ids { get; init; } = [];
    public double[] Base { get; set; } = [0, 0];
    public string? Track { get; init; }
    public Dictionary<string, long> Ends { get; init; } = [];

    public Group Clone() => new() { Ids = [.. Ids], Base = [.. Base], Track = Track, Ends = new(Ends) };

    public JsonObject ToJson() => new()
    {
        ["ids"] = new JsonArray(Ids.Select(i => (JsonNode)Json.Str(i)).ToArray()),
        ["base"] = new JsonArray(Json.Float(Base[0]), Json.Float(Base[1])),
        ["track"] = Track is null ? null : Json.Str(Track),
        ["ends"] = new JsonObject(Ends.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)Json.Int(kv.Value)))),
    };
}

/// <summary>
/// Reads a CapCut desktop project (draft_content.json, or draft_info.json on a Mac), edits its text clips and
/// writes it back. No UI code lives here.
///
/// Times are microseconds. Positions are CapCut "transform" units: x is in half
/// canvas widths, y in half canvas heights, y pointing up.
/// </summary>
public sealed partial class Editor
{
    public const int UndoLimit = 50;

    /// <summary>Fields of a text material that belong to the words, not to the look.</summary>
    static readonly HashSet<string> NotStyle =
    [
        "id", "content", "base_content", "words", "current_words", "name", "recognize_task_id", "recognize_text",
        "recognize_model", "punc_model", "recognize_type", "text_to_audio_ids", "group_id", "relevance_segment",
        "ssml_content", "translate_original_text", "type", "sub_type",
    ];

    public string Project { get; }
    public int DocIndex { get; }
    public IReadOnlyList<string> DocLabels { get; }
    public Settings Settings { get; private set; }
    public bool Dirty { get; private set; }
    public JsonObject Data { get; private set; }
    public IReadOnlyCollection<string> Locks => _locks;
    public IReadOnlyDictionary<string, Group> Groups => _groups;
    public IReadOnlyList<string> FilesInDoc => _files;

    readonly List<string> _files;
    readonly Dictionary<string, string> _hashes;
    HashSet<string> _locks = [];
    Dictionary<string, Group> _groups = [];
    readonly List<IUndoEntry> _undo = [], _redo = [];
    string? _lastKey;
    long _lastTicks;
    Clipboard? _clipboard;
    JsonObject? _glowSaved;
    readonly bool _triIsIndex;

    interface IUndoEntry { }
    sealed record Snapshot(JsonObject Data, HashSet<string> Locks, Dictionary<string, Group> Groups) : IUndoEntry;
    sealed record Clipboard(JsonObject Style, JsonObject Fields, JsonObject? Glow);

    sealed class Patch : IUndoEntry
    {
        public Dictionary<JsonObject, JsonObject> Segs { get; init; } = [];
        public Dictionary<JsonObject, JsonObject> Mats { get; init; } = [];
        public List<JsonNode?> Tracks { get; init; } = [];
        public Dictionary<JsonObject, List<JsonNode?>> SegLists { get; init; } = [];
        public Dictionary<JsonObject, (bool HasRender, JsonNode? Render, bool HasTrack, JsonNode? Track)> Indexes { get; set; } = [];
        public bool HadDuration { get; set; }
        public JsonNode? Duration { get; set; }
        public HashSet<string> Locks { get; init; } = [];
        public Dictionary<string, Group> Groups { get; init; } = [];
    }

    public Editor(string project, int docIndex = 0, Settings? settings = null)
    {
        Project = File.Exists(project) ? Path.GetDirectoryName(Path.GetFullPath(project))! : project;
        if (!Directory.Exists(Project)) throw new EditException($"Folder not found: {Project}");
        Settings = settings?.Clone() ?? Files.LoadSettings();
        var docs = Files.LoadDocuments(Project);
        if (docs.Count == 0)
            throw new EditException($"No readable {Files.DraftNameIn(Project)} in this folder. " +
                                    "The project may be encrypted by this CapCut version.");
        DocLabels = docs.Select(d => d.Label).ToList();
        DocIndex = Math.Max(0, Math.Min(docIndex, docs.Count - 1));
        var doc = docs[DocIndex];
        _files = doc.Files;
        _hashes = doc.Hashes;
        Data = doc.Data;
        LoadState();
        // Glow needs a real effect from CapCut to copy. Remember the first one seen.
        _glowSaved = Files.LoadGlowTemplate();
        var here = Materials()["effects"] is JsonArray fx ? fx.FirstOrDefault(Files.IsGlow) : null;
        if (here is not null && _glowSaved is null)
        {
            _glowSaved = (JsonObject)here.DeepClone();
            Files.SaveGlowTemplate(_glowSaved);
        }
        // CapCut seems to store each track's position in its clips; keep that up
        // to date only if this project really follows the pattern.
        _triIsIndex = true;
        var tracks = TracksArr();
        for (var i = 0; i < tracks.Count; i++)
        {
            if (tracks[i] is not JsonObject t) continue;
            foreach (var s in (t["segments"] as JsonArray ?? []).OfType<JsonObject>())
                if (s.ContainsKey("track_render_index") && !(Json.IsNum(s["track_render_index"]) && Json.AsNum(s["track_render_index"]) == i))
                    _triIsIndex = false;
        }
    }

    // ---------------------------------------------------------------- lookups

    public double Frame
    {
        get
        {
            var fps = Data["fps"];
            return Json.IsNum(fps) && Json.AsNum(fps) > 0 ? 1_000_000 / Json.AsNum(fps) : 1_000_000 / 30.0;
        }
    }

    JsonArray TracksArr() => (JsonArray)Data["tracks"]!;

    JsonObject Materials() => Data["materials"] as JsonObject ?? new JsonObject();

    List<JsonObject> TextTracks() =>
        TracksArr().OfType<JsonObject>()
                   .Where(t => Json.AsStr(t["type"]) == "text" && t["segments"] is JsonArray)
                   .ToList();

    static JsonArray Segments(JsonObject track) => (JsonArray)track["segments"]!;

    Dictionary<string, JsonObject> Texts()
    {
        var d = new Dictionary<string, JsonObject>();
        if (Materials()["texts"] is JsonArray texts)
            foreach (var m in texts.OfType<JsonObject>())
                if (Json.AsStr(m["id"]) is { } id) d[id] = m;
        // Python keys texts by m.get("id") including None; materials without a string id are never looked up
        return d;
    }

    Dictionary<string, (JsonArray List, JsonObject Obj)> MatIndex()
    {
        var index = new Dictionary<string, (JsonArray, JsonObject)>();
        foreach (var (_, lst) in Materials())
            if (lst is JsonArray a)
                foreach (var obj in a.OfType<JsonObject>())
                    if (Json.AsStr(obj["id"]) is { } id) index[id] = (a, obj);
        return index;
    }

    /// <summary>{segment id: (track, segment)} for every usable text clip, in timeline order.</summary>
    Dictionary<string, (JsonObject Track, JsonObject Seg)> Segs()
    {
        var d = new Dictionary<string, (JsonObject, JsonObject)>();
        foreach (var t in TextTracks())
            foreach (var s in Segments(t).OfType<JsonObject>())
                if (Json.AsStr(s["id"]) is { } id && HasTime(s)) d[id] = (t, s);
        return d;
    }

    static HashSet<string> Pick(IEnumerable<string>? ids, Dictionary<string, (JsonObject, JsonObject)> segs) =>
        ids is null ? [.. segs.Keys] : [.. ids.Where(segs.ContainsKey)];

    Dictionary<string, string> GroupIndex()
    {
        var d = new Dictionary<string, string>();
        foreach (var (gid, g) in _groups)
            foreach (var id in g.Ids)
                d.TryAdd(id, gid);
        return d;
    }

    static (double X, double Y) Pos(JsonObject seg)
    {
        var tf = Json.ObjOrEmpty(Json.ObjOrEmpty(seg["clip"])["transform"]);
        return (Json.ToFloat(tf["x"], 0.0), Json.ToFloat(tf["y"], 0.0));
    }

    static void SetPos(JsonObject seg, double x, double y)
    {
        var clip = Json.SetDefaultObj(seg, "clip");
        clip["transform"] = new JsonObject { ["x"] = Json.Float(x), ["y"] = Json.Float(y) };
    }

    long Snap(double t) => (long)PyRound(PyRound(t / Frame) * Frame);

    // ---------------------------------------------------------------- undo

    Snapshot TakeSnapshot() =>
        new((JsonObject)Data.DeepClone(), [.. _locks], _groups.ToDictionary(kv => kv.Key, kv => kv.Value.Clone()));

    /// <summary>Take ownership of the snapshot's objects; it must not be used again after this.</summary>
    void Adopt(Snapshot s)
    {
        Data = s.Data;
        _locks = s.Locks;
        _groups = s.Groups;
    }

    Patch Capture(IReadOnlyCollection<JsonObject> touchedSegs, IReadOnlyCollection<JsonObject> touchedMats)
    {
        var patch = new Patch
        {
            Segs = touchedSegs.ToDictionary(s => s, s => (JsonObject)s.DeepClone()),
            Mats = touchedMats.ToDictionary(m => m, m => (JsonObject)m.DeepClone()),
            Tracks = [.. TracksArr()],
            Locks = [.. _locks],
            Groups = _groups.ToDictionary(kv => kv.Key, kv => kv.Value.Clone()),
        };
        var allSegs = new Dictionary<JsonObject, (bool, JsonNode?, bool, JsonNode?)>(ReferenceEqualityComparer.Instance);
        foreach (var t in TracksArr().OfType<JsonObject>())
        {
            if (t["segments"] is not JsonArray sa) continue;
            foreach (var s in sa.OfType<JsonObject>())
            {
                var hasRi = s.ContainsKey("render_index");
                var ri = hasRi ? s["render_index"]?.DeepClone() : null;
                var hasTri = s.ContainsKey("track_render_index");
                var tri = hasTri ? s["track_render_index"]?.DeepClone() : null;
                allSegs[s] = (hasRi, ri, hasTri, tri);
            }
        }
        patch.Indexes = allSegs;
        foreach (var t in TracksArr().OfType<JsonObject>())
            if (t["segments"] is JsonArray sa)
                patch.SegLists[t] = [.. sa];
        patch.HadDuration = Data.ContainsKey("duration");
        patch.Duration = patch.HadDuration ? Data["duration"]?.DeepClone() : null;
        return patch;
    }

    void Apply(Patch patch)
    {
        foreach (var (seg, saved) in patch.Segs)
        {
            var keys = seg.Select(kv => kv.Key).ToList();
            foreach (var k in keys) seg.Remove(k);
            foreach (var (k, v) in saved) seg[k] = v?.DeepClone();
        }
        foreach (var (mat, saved) in patch.Mats)
        {
            var keys = mat.Select(kv => kv.Key).ToList();
            foreach (var k in keys) mat.Remove(k);
            foreach (var (k, v) in saved) mat[k] = v?.DeepClone();
        }
        var tracks = TracksArr();
        var currentTracks = tracks.OfType<JsonObject>().ToList();
        foreach (var t in currentTracks)
            if (t["segments"] is JsonArray sa) sa.Clear();
        foreach (var (t, _) in patch.SegLists)
            if (t["segments"] is JsonArray sa) sa.Clear();
        tracks.Clear();
        foreach (var t in patch.Tracks) tracks.Add(t);
        foreach (var (t, segs) in patch.SegLists)
        {
            var arr = Segments(t);
            foreach (var s in segs) arr.Add(s);
        }
        foreach (var (seg, (hasRi, ri, hasTri, tri)) in patch.Indexes)
        {
            if (hasRi) seg["render_index"] = ri?.DeepClone();
            else seg.Remove("render_index");
            if (hasTri) seg["track_render_index"] = tri?.DeepClone();
            else seg.Remove("track_render_index");
        }
        if (patch.HadDuration) Data["duration"] = patch.Duration?.DeepClone();
        else Data.Remove("duration");
        _locks = [.. patch.Locks];
        _groups = patch.Groups.ToDictionary(kv => kv.Key, kv => kv.Value.Clone());
    }

    /// <summary>Run an edit: undoable, rolled back on error, marks the project unsaved.</summary>
    T Run<T>(string? coalesce, Func<T> body)
    {
        var now = Stopwatch.GetTimestamp();
        var canMerge = coalesce is not null && coalesce == _lastKey
                       && Stopwatch.GetElapsedTime(_lastTicks, now) < TimeSpan.FromSeconds(1.5);
        var merging = canMerge && _undo.Count > 0 && _undo[^1] is Snapshot;

        var snap = new Snapshot(Data, _locks, _groups);
        Data = (JsonObject)Data.DeepClone();
        _locks = [.. _locks];
        _groups = _groups.ToDictionary(kv => kv.Key, kv => kv.Value.Clone());
        T result;
        try
        {
            result = body();
            Tidy();
        }
        catch
        {
            Adopt(snap);
            throw;
        }
        if (!merging)
        {
            _undo.Add(snap);
            if (_undo.Count > UndoLimit) _undo.RemoveRange(0, _undo.Count - UndoLimit);
        }
        _lastKey = coalesce;
        _lastTicks = now;
        _redo.Clear();
        Dirty = true;
        return result;
    }

    void Run(string? coalesce, Action body) => Run<object?>(coalesce, () => { body(); return null; });

    T RunSmall<T>(string? coalesce, IReadOnlyCollection<JsonObject> touchedSegs,
                  IReadOnlyCollection<JsonObject> touchedMats, Func<T> body)
    {
        var now = Stopwatch.GetTimestamp();
        var canMerge = coalesce is not null && coalesce == _lastKey
                       && Stopwatch.GetElapsedTime(_lastTicks, now) < TimeSpan.FromSeconds(1.5);
        var merging = false;
        if (canMerge && _undo.Count > 0 && _undo[^1] is Patch top)
        {
            var allInTop = touchedSegs.All(top.Segs.ContainsKey) && touchedMats.All(top.Mats.ContainsKey);
            merging = allInTop;
        }

        var patch = Capture(touchedSegs, touchedMats);
        T result;
        try
        {
            result = body();
            Tidy();
        }
        catch
        {
            Apply(patch);
            throw;
        }
        if (!merging)
        {
            _undo.Add(patch);
            if (_undo.Count > UndoLimit) _undo.RemoveRange(0, _undo.Count - UndoLimit);
        }
        _lastKey = coalesce;
        _lastTicks = now;
        _redo.Clear();
        Dirty = true;
        return result;
    }

    void RunSmall(string? coalesce, IReadOnlyCollection<JsonObject> touchedSegs,
                  IReadOnlyCollection<JsonObject> touchedMats, Action body) =>
        RunSmall<object?>(coalesce, touchedSegs, touchedMats, () => { body(); return null; });

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public void Undo()
    {
        if (_undo.Count == 0) return;
        var entry = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        switch (entry)
        {
            case Snapshot snap:
                _redo.Add(new Snapshot(Data, _locks, _groups));
                Adopt(snap);
                break;
            case Patch patch:
                var inverse = Capture([.. patch.Segs.Keys], [.. patch.Mats.Keys]);
                Apply(patch);
                _redo.Add(inverse);
                break;
        }
        Dirty = true;
        _lastKey = null;
    }

    public void Redo()
    {
        if (_redo.Count == 0) return;
        var entry = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        switch (entry)
        {
            case Snapshot snap:
                _undo.Add(new Snapshot(Data, _locks, _groups));
                Adopt(snap);
                break;
            case Patch patch:
                var inverse = Capture([.. patch.Segs.Keys], [.. patch.Mats.Keys]);
                Apply(patch);
                _undo.Add(inverse);
                break;
        }
        Dirty = true;
        _lastKey = null;
    }

    // ---------------------------------------------------------------- housekeeping

    /// <summary>Keep the draft consistent after an edit.</summary>
    void Tidy()
    {
        var tracks = TracksArr();
        // CapCut removes empty tracks itself; do the same for text tracks.
        var keep = tracks.Where(t => !(t is JsonObject o && Json.AsStr(o["type"]) == "text"
                                       && o["segments"] is JsonArray { Count: 0 })).ToList();
        if (keep.Count != tracks.Count) Json.ReplaceItems(tracks, keep);
        long? prev = null;
        for (var i = 0; i < tracks.Count; i++)
        {
            if (tracks[i] is not JsonObject t || t["segments"] is not JsonArray segArr) continue;
            if (Json.AsStr(t["type"]) == "text")
            {
                var segs = segArr.Where(HasTime).Cast<JsonObject>().ToList();
                var sorted = segArr.OrderBy(s => HasTime(s) ? SegStart((JsonObject)s!) : 0).ToList(); // stable
                if (!sorted.SequenceEqual(segArr)) Json.ReplaceItems(segArr, sorted);
                // later text tracks must render above earlier ones
                var vals = segs.Where(s => Json.IsInt(s["render_index"])).Select(s => Json.AsInt(s["render_index"])).ToList();
                var want = vals.Count > 0 ? vals.Min() : 14000;
                if (prev is not null && want <= prev) want = prev.Value + 1;
                foreach (var s in segs)
                    if (s.ContainsKey("render_index")) s["render_index"] = Json.Int(want);
                prev = want;
            }
            if (_triIsIndex)
                foreach (var s in segArr.OfType<JsonObject>())
                    if (s.ContainsKey("track_render_index")) s["track_render_index"] = Json.Int(i);
        }
        var alive = Segs();
        _locks.IntersectWith(alive.Keys);
        foreach (var gid in _groups.Keys.ToList())
            if (_groups[gid].Ids.Count(alive.ContainsKey) < 2) _groups.Remove(gid);
        long end = 0;
        foreach (var t in tracks.OfType<JsonObject>())
            foreach (var s in (t["segments"] as JsonArray ?? []).Where(HasTime).Cast<JsonObject>())
                end = Math.Max(end, SegEnd(s));
        if (Json.IsInt(Data["duration"]) && end > Json.AsInt(Data["duration"])) Data["duration"] = Json.Int(end);
    }

    static bool Free(JsonObject track, long start, long end, ICollection<string>? ignore = null) =>
        !Segments(track).Where(HasTime).Cast<JsonObject>().Any(s =>
            !(Json.AsStr(s["id"]) is { } id && ignore is not null && ignore.Contains(id))
            && SegStart(s) < end && SegEnd(s) > start);

    JsonObject NewTextTrack(JsonObject like)
    {
        var track = new JsonObject();
        foreach (var (k, v) in like)
            if (k != "segments") track[k] = v?.DeepClone();
        track["id"] = NewId();
        track["segments"] = new JsonArray();
        if (track.ContainsKey("name")) track["name"] = "";
        var tracks = TracksArr();
        var last = -1;
        for (var i = 0; i < tracks.Count; i++)
            if (tracks[i] is JsonObject t && Json.AsStr(t["type"]) == "text") last = i;
        tracks.Insert(last + 1, track);
        return track;
    }

    static void MoveToTrack(JsonObject seg, JsonObject src, JsonObject dst)
    {
        if (ReferenceEquals(src, dst)) return;
        Segments(src).Remove(seg);
        Segments(dst).Add(seg);
    }

    /// <summary>Delete materials that no clip uses any more.</summary>
    void DropMaterials(IEnumerable<string?> ids)
    {
        var used = new HashSet<string?>();
        foreach (var t in TracksArr().OfType<JsonObject>())
            foreach (var s in (t["segments"] as JsonArray ?? []).OfType<JsonObject>())
            {
                used.Add(Json.AsStr(s["material_id"]));
                used.UnionWith(Json.Strings(s["extra_material_refs"]));
            }
        var index = MatIndex();
        foreach (var mid in ids.Distinct())
            if (mid is not null && !used.Contains(mid) && index.TryGetValue(mid, out var entry))
                entry.List.Remove(entry.Obj);
    }

    static int TrackIndex(JsonArray tracks, JsonObject track)
    {
        for (var i = 0; i < tracks.Count; i++)
            if (ReferenceEquals(tracks[i], track)) return i;
        return -1;
    }

    // ---------------------------------------------------------------- disk

    string StatePath() => Path.Combine(Project, Files.StateName);

    void LoadState()
    {
        JsonObject? state;
        try { state = Json.ParseBytes(File.ReadAllBytes(StatePath())) as JsonObject; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
                                    or DecoderFallbackException) { return; }
        if (state is null) return;
        var segs = Segs();
        _locks = [.. Json.Strings(state["locks"]).Where(segs.ContainsKey)];
        if (state["groups"] is not JsonObject groups) return;
        foreach (var (gid, gn) in groups)
        {
            if (gn is not JsonObject g || g["ids"] is not JsonArray ids || g["base"] is not JsonArray { Count: 2 } b)
                continue;
            var idList = Json.Strings(ids).ToList();
            if (idList.Count(segs.ContainsKey) < 2) continue;
            var ends = new Dictionary<string, long>();
            if (g["ends"] is JsonObject e)
                foreach (var (k, v) in e)
                    if (Json.IsNum(v)) ends[k] = (long)Json.AsNum(v);
            _groups[gid] = new Group
            {
                Ids = idList,
                Base = [Json.ToFloat(b[0], 0), Json.ToFloat(b[1], 0)],
                Track = Json.AsStr(g["track"]),
                Ends = ends,
            };
        }
    }

    public bool ChangedOnDisk()
    {
        foreach (var f in _files)
        {
            try
            {
                if (Files.Sha256(File.ReadAllBytes(f)) != _hashes.GetValueOrDefault(f)) return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return true;
            }
        }
        return false;
    }

    public SaveResult Save(bool force = false, bool openOk = false)
    {
        if (!openOk && Files.CapCutRunning()) throw new EditException("CAPCUT: CapCut is open.");
        if (!force && ChangedOnDisk())
            throw new EditException("CHANGED: The project was changed outside this window since it was opened.");
        var backup = Files.Backup(Project);
        var bytes = new UTF8Encoding(false).GetBytes(Json.Dumps(Data));
        var hash = Files.Sha256(bytes);
        foreach (var f in _files)
        {
            var tmp = f + ".tmp_wordlayers";
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, f, overwrite: true);
            _hashes[f] = hash;
        }
        var state = new JsonObject
        {
            ["locks"] = new JsonArray(_locks.Order(StringComparer.Ordinal).Select(l => (JsonNode)Json.Str(l)).ToArray()),
            ["groups"] = new JsonObject(_groups.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value.ToJson()))),
        };
        File.WriteAllText(StatePath(), Json.DumpsIndented(state), new UTF8Encoding(false));
        Dirty = false;
        return new SaveResult(Path.GetFileName(backup), _files.Count);
    }
}
