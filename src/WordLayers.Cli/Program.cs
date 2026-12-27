// The wordlayers command: split and layer a project's text clips without the window.
using System.Text.Json.Nodes;
using WordLayers.Engine;

const string Help = """
    Word Layers: word-by-word captions for CapCut projects.

      wordlayers list                     list your CapCut projects
      wordlayers show PROJECT             number the text clips in a project
      wordlayers apply PROJECT [options]  back up, split into words, layer short words, save
      wordlayers restore PROJECT          put the newest backup back

    PROJECT is a project name from the list, or a path to its folder.

    Options for apply:
      --clips 1-5,8     only these clips, numbered as in show (default: every text clip)
      --split-only      do not layer
      --short N         a word with N letters or fewer is short (1 to 20)
      --group N         most words in one layered group (2 to 8)
      --side-by-side    place layered words in a row
      --stacked         place layered words top to bottom
      --dry-run         show what would change, save nothing

    Options for show and apply:
      --timeline N      which timeline, when a project has more than one (default: 1)

    Quit CapCut before apply or restore.
    """;

try
{
    return Run(args);
}
catch (Exception e) when (e is EditException or UsageException or IOException or UnauthorizedAccessException)
{
    var message = e.Message.StartsWith("CAPCUT:") ? "CapCut is open. Quit it, then run this again. Nothing was changed."
        : e.Message.StartsWith("CHANGED:") ? "The project changed while this was running. Nothing was saved. Run it again."
        : e.Message;
    Console.Error.WriteLine(message);
    return 1;
}

static int Run(string[] args)
{
    if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
    {
        Console.WriteLine(Help);
        return 0;
    }
    if (args[0] == "list")
    {
        if (args.Length > 1) throw new UsageException("list takes no options.");
        var projects = Files.ListProjects(int.MaxValue);
        if (projects.Count == 0) throw new UsageException("No CapCut projects found. Pass the project folder's path instead.");
        foreach (var p in projects) Console.WriteLine($"{p.Modified:yyyy-MM-dd HH:mm}  {p.Name}");
        return 0;
    }
    if (args[0] is not ("show" or "apply" or "restore"))
        throw new UsageException($"Unknown command: {args[0]}. Run: wordlayers help");

    var options = Options.Parse(args[0], args.Skip(1));
    var folder = FindProject(options.Project);
    switch (args[0])
    {
        case "show": Show(Open(folder, options)); break;
        case "apply": Apply(folder, options); break;
        default: Console.WriteLine($"Restored backup {Files.RestoreLatestBackup(folder)}."); break;
    }
    return 0;
}

static string FindProject(string name)
{
    if (Files.DraftsRoot() is { } root && name.IndexOfAny(['/', '\\']) < 0 && name is not ("." or "..")
        && Directory.Exists(Path.Combine(root, name)))
        return Path.Combine(root, name);
    if (Directory.Exists(name)) return Path.GetFullPath(name);
    throw new UsageException($"No project called \"{name}\". Run: wordlayers list");
}

static Editor Open(string folder, Options options)
{
    var ed = new Editor(folder, options.Timeline - 1);
    if (options.Timeline > ed.DocLabels.Count)
        throw new UsageException($"This project has {ed.DocLabels.Count} timeline(s).");
    return ed;
}

static List<ClipView> Clips(Editor ed) =>
    ed.View().Tracks.SelectMany((t, i) => t.Clips.Select(c => (Clip: c, Track: i)))
      .OrderBy(x => x.Clip.Start).ThenBy(x => x.Track).Select(x => x.Clip).ToList();

/// <summary>Says how many clips on text tracks the engine cannot edit, or nothing when there are none.</summary>
static string? Skipped(Editor ed)
{
    var all = (ed.Data["tracks"] as JsonArray ?? []).OfType<JsonObject>()
        .Where(t => Json.AsStr(t["type"]) == "text").Sum(t => (t["segments"] as JsonArray)?.Count ?? 0);
    var skipped = all - Clips(ed).Count;
    return skipped > 0 ? $"{skipped} clips are not plain text (such as CapCut text templates) and cannot be split or layered." : null;
}

static void Show(Editor ed)
{
    if (ed.DocLabels.Count > 1)
        Console.WriteLine("Timelines: " + string.Join(", ", ed.DocLabels.Select((l, i) => $"{i + 1} = {l}")));
    var clips = Clips(ed);
    if (clips.Count == 0) Console.WriteLine("No plain text clips.");
    for (var i = 0; i < clips.Count; i++)
    {
        var c = clips[i];
        var notes = (c.Locked ? "  [locked]" : "") + (c.Group is null ? "" : "  [layered]") + (c.Hidden ? "  [disabled]" : "");
        Console.WriteLine($"{i + 1,4}  {Time(c.Start)} - {Time(c.End)}  {string.Join(" ", c.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))}{notes}");
    }
    if (Skipped(ed) is { } note) Console.WriteLine(note);
}

