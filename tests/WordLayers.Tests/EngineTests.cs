using System.Text.Json.Nodes;
using WordLayers.Engine;

namespace WordLayers.Tests;

/// <summary>The Python engine tests, ported one by one.</summary>
public static class EngineTests
{
    public static IEnumerable<(string, Action)> All() =>
    [
        ("split_and_layer", SplitAndLayer),
        ("locks_protect_clips", LocksProtectClips),
        ("locked_clips_resist_manual_edits", LockedClipsResistManualEdits),
        ("style_effects_and_paste", StyleEffectsAndPaste),
        ("manual_edits_undo_and_save", ManualEditsUndoAndSave),
        ("py_float_matches_python", PyFloat),
        ("move_clips_keeps_spacing_and_tracks", MoveClips),
        ("cut_at_playhead", Cut),
        ("trim_left_and_right", Trim),
        ("horizontal_layering", Horizontal),
        ("disable_and_enable", DisableEnable),
        ("undo_redo_restore_every_edit", UndoRedoRestoreEveryEdit),
        ("mixed_undo_redo_sequence", MixedUndoRedoSequence),
        ("undo_keeps_other_tracks_numbering", UndoKeepsOtherTracksNumbering),
        ("mac_project_files", MacProjectFiles),
        ("open_capcut_blocks_save_and_restore", OpenCapCutBlocksSaveAndRestore),
    ];

    static JsonObject Seg(Editor ed, string id) =>
        ((JsonArray)ed.Data["tracks"]!).OfType<JsonObject>()
            .SelectMany(t => ((JsonArray)t["segments"]!).OfType<JsonObject>())
            .First(s => Json.AsStr(s["id"]) == id);

    static void DisableEnable()
    {
        var ed = new Editor(Fixtures.MakeProject("one two three", 3));
        var ids = SplitThree(ed);
        string a = ids[0], b = ids[1], c = ids[2];
        var noField = Seg(ed, a)["visible"] is null;

        var r = ed.SetVisible([a, b]);
        Check.That(!r.Visible && r.Count == 2, "disables when any is enabled");
        Check.That(Clip(ed, a).Hidden && Clip(ed, b).Hidden && !Clip(ed, c).Hidden, "view shows which are disabled");
        Check.Equal("false", Seg(ed, a)["visible"]!.ToJsonString(), "CapCut's visible field is written as false");

        Check.That(!ed.SetVisible([a, c]).Visible, "mixed selection disables");
        r = ed.SetVisible([a, b, c]);
        Check.That(r.Visible && !Clip(ed, a).Hidden && !Clip(ed, c).Hidden, "all disabled, so enables");
        if (noField) Check.That(Seg(ed, a)["visible"] is JsonValue v && v.ToJsonString() == "true", "enabled clips read true");

        ed.SetVisible([b]);
        ed.Undo();
        Check.That(!Clip(ed, b).Hidden, "undo re-enables");

        ed.Lock([c]);
        Check.Equal(0, ed.SetVisible([c]).Count, "locked clip is skipped");
        Check.That(!Clip(ed, c).Hidden, "locked clip stays enabled");
    }

    static List<string> SplitThree(Editor ed)
    {
        ed.Split();
        return Clips(ed).Select(c => c.Clip.Id).ToList();
    }

    static ClipView Clip(Editor ed, string id) => Clips(ed).First(c => c.Clip.Id == id).Clip;

    static int TrackOf(Editor ed, string id) => Clips(ed).First(c => c.Clip.Id == id).Track;

