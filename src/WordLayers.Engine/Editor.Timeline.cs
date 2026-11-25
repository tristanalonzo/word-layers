using System.Text.Json.Nodes;
using static WordLayers.Engine.Draft;

namespace WordLayers.Engine;

// Timeline edits added in the C# version: moving a selection, cutting and trimming at the playhead.
public sealed partial class Editor
{
    /// <summary>
    /// Move several clips together: the same time offset for all, and the same number of
    /// text tracks up (positive) or down (negative). New tracks are added on top when needed.
    /// Locked clips are skipped. Returns the number of clips actually moved.
    /// </summary>
    public int MoveClips(IEnumerable<string>? ids, long deltaTime, int trackDelta = 0, string? coalesce = null)
    {
        var segs = Segs();
        var moving = Pick(ids, segs);
        moving.ExceptWith(_locks);
        var touchedSegs = moving.Select(sid => segs[sid].Seg).ToList();
        return RunSmall(coalesce, touchedSegs, [], () =>
        {
            if (moving.Count == 0) return 0;
            var textTracks = TextTracks();
            var plan = new List<(JsonObject Seg, JsonObject From, int To)>();
            foreach (var (sid, (track, seg)) in segs)
            {
                if (!moving.Contains(sid)) continue;
                if (SegStart(seg) + deltaTime < 0) throw new EditException("Cannot move before the start of the timeline.");
                var to = textTracks.FindIndex(t => ReferenceEquals(t, track)) + trackDelta;
                if (to < 0) throw new EditException("Cannot move below the bottom text track.");
                plan.Add((seg, track, to));
            }
            var needed = plan.Max(p => p.To) + 1 - textTracks.Count;
            for (var i = 0; i < needed; i++) textTracks.Add(NewTextTrack(textTracks[^1]));
            foreach (var (seg, from, to) in plan)
            {
                Range(seg)["start"] = Json.Int(SegStart(seg) + deltaTime);
                MoveToTrack(seg, from, textTracks[to]);
            }
            foreach (var (seg, _, to) in plan)
                if (!Free(textTracks[to], SegStart(seg), SegEnd(seg), moving))
                    throw new EditException("Clips on the same track cannot overlap.");
            return moving.Count;
        });
    }

    /// <summary>Clips that cross `at` (strictly inside), not locked, in timeline order.</summary>
    List<(JsonObject Track, JsonObject Seg)> Crossing(IEnumerable<string>? ids, long at)
    {
        var segs = Segs();
        var chosen = Pick(ids, segs);
        return segs.Where(kv => chosen.Contains(kv.Key) && !_locks.Contains(kv.Key)
                                && SegStart(kv.Value.Seg) < at && at < SegEnd(kv.Value.Seg))
                   .Select(kv => kv.Value).ToList();
    }

    /// <summary>Fit the in and out animations of a clip's extra materials to a new length.</summary>
    void FitClipAnimations(JsonObject seg, long dur, Dictionary<string, (JsonArray List, JsonObject Obj)> index)
    {
        foreach (var r in Json.Strings(seg["extra_material_refs"]))
            if (index.TryGetValue(r, out var e)) FitAnimations(e.Obj, dur);
    }

    static void SetSourceSpan(JsonObject seg, long skip, long dur)
    {
        if (seg["source_timerange"] is not JsonObject src) return;
        if (skip != 0 && Json.IsInt(src["start"])) src["start"] = Json.Int(Json.AsInt(src["start"]) + skip);
        src["duration"] = Json.Int(dur);
    }

    /// <summary>
    /// Cut clips in two at `at`. The second piece gets its own copy of the text and of
    /// every linked material, the same way Split makes word clips. Locked clips are skipped.
    /// </summary>
    public SplitResult Cut(IEnumerable<string>? ids, long at, string? coalesce = null) => Run(coalesce, () =>
    {
        var texts = Texts();
        var index = MatIndex();
        var textList = Materials()["texts"] as JsonArray;
        var newIds = new List<string>();
        foreach (var (track, seg) in Crossing(ids, at))
        {
            var mat = Json.AsStr(seg["material_id"]) is { } mid ? texts.GetValueOrDefault(mid) : null;
            if (mat is null || textList is null) continue;
            long start = SegStart(seg), end = SegEnd(seg), first = at - start, second = end - at;

            var nmat = (JsonObject)mat.DeepClone();
            nmat["id"] = NewId();
            textList.Add(nmat);
            var nseg = (JsonObject)seg.DeepClone();
            nseg["id"] = NewId();
            nseg["material_id"] = nmat["id"]!.DeepClone();
            var ntr = Range(nseg);
            ntr["start"] = Json.Int(at);
            ntr["duration"] = Json.Int(second);
            SetSourceSpan(nseg, first, second);
            var refs = new JsonArray();
            foreach (var r in seg["extra_material_refs"] as JsonArray ?? [])
            {
                if (Json.AsStr(r) is { } rid && index.TryGetValue(rid, out var entry))
                {
                    var c = (JsonObject)entry.Obj.DeepClone();
                    c["id"] = NewId();
                    FitAnimations(c, second);
                    entry.List.Add(c);
                    refs.Add(c["id"]!.DeepClone());
                }
                else refs.Add(r?.DeepClone());
            }
            nseg["extra_material_refs"] = refs;

            Range(seg)["duration"] = Json.Int(first);
            SetSourceSpan(seg, 0, first);
            FitClipAnimations(seg, first, index);
            var arr = Segments(track);
            arr.Insert(arr.IndexOf(seg) + 1, nseg);
            newIds.Add(Json.AsStr(nseg["id"])!);
        }
        return new SplitResult(newIds.Count, newIds);
    });

    /// <summary>Remove everything left of `at` from clips that cross it. Locked clips are skipped.</summary>
    public int TrimLeft(IEnumerable<string>? ids, long at, string? coalesce = null) => Run(coalesce, () =>
    {
        var index = MatIndex();
        var hit = Crossing(ids, at);
        foreach (var (_, seg) in hit)
        {
            long start = SegStart(seg), end = SegEnd(seg);
            Range(seg)["start"] = Json.Int(at);
            Range(seg)["duration"] = Json.Int(end - at);
            SetSourceSpan(seg, at - start, end - at);
            FitClipAnimations(seg, end - at, index);
        }
        return hit.Count;
    });

    /// <summary>Remove everything right of `at` from clips that cross it. Locked clips are skipped.</summary>
    public int TrimRight(IEnumerable<string>? ids, long at, string? coalesce = null) => Run(coalesce, () =>
    {
        var index = MatIndex();
        var hit = Crossing(ids, at);
        foreach (var (_, seg) in hit)
        {
            var dur = at - SegStart(seg);
            Range(seg)["duration"] = Json.Int(dur);
            SetSourceSpan(seg, 0, dur);
            FitClipAnimations(seg, dur, index);
        }
        return hit.Count;
    });
}
