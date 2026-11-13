using System.Text.Json.Nodes;
using WordLayers.Engine;

namespace WordLayers.Tests;

/// <summary>
/// Replays the steps in tests/fixtures/*.golden.json and compares every result with
/// what the Python engine produced. The drafts must match exactly: same keys in the
/// same order, same strings, and numbers with the same value and kind (whole or decimal).
/// </summary>
public static class GoldenTests
{
    // the order the fixtures were made in: the glow template remembered by one case is seen by later ones
    static readonly string[] Cases = ["basic", "multistyle", "glow", "unknown_fields"];

    public static IEnumerable<(string, Action)> All() =>
        Cases.Select(name => ($"golden_{name}", (Action)(() => Run(name))));

    static string FixtureDir()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "tests", "fixtures"))) dir = Path.GetDirectoryName(dir);
        return Path.Combine(dir ?? throw new AssertException("tests/fixtures not found"), "tests", "fixtures");
    }

    static void Run(string name)
    {
        var fixture = (JsonObject)Json.Parse(File.ReadAllText(Path.Combine(FixtureDir(), $"{name}.golden.json")))!;
        var counter = 0;
        Draft.NewId = () => { counter++; return $"{counter:X8}-0000-0000-0000-{counter:X12}"; };
        try
        {
            var defaults = new Settings();
            Files.SaveSettings(defaults);
            var root = Path.Combine(Directory.CreateTempSubdirectory("wl-golden-").FullName, name);
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, Files.DraftName), Json.Dumps(fixture["input"]));
            var ed = new Editor(root, settings: defaults);
            Compare(fixture["initial_view"], PortableView(ed), "initial_view", strict: false);

            var steps = (JsonArray)fixture["steps"]!;
            for (var i = 0; i < steps.Count; i++)
            {
                var step = (JsonObject)steps[i]!;
                var op = Json.AsStr(step["op"])!;
                var where = $"step {i} ({op})";
                var args = (JsonObject)Resolve(step["args"], ed.View().ToJson())!;
                JsonNode? result = null;
                string? error = null;
                try { result = Apply(ed, op, args); }
                catch (EditException e) { error = e.Message; }
                Check.Equal(Json.AsStr(step["error"]), error, $"{where} error");
                Compare(step["result"], result, $"{where} result", strict: false);
                Compare(step["draft"], ed.Data, $"{where} draft", strict: true);
                Compare(step["state"], State(ed), $"{where} state", strict: false);
                Compare(step["view"], PortableView(ed), $"{where} view", strict: false);
            }
        }
        finally
        {
            Draft.NewId = Draft.DefaultNewId;
        }
    }

    static JsonObject PortableView(Editor ed)
    {
        var v = ed.View().ToJson();
        v.Remove("path");
        v.Remove("project");
        // settings added in the C# version
        var settings = (JsonObject)v["settings"]!;
        settings.Remove("direction");
        settings.Remove("word_gap");
        return v;
    }

    static JsonObject State(Editor ed) => new()
    {
        ["locks"] = new JsonArray(ed.Locks.Order(StringComparer.Ordinal).Select(l => (JsonNode)l).ToArray()),
        ["groups"] = new JsonObject(ed.Groups.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value.ToJson()))),
    };

    static IEnumerable<string>? Ids(JsonNode? n) => n is JsonArray a ? a.Select(x => Json.AsStr(x)!).ToList() : null;

    static JsonNode? Apply(Editor ed, string op, JsonObject a)
    {
        switch (op)
        {
            case "split":
                var s = ed.Split(Ids(a["ids"]));
                return new JsonObject { ["count"] = s.Count, ["ids"] = new JsonArray(s.Ids.Select(i => (JsonNode)i).ToArray()) };
            case "layer": return new JsonObject { ["count"] = ed.Layer(Ids(a["ids"])) };
            case "unlayer": return new JsonObject { ["count"] = ed.Unlayer(Ids(a["ids"])) };
            case "relayout": return new JsonObject { ["count"] = ed.Relayout() };
            case "set_settings": ed.SetSettings(a["patch"] as JsonObject); return null;
            case "style": return new JsonObject { ["count"] = ed.Style(Ids(a["ids"]), (JsonObject)a["patch"]!) };
            case "paste_style": return new JsonObject { ["count"] = ed.PasteStyle(Ids(a["ids"])) };
            case "copy_style": ed.CopyStyle(Json.AsStr(a["seg_id"])!); return null;
            case "nudge_pos": ed.NudgePos(Ids(a["ids"]), Json.ToFloat(a["dx"], 0), Json.ToFloat(a["dy"], 0)); return null;
            case "set_time":
                ed.SetTime(Json.AsStr(a["seg_id"])!,
                           a["start"] is { } st ? Json.AsInt(st) : null,
                           a["dur"] is { } du ? Json.AsInt(du) : null,
                           Json.AsStr(a["track_id"]));
                return null;
            case "shift_time": ed.ShiftTime(Ids(a["ids"]), Json.AsInt(a["delta"])); return null;
            case "set_text": ed.SetText(Json.AsStr(a["seg_id"])!, Json.AsStr(a["text"])!); return null;
            case "delete": ed.Delete(Ids(a["ids"])); return null;
            case "lock":
                var l = ed.Lock(Ids(a["ids"]), a["value"] is { } v ? Json.Truthy(v) : null);
                return new JsonObject { ["locked"] = l.Locked, ["count"] = l.Count };
            case "undo": ed.Undo(); return null;
            case "redo": ed.Redo(); return null;
        }
        throw new AssertException($"unknown op {op}");
    }

    static List<string> FlatIds(JsonObject view) =>
        view["tracks"]!.AsArray().SelectMany(t => t!["clips"]!.AsArray()).Select(c => Json.AsStr(c!["id"])!).ToList();

    static JsonNode? Resolve(JsonNode? value, JsonObject view)
    {
        if (value is JsonObject o)
        {
            if (o["$clips"] is JsonArray idx)
            {
                var ids = FlatIds(view);
                return new JsonArray(idx.Select(i => (JsonNode)ids[(int)Json.AsInt(i)]).ToArray());
            }
            if (o.ContainsKey("$clip")) return FlatIds(view)[(int)Json.AsInt(o["$clip"])];
            if (o.ContainsKey("$track")) return view["tracks"]![(int)Json.AsInt(o["$track"])]!["id"]!.DeepClone();
            return new JsonObject(o.Select(kv => KeyValuePair.Create(kv.Key, Resolve(kv.Value, view))));
        }
        return value?.DeepClone();
    }

    // ---------------------------------------------------------------- comparing

    static void Compare(JsonNode? expected, JsonNode? actual, string path, bool strict)
    {
        var diffs = new List<string>();
        Diff(expected, actual, path, strict, diffs);
        if (diffs.Count > 0)
            throw new AssertException(string.Join("\n", diffs.Take(12)) + (diffs.Count > 12 ? $"\n... {diffs.Count - 12} more" : ""));
    }

    static void Diff(JsonNode? e, JsonNode? a, string path, bool strict, List<string> diffs)
    {
        if (diffs.Count > 50) return;
        Json.Kind ke = Json.KindOf(e), ka = Json.KindOf(a);
        var numE = ke is Json.Kind.Int or Json.Kind.Float;
        var numA = ka is Json.Kind.Int or Json.Kind.Float;
        if (numE && numA)
        {
            double de = Json.AsNum(e), da = Json.AsNum(a);
            if (strict && ke != ka) diffs.Add($"{path}: expected {ke} {e!.ToJsonString()}, got {ka} {a!.ToJsonString()}");
            else if (strict ? de != da : Math.Abs(de - da) > 1e-9 * Math.Max(1, Math.Abs(de)))
                diffs.Add($"{path}: expected {Json.PyFloat(de)}, got {Json.PyFloat(da)}");
            return;
        }
        if (ke != ka)
        {
            diffs.Add($"{path}: expected {ke} {Show(e)}, got {ka} {Show(a)}");
            return;
        }
        switch (e)
        {
            case JsonObject eo:
                var ao = (JsonObject)a!;
                var ek = eo.Select(kv => kv.Key).ToList();
                var ak = ao.Select(kv => kv.Key).ToList();
                if (!ek.SequenceEqual(ak))
                {
                    var missing = ek.Except(ak).ToList();
                    var extra = ak.Except(ek).ToList();
                    diffs.Add(missing.Count + extra.Count > 0
                        ? $"{path}: missing keys [{string.Join(", ", missing)}], extra keys [{string.Join(", ", extra)}]"
                        : $"{path}: key order differs\n  expected {string.Join(",", ek)}\n  got      {string.Join(",", ak)}");
                }
                foreach (var k in ek.Intersect(ak)) Diff(eo[k], ao[k], $"{path}.{k}", strict, diffs);
                return;
            case JsonArray ea:
                var aa = (JsonArray)a!;
                if (ea.Count != aa.Count) diffs.Add($"{path}: expected {ea.Count} items, got {aa.Count}");
                for (var i = 0; i < Math.Min(ea.Count, aa.Count); i++) Diff(ea[i], aa[i], $"{path}[{i}]", strict, diffs);
                return;
        }
        if (ke == Json.Kind.String)
        {
            string se = Json.AsStr(e)!, sa = Json.AsStr(a)!;
            if (se == sa) return;
            // text contents are JSON inside a string: compare them the same way
            if (path.EndsWith(".content") && se.StartsWith('{') && sa.StartsWith('{'))
            {
                Diff(Json.Parse(se), Json.Parse(sa), path + "<json>", strict, diffs);
                return;
            }
            diffs.Add($"{path}: expected \"{se}\", got \"{sa}\"");
            return;
        }
        if (ke == Json.Kind.Bool && Json.Truthy(e) != Json.Truthy(a)) diffs.Add($"{path}: expected {Show(e)}, got {Show(a)}");
    }

    static string Show(JsonNode? n)
    {
        var s = n?.ToJsonString() ?? "null";
        return s.Length > 120 ? s[..120] + "..." : s;
    }
}