    static void MoveClips()
    {
        var ed = new Editor(Fixtures.MakeProject("one two three", 3));
        var ids = SplitThree(ed);
        string a = ids[0], b = ids[1], c = ids[2];
        var gap = Clip(ed, c).Start - Clip(ed, b).Start;

        ed.MoveClips([b, c], 0, 1);                                   // both up one track, a new one is made
        Check.Equal(2, ed.View().Tracks.Count, "new track");
        Check.That(TrackOf(ed, b) == 1 && TrackOf(ed, c) == 1 && TrackOf(ed, a) == 0, "moved up together");
        Check.Equal(1, ed.CanUndo ? 1 : 0, "undoable");

        ed.MoveClips([b, c], 0, -1);                                  // back down
        Check.That(TrackOf(ed, b) == 0 && ed.View().Tracks.Count == 1, "back down, empty track removed");
        ed.MoveClips([b, c], 0, 1);
        Check.Fail(ed, () => ed.MoveClips([b, c], -500_000, -1), "overlap with a refused");
        ed.Undo();
        Check.That(TrackOf(ed, b) == 0, "undo reverts the last move");

        ed.MoveClips([b, c], 2_000_000, 0);
        Check.Equal(gap, Clip(ed, c).Start - Clip(ed, b).Start, "spacing kept");
        Check.Throws<EditException>(() => ed.MoveClips([a], -1, 0), "not before zero");
        Check.Throws<EditException>(() => ed.MoveClips([a], 0, -1), "not below the bottom track");
        NoOverlaps(ed);
    }

    static void Cut()
    {
        var ed = new Editor(Fixtures.MakeProject("one two", 2));
        var id = Clips(ed)[0].Clip.Id;
        var r = ed.Cut(null, 600_000);
        Check.Equal(1, r.Count, "cut count");
        var all = Clips(ed);
        Check.Equal(2, all.Count, "two pieces");
        Check.That(all[0].Clip.Id == id && all[0].Clip.Start == 0 && all[0].Clip.Dur == 600_000, "first piece");
        Check.That(all[1].Clip.Start == 600_000 && all[1].Clip.Dur == 1_400_000, "second piece");
        Check.That(all.All(c => c.Clip.Text == "one two"), "text kept");
        var mats = (JsonObject)ed.Data["materials"]!;
        Check.Equal(2, ((JsonArray)mats["texts"]!).Count, "own text material");
        Check.Equal(2, ((JsonArray)mats["material_animations"]!).Count, "own animation material");
        Check.Equal(0, ed.Cut(null, 600_000).Count, "nothing crosses an existing cut");
        ed.Lock([id]);
        Check.Equal(0, ed.Cut([id], 300_000).Count, "locked clip is not cut");
    }

    static void Trim()
    {
        var ed = new Editor(Fixtures.MakeProject("one two", 2));
        var id = Clips(ed)[0].Clip.Id;
        Check.Equal(1, ed.TrimLeft(null, 500_000), "trim left count");
        Check.That(Clip(ed, id).Start == 500_000 && Clip(ed, id).End == 2_000_000, "left trimmed");
        Check.Equal(1, ed.TrimRight(null, 1_500_000), "trim right count");
        Check.That(Clip(ed, id).Start == 500_000 && Clip(ed, id).End == 1_500_000, "right trimmed");
        Check.Equal(0, ed.TrimRight(null, 1_900_000), "playhead outside the clip");
    }

    static void Horizontal()
    {
        var ed = new Editor(Fixtures.MakeProject("a bb ccc", 3));
        ed.Split();
        ed.SetSettings(Patch("""{"direction": "horizontal", "word_gap": 0.5}"""));
        Check.Equal(1, ed.Layer(), "one group");
        var c = Clips(ed).OrderBy(x => x.Clip.Start).Select(x => x.Clip).ToList();
        Check.That(c.All(x => x.Y == c[0].Y), "one row");
        Check.That(c[0].X < c[1].X && c[1].X < c[2].X, "left to right");
        // spacing follows each word's width: centres move by half of each neighbour plus the gap
        double px = 15 * 5.3, unit = 1920 / 2.0, gap = 0.5 * px / unit;
        double w(int letters) => letters * px * 0.55 / unit;
        Check.That(Math.Abs(c[1].X - c[0].X - (w(1) / 2 + gap + w(2) / 2)) < 1e-9, "first spacing");
        Check.That(Math.Abs(c[2].X - c[1].X - (w(2) / 2 + gap + w(3) / 2)) < 1e-9, "second spacing");
        Check.That(Math.Abs((c[0].X - w(1) / 2 + c[2].X + w(3) / 2) / 2) < 1e-9, "centred on the base");
        ed.SetSettings(Patch("""{"direction": "vertical"}"""));
        c = Clips(ed).OrderBy(x => x.Clip.Start).Select(x => x.Clip).ToList();
        Check.That(c[0].Y > c[1].Y && c[0].X == 0, "switching back stacks them again");
    }