static string Time(long us) => $"{us / 60_000_000}:{us / 10_000 % 6000 / 100:00}.{us / 10_000 % 100:00}";

static void Apply(string folder, Options options)
{
    if (!options.DryRun && Files.CapCutRunning()) throw new EditException("CAPCUT: CapCut is open.");
    var ed = Open(folder, options);
    if (options.Short is { } s) ed.Settings.ShortMax = s;
    if (options.Group is { } g) ed.Settings.GroupMax = g;
    if (options.Direction is { } d) ed.Settings.Direction = d;

    var clips = Clips(ed);
    if (clips.Count == 0) throw new UsageException("This timeline has no plain text clips. " + Skipped(ed));
    if (Skipped(ed) is { } note) Console.WriteLine(note);
    if (options.Clips is { } wanted && wanted.Max() > clips.Count)
        throw new UsageException($"--clips: this timeline has {clips.Count} plain text clips.");
    var ids = (options.Clips is null ? clips : options.Clips.Select(n => clips[n - 1])).Select(c => c.Id).ToList();

    var split = ed.Split(ids);
    var layered = options.SplitOnly ? 0 : ed.Layer(ids.Concat(split.Ids).ToList());
    var summary = $"{split.Count} clips split into {split.Ids.Count} words, {layered} groups layered.";
    if (split.Count == 0 && layered == 0)
    {
        Console.WriteLine("Nothing to change.");
        return;
    }
    if (options.DryRun)
    {
        Console.WriteLine("Dry run, nothing saved: " + summary);
        return;
    }
    var saved = ed.Save();
    Console.WriteLine(summary);
    Console.WriteLine($"Saved. Backup: {Path.Combine(folder, Files.BackupDir, saved.Backup)}");
}

sealed class UsageException(string message) : Exception(message);

sealed class Options
{
    public string Project = "";
    public List<int>? Clips;
    public bool SplitOnly, DryRun;
    public int? Short, Group;
    public string? Direction;
    public int Timeline = 1;

    public static Options Parse(string command, IEnumerable<string> args)
    {
        var o = new Options();
        var rest = new Queue<string>(args);
        while (rest.TryDequeue(out var a))
        {
            if (!a.StartsWith("--"))
            {
                if (o.Project != "") throw new UsageException("Give one project. Put quotes around a name with spaces.");
                o.Project = a;
                continue;
            }
            if (command != "apply" && !(command == "show" && a == "--timeline"))
                throw new UsageException($"{command} does not take {a}.");
            switch (a)
            {
                case "--clips": o.Clips = ParseClips(Value(a)); break;
                case "--split-only": o.SplitOnly = true; break;
                case "--dry-run": o.DryRun = true; break;
                case "--side-by-side": o.Direction = Settings.Horizontal; break;
                case "--stacked": o.Direction = Settings.Vertical; break;
                case "--short": o.Short = Number(a, Value(a), 1, 20); break;
                case "--group": o.Group = Number(a, Value(a), 2, 8); break;
                case "--timeline": o.Timeline = Number(a, Value(a), 1, 1000); break;
                default: throw new UsageException($"Unknown option: {a}. Run: wordlayers help");
            }
        }
        if (o.Project == "") throw new UsageException($"Which project? Run: wordlayers {command} PROJECT");
        return o;

        string Value(string name) =>
            rest.TryDequeue(out var v) ? v : throw new UsageException($"{name} needs a value.");
    }

    static int Number(string name, string text, int min, int max) =>
        int.TryParse(text, out var n) && n >= min && n <= max ? n
            : throw new UsageException($"{name} must be a number from {min} to {max}.");

    static List<int> ParseClips(string text)
    {
        var found = new SortedSet<int>();
        foreach (var part in text.Split(','))
        {
            var ends = part.Split('-');
            if (ends.Length > 2) throw new UsageException("--clips looks like 1-5,8.");
            var from = Number("--clips", ends[0].Trim(), 1, 100_000);
            var to = Number("--clips", ends[^1].Trim(), 1, 100_000);
            if (to < from) throw new UsageException("--clips looks like 1-5,8.");
            for (var i = from; i <= to; i++) found.Add(i);
        }
        return [.. found];
    }
}
