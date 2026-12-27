// Engine tests on made-up drafts. Run:  dotnet run --project tests/WordLayers.Tests
// Add --bench to time the engine on a large made-up draft.
using System.Diagnostics;
using System.Text.Json.Nodes;
using WordLayers.Engine;
using WordLayers.Tests;

var home = Directory.CreateTempSubdirectory("wl-home-").FullName;
Files.SettingsFile = Path.Combine(home, ".capcut_word_layers.json");  // keep settings out of the real home
Files.CapCutRunning = () => false;                                    // do not depend on the real app

if (args.Contains("--bench"))
{
    Bench.Run(args.Contains("--small") ? 200 : 1500, args.Contains("--small") ? 2000 : 10000);
    return 0;
}

var failed = 0;
foreach (var (name, test) in EngineTests.All().Concat(GoldenTests.All()))
{
    var sw = Stopwatch.StartNew();
    try
    {
        test();
        Console.WriteLine($"ok    {name}  ({sw.ElapsedMilliseconds} ms)");
    }
    catch (Exception e)
    {
        failed++;
        Console.WriteLine($"FAIL  {name}\n      {e.Message.Replace("\n", "\n      ")}");
        if (e is not AssertException) Console.WriteLine(e.StackTrace);
    }
}
Console.WriteLine(failed == 0 ? "all passed" : $"{failed} failed");
return failed == 0 ? 0 : 1;

namespace WordLayers.Tests
{
    public sealed class AssertException(string message) : Exception(message);

    public static class Check
    {
        public static void That(bool ok, string what)
        {
            if (!ok) throw new AssertException(what);
        }

        public static void Equal<T>(T expected, T actual, string what)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new AssertException($"{what}: expected {expected}, got {actual}");
        }

        /// <summary>An edit that must be refused and leave the draft exactly as it was.</summary>
        public static void Fail(Editor ed, Action a, string what)
        {
            var before = Json.Dumps(ed.Data);
            Throws<EditException>(a, what);
            Equal(before, Json.Dumps(ed.Data), $"{what}: draft rolled back");
        }

        public static void Throws<TException>(Action a, string what) where TException : Exception
        {
            try { a(); }
            catch (TException) { return; }
            throw new AssertException($"{what}: expected {typeof(TException).Name}");
        }
    }

    /// <summary>Made-up drafts for tests.</summary>
    public static class Fixtures
    {
        public static JsonObject Style(int length) => new()
        {
            ["fill"] = new JsonObject
            {
                ["content"] = new JsonObject
                {
                    ["render_type"] = "solid",
                    ["solid"] = new JsonObject { ["color"] = new JsonArray(1, 1, 1) },
                },
            },
            ["font"] = new JsonObject { ["path"] = "C:/x/en.ttf", ["id"] = "" },
            ["size"] = 15,
            ["range"] = new JsonArray(0, length),
        };

        /// <summary>The same project as make_project() in the Python tests: one clip, plus a Timelines mirror.</summary>
        public static string MakeProject(string text = "this is a test of incredible things", int seconds = 7)
        {
            var root = Path.Combine(Directory.CreateTempSubdirectory("wl-").FullName, "proj");
            Directory.CreateDirectory(Path.Combine(root, "Timelines", "t1"));
            var content = new JsonObject { ["text"] = text, ["styles"] = new JsonArray(Style(text.Length)) };
            var draft = new JsonObject
            {
                ["id"] = "D1", ["fps"] = 30.0, ["duration"] = seconds * 1_000_000L,
                ["canvas_config"] = new JsonObject { ["width"] = 1920, ["height"] = 1080 },
                ["tracks"] = new JsonArray(
                    new JsonObject { ["id"] = "V", ["type"] = "video", ["segments"] = new JsonArray() },
                    new JsonObject
                    {
                        ["id"] = "T", ["type"] = "text", ["flag"] = 0, ["name"] = "",
                        ["segments"] = new JsonArray(new JsonObject
                        {
                            ["id"] = "S1", ["material_id"] = "M1", ["extra_material_refs"] = new JsonArray("A1"),
                            ["target_timerange"] = new JsonObject { ["start"] = 0, ["duration"] = seconds * 1_000_000L },
                            ["source_timerange"] = null,
                            ["clip"] = new JsonObject
                            {
                                ["scale"] = new JsonObject { ["x"] = 1.0, ["y"] = 1.0 }, ["rotation"] = 0.0,
                                ["transform"] = new JsonObject { ["x"] = 0.0, ["y"] = 0.0 },
                            },
                            ["render_index"] = 14000, ["track_render_index"] = 1,
                        }),
                    }),
                ["materials"] = new JsonObject
                {
                    ["texts"] = new JsonArray(new JsonObject
                    {
                        ["id"] = "M1", ["content"] = Json.Dumps(content), ["check_flag"] = 7,
                        ["text_color"] = "#FFFFFF", ["font_size"] = 15.0,
                    }),
                    ["material_animations"] = new JsonArray(new JsonObject
                    {
                        ["id"] = "A1", ["type"] = "sticker_animation", ["animations"] = new JsonArray(),
                    }),
                },
            };
            var text1 = Json.Dumps(draft);
            File.WriteAllText(Path.Combine(root, Files.DraftName), text1);
            File.WriteAllText(Path.Combine(root, "Timelines", "t1", Files.DraftName), text1);
            return root;
        }
    }
}
