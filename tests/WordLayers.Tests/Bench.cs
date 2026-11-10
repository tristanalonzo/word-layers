using System.Diagnostics;
using System.Text.Json.Nodes;
using WordLayers.Engine;

namespace WordLayers.Tests;

/// <summary>Times the engine on a large made-up draft (same shape as the Python benchmark).</summary>
public static class Bench
{
    public static void Run(int sentences, int padKb)
    {
        var words = "so we went to the big old shop and it was not as good as I had hoped".Split(' ');
        var root = Path.Combine(Directory.CreateTempSubdirectory("wl-bench-").FullName, "proj");
        Directory.CreateDirectory(Path.Combine(root, "Timelines", "t1"));
        var segs = new JsonArray();
        var texts = new JsonArray();
        for (var i = 0; i < sentences; i++)
        {
            var text = string.Join(" ", words.Skip(i % 5).Take(8));
            var style = Fixtures.Style(text.Length);
            texts.Add(new JsonObject
            {
                ["id"] = $"M{i}",
                ["content"] = Json.Dumps(new JsonObject { ["text"] = text, ["styles"] = new JsonArray(style) }),
                ["check_flag"] = 7, ["text_color"] = "#FFFFFF", ["font_size"] = 15.0, ["pad"] = new string('x', 600),
            });
            segs.Add(new JsonObject
            {
                ["id"] = $"S{i}", ["material_id"] = $"M{i}", ["extra_material_refs"] = new JsonArray(),
                ["target_timerange"] = new JsonObject { ["start"] = i * 3_000_000L, ["duration"] = 3_000_000 },
                ["source_timerange"] = null,
                ["clip"] = new JsonObject
                {
                    ["scale"] = new JsonObject { ["x"] = 1.0, ["y"] = 1.0 }, ["rotation"] = 0.0,
                    ["transform"] = new JsonObject { ["x"] = 0.0, ["y"] = 0.0 },
                },
                ["render_index"] = 14000, ["track_render_index"] = 1, ["pad"] = new string('y', 400),
            });
        }
        var draft = new JsonObject
        {
            ["id"] = "D1", ["fps"] = 30.0, ["duration"] = sentences * 3_000_000L,
            ["canvas_config"] = new JsonObject { ["width"] = 1920, ["height"] = 1080 },
            ["tracks"] = new JsonArray(
                new JsonObject { ["id"] = "V", ["type"] = "video", ["segments"] = new JsonArray() },
                new JsonObject { ["id"] = "T", ["type"] = "text", ["flag"] = 0, ["name"] = "", ["segments"] = segs }),
            ["materials"] = new JsonObject
            {
                ["texts"] = texts,
                ["videos"] = new JsonArray(new JsonObject { ["id"] = "V0", ["blob"] = new string('z', padKb * 1024) }),
            },
        };
        var raw = Json.Dumps(draft);
        File.WriteAllText(Path.Combine(root, Files.DraftName), raw);
        File.WriteAllText(Path.Combine(root, "Timelines", "t1", Files.DraftName), raw);

        T Time<T>(string label, Func<T> f)
        {
            var sw = Stopwatch.StartNew();
            var r = f();
            Console.WriteLine($"  {label,-28}{sw.Elapsed.TotalMilliseconds,8:F1} ms");
            return r;
        }
        void TimeV(string label, Action f) => Time<object?>(label, () => { f(); return null; });

        var ed = Time("open", () => new Editor(root));
        Time("view()", ed.View);
        Time("split all", () => ed.Split());
        var n = ed.View().AllClips.Count();
        Console.WriteLine($"  -> {n} clips, draft {Json.Dumps(ed.Data).Length / 1e6:F1} MB");
        Time("view() after split", ed.View);
        Time("layer all", () => ed.Layer());
        var first = ed.View().Tracks[0].Clips[0].Id;
        TimeV("nudge one clip (op)", () => ed.NudgePos([first], 0.01, 0));
        for (var i = 0; i < 5; i++) TimeV($"nudge + view, run {i + 1}", () => { ed.NudgePos([first], 0.01, 0); ed.View(); });
        Time("style all", () => ed.Style(null, new JsonObject { ["color"] = "#FF0000" }));
        TimeV("undo", ed.Undo);
        Time("save (2 files + backup)", () => ed.Save(openOk: true));
    }
}