    static List<(int Track, ClipView Clip)> Clips(Editor ed) =>
        ed.View().Tracks.SelectMany((t, i) => t.Clips.Select(c => (i, c))).ToList();

    static void NoOverlaps(Editor ed)
    {
        foreach (var t in ed.View().Tracks)
        {
            var spans = t.Clips.Select(c => (c.Start, c.End)).Order().ToList();
            for (var i = 1; i < spans.Count; i++)
                Check.That(spans[i - 1].End <= spans[i].Start, $"overlap on track {t.Id}");
        }
    }

    static JsonObject Patch(string json) => (JsonObject)Json.Parse(json)!;

    static void SplitAndLayer()
    {
        var ed = new Editor(Fixtures.MakeProject());
        Check.Equal(1, ed.Split().Count, "split count");
        var words = Clips(ed).Select(c => c.Clip.Text).ToList();
        Check.Equal("this is a test of incredible things", string.Join(" ", words), "words");
        var spans = Clips(ed).Select(c => (c.Clip.Start, c.Clip.End)).ToList();
        Check.Equal(0L, spans[0].Start, "first start");
        Check.Equal(7_000_000L, spans[^1].End, "last end");
        for (var i = 1; i < spans.Count; i++) Check.Equal(spans[i - 1].End, spans[i].Start, "back to back");
        Check.Equal(7, Clips(ed).Select(c => c.Clip.Id).Distinct().Count(), "unique ids");
        var mats = (JsonObject)ed.Data["materials"]!;
        Check.Equal(7, ((JsonArray)mats["texts"]!).Count, "text materials");
        Check.Equal(7, ((JsonArray)mats["material_animations"]!).Count, "animation materials");

        ed.SetSettings(Patch("""{"short_max": 4, "group_max": 4}"""));
        Check.Equal(2, ed.Layer(), "groups made");                   // 5 short words -> 3 + 2
        var byText = Clips(ed).ToDictionary(c => c.Clip.Text);
        long End(string w) => byText[w].Clip.End;
        Check.That(End("this") == End("is") && End("is") == End("a"), "held until the group ends");
        Check.That(byText["this"].Track == 0 && byText["is"].Track == 1 && byText["a"].Track == 2, "one track higher each");
        Check.That(byText["incredible"].Clip.Group is null && byText["incredible"].Track == 0, "long word untouched");
        Check.That(byText["this"].Clip.Y > byText["is"].Clip.Y && byText["is"].Clip.Y > byText["a"].Clip.Y, "stacked down");
        NoOverlaps(ed);

        ed.Unlayer();
        Check.That(Clips(ed).All(c => c.Track == 0 && c.Clip.Y == 0), "back on one track");
        Check.That(Clips(ed).Select(c => (c.Clip.Start, c.Clip.End)).SequenceEqual(spans), "times restored");
        NoOverlaps(ed);
    }

    static void LocksProtectClips()
    {
        var ed = new Editor(Fixtures.MakeProject());
        ed.Split();
        var first = Clips(ed)[0].Clip.Id;
        ed.Lock([first]);
        ed.Layer();
        Check.That(Clips(ed)[0].Clip.Group is null, "locked word left alone");
        ed.Style(null, Patch("""{"color": "#FF0000", "size": 30}"""));
        var colors = Clips(ed).ToDictionary(c => c.Clip.Text, c => c.Clip.Style.Color);
        Check.Equal("#FFFFFF", colors["this"], "locked color");
        Check.Equal("#FF0000", colors["is"], "styled color");
        ed.SetSettings(Patch("""{"gap": 2.0}"""));
        ed.Unlayer();
        NoOverlaps(ed);
    }

    static void StyleEffectsAndPaste()
    {
        var ed = new Editor(Fixtures.MakeProject("one two"));
        ed.Split();
        var ids = Clips(ed).Select(c => c.Clip.Id).ToList();
        string a = ids[0], b = ids[1];
        ed.Style([a], Patch("""
            {"stroke": {"on": true, "color": "#00FF00", "width": 50},
             "shadow": {"on": true, "color": "#000000", "alpha": 80, "blur": 30, "distance": 8, "angle": -45}}
            """));
        JsonObject Mat(string id)
        {
            var seg = ed.Data["tracks"]!.AsArray().OfType<JsonObject>()
                        .SelectMany(t => t["segments"]!.AsArray().OfType<JsonObject>())
                        .First(s => Json.AsStr(s["id"]) == id);
            return ed.Data["materials"]!["texts"]!.AsArray().OfType<JsonObject>()
                     .First(m => Json.AsStr(m["id"]) == Json.AsStr(seg["material_id"]));
        }
        var st = Json.Parse(Json.AsStr(Mat(a)["content"])!)!["styles"]![0]!;
        Check.That(Math.Abs(Json.AsNum(st["strokes"]![0]!["width"]) - 0.1) < 1e-9, "stroke width");
        Check.Equal(0.8, Json.AsNum(st["shadows"]![0]!["alpha"]), "shadow alpha");
        Check.Equal(7L | 8 | 32, Json.AsInt(Mat(a)["check_flag"]), "check flag on");
        ed.CopyStyle(a);
        ed.PasteStyle([b]);
        var vb = Clips(ed).First(c => c.Clip.Id == b).Clip;
        Check.That(vb.Style.Stroke.On && vb.Style.Shadow.On && vb.Text == "two", "pasted style");
        ed.Style([a], Patch("""{"stroke": {"on": false}, "shadow": {"on": false}}"""));
        Check.Equal(7L, Json.AsInt(Mat(a)["check_flag"]), "check flag off");
    }

    static void ManualEditsUndoAndSave()
    {
        var root = Fixtures.MakeProject("one two three");
        var original = File.ReadAllText(Path.Combine(root, Files.DraftName));
        var ed = new Editor(root);
        ed.Split();
        var ids = Clips(ed).Select(c => c.Clip.Id).ToList();
        string a = ids[0], b = ids[1], c = ids[2];
        Check.Throws<EditException>(() => ed.SetTime(b, start: 0), "overlap refused");
        ed.SetTime(b, trackId: "new");
        Check.Equal(2, ed.View().Tracks.Count, "new track");
        ed.Undo();
        Check.Equal(1, ed.View().Tracks.Count, "undo");
        ed.Redo();
        ed.NudgePos([b], 0.1, -0.2);
        ed.SetText(c, "3");
        ed.Lock([a]);
        var saved = ed.Save(openOk: true);
        Check.Equal(2, saved.Files, "files saved");
        var main = File.ReadAllText(Path.Combine(root, Files.DraftName));
        Check.That(main == File.ReadAllText(Path.Combine(root, "Timelines", "t1", Files.DraftName)) && main != original,
                   "mirror written");
        var again = new Editor(root);
        Check.That(again.Locks.Contains(a), "lock saved");
        Check.That(Clips(again).Select(x => x.Clip.Text).ToHashSet().SetEquals(["one", "two", "3"]), "texts saved");
        Files.RestoreLatestBackup(root);
        Check.Equal(original, File.ReadAllText(Path.Combine(root, Files.DraftName)), "restored");
        Check.Equal(0, new Editor(root).Locks.Count, "state restored");
    }

    /// <summary>A Mac project with old Windows files next to the Mac ones: only the Mac files are used.</summary>
    static void MacProjectFiles()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var root = Fixtures.MakeProject("one two three");
        var timeline = Path.Combine(root, "Timelines", "t1");
        foreach (var dir in new[] { root, timeline })
        {
            File.Copy(Path.Combine(dir, Files.DraftName), Path.Combine(dir, Files.MacDraftName));
            File.WriteAllText(Path.Combine(dir, Files.DraftName), "old");
        }
        var original = File.ReadAllText(Path.Combine(root, Files.MacDraftName));
        var ed = new Editor(root);
        ed.Split();
        Check.Equal(2, ed.Save().Files, "main file and its timeline copy");
        var main = File.ReadAllText(Path.Combine(root, Files.MacDraftName));
        Check.That(main != original && main == File.ReadAllText(Path.Combine(timeline, Files.MacDraftName)), "Mac files written");
        Check.Equal("old", File.ReadAllText(Path.Combine(root, Files.DraftName)), "Windows file left alone");
        Check.Equal(3, Clips(new Editor(root)).Count, "reads back");
        Files.RestoreLatestBackup(root);
        Check.Equal(original, File.ReadAllText(Path.Combine(root, Files.MacDraftName)), "restored");
        Check.Equal(original, File.ReadAllText(Path.Combine(timeline, Files.MacDraftName)), "timeline copy restored");
    }

    static void OpenCapCutBlocksSaveAndRestore()
    {
        var root = Fixtures.MakeProject("one two three");
        var original = File.ReadAllText(Path.Combine(root, Files.DraftName));
        var ed = new Editor(root);
        ed.Split();
        Files.CapCutRunning = () => true;
        try
        {
            Check.Throws<EditException>(() => ed.Save(), "save refused");
            Check.Throws<EditException>(() => Files.RestoreLatestBackup(root), "restore refused");
        }
        finally { Files.CapCutRunning = () => false; }
        Check.Equal(original, File.ReadAllText(Path.Combine(root, Files.DraftName)), "nothing written");
        Check.That(!Directory.Exists(Path.Combine(root, Files.BackupDir)), "no backup made");
    }

    static void PyFloat()
    {
        // expected values are Python's repr()
        (double, string)[] cases =
        [
            (1.0, "1.0"), (0.1, "0.1"), (-0.0, "-0.0"), (1e-05, "1e-05"), (0.0001, "0.0001"), (1.5e-05, "1.5e-05"),
            (1e16, "1e+16"), (1234567890123456.0, "1234567890123456.0"), (12345678901234567.0, "1.2345678901234568e+16"),
            (0.30000000000000004, "0.30000000000000004"), (100.0, "100.0"), (-2.5, "-2.5"), (1e22, "1e+22"),
            (123.456, "123.456"), (5e-324, "5e-324"), (1.7976931348623157e308, "1.7976931348623157e+308"),
        ];
        foreach (var (v, want) in cases) Check.Equal(want, Json.PyFloat(v), $"repr({v})");
    }

    static void LockedClipsResistManualEdits()
    {
        var ed = new Editor(Fixtures.MakeProject("one two three", 3));
        var ids = SplitThree(ed);
        string a = ids[0], b = ids[1], c = ids[2];
        ed.Lock([a]);

        // Delete: locked clip stays, unlocked is removed
        var n = ed.Delete([a, b]);
        Check.Equal(1, n, "delete count");
        Check.That(Clips(ed).Any(x => x.Clip.Id == a), "locked clip still present after delete");
        Check.That(!Clips(ed).Any(x => x.Clip.Id == b), "unlocked clip was deleted");
        ed.Undo();

        // NudgePos: locked clip stays in place, unlocked moves
        var origX = Clip(ed, a).X;
        var origY = Clip(ed, a).Y;
        var bOrigX = Clip(ed, b).X;
        n = ed.NudgePos([a, b], 0.1, 0.2);
        Check.Equal(1, n, "nudge count");
        Check.That(Math.Abs(Clip(ed, a).X - origX) < 1e-9 && Math.Abs(Clip(ed, a).Y - origY) < 1e-9, "locked clip position unchanged");
        Check.That(Math.Abs(Clip(ed, b).X - (bOrigX + 0.1)) < 1e-9, "unlocked clip moved");
        ed.Undo();

        // ShiftTime: locked clip stays in time, unlocked moves
        var origStart = Clip(ed, a).Start;
        var cOrigStart = Clip(ed, c).Start;
        n = ed.ShiftTime([a, c], 500_000);
        Check.Equal(1, n, "shift count");
        Check.Equal(origStart, Clip(ed, a).Start, "locked clip start unchanged");
        Check.Equal(cOrigStart + 500_000, Clip(ed, c).Start, "unlocked clip shifted");
        ed.Undo();

        // locked clip blocks others from overlapping it
        var delta = Clip(ed, a).Start - Clip(ed, b).Start;
        Check.Fail(ed, () => ed.ShiftTime([a, b], delta), "unlocked clip cannot move onto a locked one");

        // MoveClips: locked clip stays, unlocked moves
        var origTrack = TrackOf(ed, a);
        n = ed.MoveClips([a, b], 0, 1);
        Check.Equal(1, n, "move count");
        Check.Equal(origTrack, TrackOf(ed, a), "locked clip track unchanged");
        Check.Equal(1, TrackOf(ed, b), "unlocked clip moved to new track");
        ed.Undo();

        // MoveClips with time delta
        n = ed.MoveClips([a, c], 300_000, 0);
        Check.Equal(1, n, "move with time delta count");
        Check.Equal(origStart, Clip(ed, a).Start, "locked clip time unchanged");
        Check.That(Math.Abs(Clip(ed, a).X - origX) < 1e-9, "locked clip X unchanged");
        Check.That(Math.Abs(Clip(ed, a).Y - origY) < 1e-9, "locked clip Y unchanged");
        ed.Undo();

        // SetText: locked clip refuses
        var origText = Clip(ed, a).Text;
        Check.Fail(ed, () => ed.SetText(a, "changed"), "SetText on a locked clip");
        Check.Equal(origText, Clip(ed, a).Text, "locked clip text unchanged after refused SetText");

        // SetTime: locked clip refuses
        var origDur = Clip(ed, a).Dur;
        Check.Fail(ed, () => ed.SetTime(a, dur: 500_000), "SetTime on a locked clip");
        Check.Equal(origStart, Clip(ed, a).Start, "locked clip start unchanged after refused SetTime");
        Check.Equal(origDur, Clip(ed, a).Dur, "locked clip duration unchanged after refused SetTime");
    }

    static void UndoRedoRestoreEveryEdit()
    {
        void RoundTrip(Editor ed, string name, Action edit)
        {
            var before = State(ed);
            edit();
            var after = State(ed);
            Check.That(before != after, name + " changed something");
            ed.Undo();
            Check.Equal(before, State(ed), name + " undo");
            ed.Redo();
            Check.Equal(after, State(ed), name + " redo");
        }

        var ed = new Editor(Fixtures.MakeProject("one two three four five six", 6));

        // Split
        RoundTrip(ed, "Split", () => ed.Split());
        var ids = Clips(ed).Select(cl => cl.Clip.Id).ToList();
        string a = ids[0], b = ids[1], c = ids[2], d = ids[3], e = ids[4], f = ids[5];

        // Layer
        ed.SetSettings(Patch("""{"short_max": 5, "group_max": 3}"""));
        RoundTrip(ed, "Layer", () => ed.Layer());

        // Relayout (after changing layout settings while groups exist)
        ed.SetSettings(Patch("""{"direction": "horizontal", "word_gap": 0.5}"""));
        var grouped = Clips(ed).First(cl => cl.Clip.Group is not null).Clip.Id;
        ed.NudgePos([grouped], 0.2, 0.2);
        RoundTrip(ed, "Relayout", () => ed.Relayout());

        // Unlayer
        RoundTrip(ed, "Unlayer", () => ed.Unlayer());

        // Style
        RoundTrip(ed, "Style", () => ed.Style([a, b], Patch("""{"color": "#FF0000", "size": 25}""")));

        // CopyStyle then PasteStyle (only PasteStyle goes through RoundTrip)
        ed.CopyStyle(a);
        RoundTrip(ed, "PasteStyle", () => ed.PasteStyle([c, d]));

        // SetTime (move and trim)
        RoundTrip(ed, "SetTime move", () => ed.SetTime(f, start: Clip(ed, f).Start + 100_000));
        RoundTrip(ed, "SetTime trim", () => ed.SetTime(f, dur: Clip(ed, f).Dur - 50_000));

        // ShiftTime
        RoundTrip(ed, "ShiftTime", () => ed.ShiftTime([e, f], 200_000));

        // NudgePos
        RoundTrip(ed, "NudgePos", () => ed.NudgePos([a, b], 0.1, -0.05));

        // SetText
        RoundTrip(ed, "SetText", () => ed.SetText(c, "changed"));

        // Delete
        RoundTrip(ed, "Delete", () => ed.Delete([d]));
        ids = Clips(ed).Select(cl => cl.Clip.Id).ToList();
        a = ids[0]; b = ids[1]; c = ids[2]; e = ids[3]; f = ids[4];

        // SetVisible
        RoundTrip(ed, "SetVisible", () => ed.SetVisible([e]));

        // Lock
        RoundTrip(ed, "Lock", () => ed.Lock([c]));

        // MoveClips (time move and track move that creates a new track)
        RoundTrip(ed, "MoveClips time", () => ed.MoveClips([f], 300_000, 0));
        RoundTrip(ed, "MoveClips track", () => ed.MoveClips([b], 0, 1));

        // Cut (playhead strictly inside a clip)
        var midA = Clip(ed, a).Start + Clip(ed, a).Dur / 2;
        RoundTrip(ed, "Cut", () => ed.Cut([a], midA));
        ids = Clips(ed).Select(cl => cl.Clip.Id).ToList();
        b = ids.First(id => Clip(ed, id).Text == "two");

        // TrimLeft (playhead strictly inside a clip)
        var trimLeftPos = Clip(ed, b).Start + 100_000;
        RoundTrip(ed, "TrimLeft", () => ed.TrimLeft([b], trimLeftPos));

        // TrimRight (playhead strictly inside a clip)
        var trimRightPos = Clip(ed, b).End - 100_000;
        RoundTrip(ed, "TrimRight", () => ed.TrimRight([b], trimRightPos));

        // Rollback on error keeps locks and groups
        ed.Layer();
        Check.That(ed.Locks.Count > 0 && ed.Groups.Count > 0, "rollback check has a lock and a group");
        var stateBeforeFail = State(ed);
        Check.Throws<EditException>(() => ed.MoveClips(null, -10_000_000, 0), "move before timeline start");
        Check.Equal(stateBeforeFail, State(ed), "rollback on error unchanged");
    }

    static string State(Editor ed)
    {
        var locks = string.Join(",", ed.Locks.Order(StringComparer.Ordinal));
        var groups = string.Join(",",
            ed.Groups.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                     .Select(kv => kv.Key + ":" + kv.Value.ToJson().ToJsonString()));
        return Json.Dumps(ed.Data) + "|" + locks + "|" + groups;
    }

    static void MixedUndoRedoSequence()
    {
        var ed = new Editor(Fixtures.MakeProject("one two three four five six seven eight", 8));
        var states = new List<string> { State(ed) };

        ed.Split();
        states.Add(State(ed));
        var ids = Clips(ed).Select(c => c.Clip.Id).ToList();
        string a = ids[0], b = ids[1], c = ids[2], d = ids[3], e = ids[4], f = ids[5], g = ids[6], h = ids[7];

        ed.NudgePos([a], 0.05, 0.1, "nudge1");
        states.Add(State(ed));

        ed.SetSettings(Patch("""{"short_max": 5, "group_max": 3}"""));
        ed.Layer();
        states.Add(State(ed));

        ed.MoveClips([b], 100_000, 0, "move1");
        states.Add(State(ed));

        ed.Style([c], Patch("""{"color": "#00FF00", "size": 20}"""));
        states.Add(State(ed));

        ed.SetText(d, "changed");
        states.Add(State(ed));

        ed.Lock([e]);
        states.Add(State(ed));

        ed.ShiftTime([f], 50_000, "shift1");
        states.Add(State(ed));

        ed.Unlayer();
        states.Add(State(ed));

        ed.SetVisible([g]);
        states.Add(State(ed));

        ed.SetTime(h, start: Clip(ed, h).Start + 50_000);
        states.Add(State(ed));

        ed.Delete([a]);
        states.Add(State(ed));
        ids = Clips(ed).Select(c => c.Clip.Id).ToList();
        b = ids.First(id => Clip(ed, id).Text == "two");

        ed.NudgePos([b], 0.05, 0.1, "nudge1");
        states.Add(State(ed));

        ids = Clips(ed).Select(c => c.Clip.Id).ToList();
        c = ids.First(id => Clip(ed, id).Text == "three");
        ed.NudgePos([c], 0.05, 0.1, "nudge1");
        states.Add(State(ed));

        var stateBeforeFail = State(ed);
        Check.Throws<EditException>(() => ed.MoveClips([b], -10_000_000, 0), "move before timeline start");
        Check.Equal(stateBeforeFail, State(ed), "failed small edit leaves state unchanged");

        ids = Clips(ed).Select(c => c.Clip.Id).ToList();
        d = ids.First(id => Clip(ed, id).Text == "changed");
        ed.MoveClips([d], 100_000, 0, "move2");
        states.Add(State(ed));
        var afterFirstMove = State(ed);
        Check.Throws<EditException>(() => ed.MoveClips([d], -10_000_000, 0, "move2"), "coalesced move fails");
        Check.Equal(afterFirstMove, State(ed), "failed coalesced MoveClips leaves state from first call");

        for (var i = states.Count - 1; i >= 0; i--)
        {
            Check.Equal(states[i], State(ed), $"undo to step {i}");
            if (i > 0) ed.Undo();
        }

        for (var i = 1; i < states.Count; i++)
        {
            ed.Redo();
            Check.Equal(states[i], State(ed), $"redo to step {i}");
        }
    }

    static void UndoKeepsOtherTracksNumbering()
    {
        var root = Fixtures.MakeProject("one two three four", 4);
        var draftPath = Path.Combine(root, Files.DraftName);
        var draft = (JsonObject)Json.Parse(File.ReadAllText(draftPath))!;
        var tracks = (JsonArray)draft["tracks"]!;
        var audioTrack = new JsonObject
        {
            ["id"] = "AUD",
            ["type"] = "audio",
            ["segments"] = new JsonArray(new JsonObject
            {
                ["id"] = "AS1",
                ["track_render_index"] = Json.Int(tracks.Count)
            })
        };
        tracks.Add(audioTrack);
        var draftText = Json.Dumps(draft);
        File.WriteAllText(draftPath, draftText);
        var timelinesDir = Path.Combine(root, "Timelines");
        if (Directory.Exists(timelinesDir))
        {
            foreach (var subDir in Directory.GetDirectories(timelinesDir))
            {
                var mirrorPath = Path.Combine(subDir, Files.DraftName);
                if (File.Exists(mirrorPath))
                    File.WriteAllText(mirrorPath, draftText);
            }
        }

        var ed = new Editor(root);
        ed.Split();
        var ids = Clips(ed).Select(c => c.Clip.Id).ToList();
        string a = ids[0], b = ids[1], c = ids[2], d = ids[3];

        void RoundTrip(string name, Action edit)
        {
            var before = State(ed);
            edit();
            var after = State(ed);
            Check.That(before != after, name + " changed something");
            ed.Undo();
            Check.Equal(before, State(ed), name + " undo");
            ed.Redo();
            Check.Equal(after, State(ed), name + " redo");
        }

        RoundTrip("MoveClips creates track", () => ed.MoveClips([a], 0, 1));
        RoundTrip("SetTime to new", () => ed.SetTime(b, trackId: "new"));

        ids = Clips(ed).Select(c => c.Clip.Id).ToList();
        var track0Clips = Clips(ed).Where(x => x.Track == 0).Select(x => x.Clip.Id).ToList();
        if (track0Clips.Count > 0)
            RoundTrip("Delete removes track", () => ed.Delete(track0Clips));
    }
}
