using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace WordLayers.Engine;

public sealed record ProjectInfo(string Name, string Path, DateTime Modified);

/// <summary>One timeline of a project: the files that hold it and its parsed data.</summary>
public sealed class DraftDocument
{
    public List<string> Files { get; } = [];
    public Dictionary<string, string> Hashes { get; } = new(StringComparer.OrdinalIgnoreCase);
    public required JsonObject Data { get; init; }
    public string Label { get; set; } = "";
}

/// <summary>Project folders, settings file, loading drafts, backups.</summary>
public static class Files
{
    /// <summary>The draft file CapCut for Windows reads and writes.</summary>
    public const string DraftName = "draft_content.json";

    /// <summary>The draft file CapCut for Mac reads and writes. Seen in 9.4.0 to 10.0.0 projects.</summary>
    public const string MacDraftName = "draft_info.json";

    public const string BackupDir = "_wordlayers_backups";
    public const string StateName = "_wordlayers_state.json";

    /// <summary>The settings file. Tests point it somewhere else.</summary>
    public static string SettingsFile { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".capcut_word_layers.json");

    public static string Sha256(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    // ------------------------------------------------------------ projects

    /// <summary>
    /// The draft file name to use for a project. On a Mac the Mac name wins: a project
    /// made on Windows and opened on a Mac can still hold old Windows files.
    /// </summary>
    public static string DraftNameIn(string project) =>
        OperatingSystem.IsMacOS() && File.Exists(Path.Combine(project, MacDraftName)) ? MacDraftName : DraftName;

    public static string? DraftsRoot()
    {
        if (OperatingSystem.IsMacOS())
        {
            var mac = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                                   "Movies", "CapCut", "User Data", "Projects", "com.lveditor.draft");
            return Directory.Exists(mac) ? mac : null;
        }
        var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (string.IsNullOrEmpty(local)) return null;
        var p = Path.Combine(local, "CapCut", "User Data", "Projects", "com.lveditor.draft");
        return Directory.Exists(p) ? p : null;
    }

    public static List<ProjectInfo> ListProjects(int limit = 40)
    {
        var root = DraftsRoot();
        if (root is null) return [];
        var found = new List<ProjectInfo>();
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            var f = Path.Combine(dir, DraftNameIn(dir));
            if (File.Exists(f)) found.Add(new ProjectInfo(Path.GetFileName(dir), dir, File.GetLastWriteTime(f)));
        }
        return found.OrderByDescending(p => p.Modified).Take(limit).ToList();
    }

    public static List<string> FindDraftFiles(string project)
    {
        var files = new List<string>();
        var name = DraftNameIn(project);
        var main = Path.Combine(project, name);
        if (File.Exists(main)) files.Add(main);
        var timelines = Path.Combine(project, "Timelines");
        if (Directory.Exists(timelines))
            files.AddRange(Directory.EnumerateFiles(timelines, name, SearchOption.AllDirectories)
                                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
        return files;
    }

    /// <summary>Tells whether CapCut is open. Tests replace it so they do not depend on the real app.</summary>
    public static Func<bool> CapCutRunning { get; set; } = FindCapCut;

    static bool FindCapCut()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) return false;
        try
        {
            var procs = Process.GetProcessesByName("CapCut");
            foreach (var p in procs) p.Dispose();
            return procs.Length > 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // ------------------------------------------------------------ settings file

    public static JsonObject ReadSettingsFile()
    {
        try
        {
            return Json.ParseBytes(File.ReadAllBytes(SettingsFile)) as JsonObject ?? new JsonObject();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
                                    or DecoderFallbackException)
        {
            return new JsonObject();
        }
    }

    public static void WriteSettingsFile(JsonObject d)
    {
        try { File.WriteAllText(SettingsFile, Json.DumpsIndented(d), new UTF8Encoding(false)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static Settings LoadSettings()
    {
        var s = new Settings();
        s.Apply(ReadSettingsFile(), strict: false);
        return s;
    }

    public static void SaveSettings(Settings settings)
    {
        var d = ReadSettingsFile();
        foreach (var (k, v) in settings.ToJson()) d[k] = v?.DeepClone();
        WriteSettingsFile(d);
    }

    /// <summary>A value the window keeps in the settings file (panel sizes and so on).</summary>
    public static JsonNode? ReadWindowSetting(string key) => (ReadSettingsFile()["window"] as JsonObject)?[key]?.DeepClone();

    public static void WriteWindowSetting(string key, JsonNode? value)
    {
        var d = ReadSettingsFile();
        if (d["window"] is not JsonObject w) d["window"] = w = new JsonObject();
        w[key] = value;
        WriteSettingsFile(d);
    }

    /// <summary>CapCut stores a text glow as its own effect material, linked from the clip.</summary>
    public static bool IsGlow(JsonNode? obj) =>
        obj is JsonObject o && (Json.AsStr(o["panel_id"]) == "text_glow" || Json.AsStr(o["type"]) == "bloom");

    public static JsonObject? LoadGlowTemplate()
    {
        var t = ReadSettingsFile()["glow_template"];
        return IsGlow(t) ? (JsonObject)t!.DeepClone() : null;
    }

    public static void SaveGlowTemplate(JsonObject effect)
    {
        var d = ReadSettingsFile();
        d["glow_template"] = effect.DeepClone();
        WriteSettingsFile(d);
    }

    // ------------------------------------------------------------ drafts

    /// <summary>
    /// Group the project's draft files into documents. Files that describe the same
    /// timeline (same draft id, same clips) are one document and are saved together.
    /// </summary>
    public static List<DraftDocument> LoadDocuments(string project)
    {
        var docs = new Dictionary<string, DraftDocument>();
        foreach (var f in FindDraftFiles(project))
        {
            var raw = File.ReadAllBytes(f);
            JsonNode? parsed;
            try { parsed = Json.ParseBytes(raw); }
            catch (Exception e) when (e is System.Text.Json.JsonException or DecoderFallbackException) { continue; }
            if (parsed is not JsonObject data || data["tracks"] is not JsonArray tracks) continue;
            var segIds = tracks.OfType<JsonObject>()
                               .SelectMany(t => t["segments"] as JsonArray ?? [])
                               .OfType<JsonObject>()
                               .Select(s => s["id"]?.ToJsonString() ?? "null")
                               .Distinct()
                               .Order(StringComparer.Ordinal);
            var key = (data["id"]?.ToJsonString() ?? "null") + "|" + string.Join(",", segIds);
            if (!docs.TryGetValue(key, out var doc)) docs[key] = doc = new DraftDocument { Data = data };
            doc.Files.Add(f);
            doc.Hashes[f] = Sha256(raw);
        }
        var output = docs.Values.ToList();
        foreach (var d in output)
        {
            var parent = Path.GetDirectoryName(d.Files[0])!;
            d.Label = SamePath(parent, project) ? "Main timeline" : $"Timeline {Truncate(Path.GetFileName(parent), 8)}";
        }
        return output;
    }

    static string Truncate(string s, int n) => s.Length <= n ? s : s[..n];

    public static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'),
                      StringComparison.OrdinalIgnoreCase);

    /// <summary>Copy the project's draft files and state into a new timestamped backup folder.</summary>
    public static string Backup(string project)
    {
        var name = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
        var dest = Path.Combine(project, BackupDir, name);
        var n = 1;
        while (Directory.Exists(dest))
        {
            n++;
            dest = Path.Combine(project, BackupDir, $"{name}_v{n}");
        }
        var state = Path.Combine(project, StateName);
        foreach (var f in FindDraftFiles(project).Append(state))
        {
            if (!File.Exists(f)) continue;
            var target = Path.Combine(dest, Path.GetRelativePath(project, f));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            CopyWithTimes(f, target);
        }
        return dest;
    }

    static void CopyWithTimes(string from, string to)
    {
        File.Copy(from, to, overwrite: true);
        File.SetLastWriteTimeUtc(to, File.GetLastWriteTimeUtc(from));
    }

    /// <summary>Put the newest backup back. Returns the backup's name.</summary>
    public static string RestoreLatestBackup(string project)
    {
        if (CapCutRunning()) throw new EditException("CapCut is open. Close it completely, then restore again.");
        var root = Path.Combine(project, BackupDir);
        var backups = Directory.Exists(root)
            ? Directory.EnumerateDirectories(root).OrderBy(Directory.GetLastWriteTimeUtc).ToList()
            : [];
        if (backups.Count == 0) throw new EditException("No backups found for this project.");
        var latest = backups[^1];
        var hadState = false;
        foreach (var f in Directory.EnumerateFiles(latest, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(project, Path.GetRelativePath(latest, f));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            CopyWithTimes(f, target);
            hadState |= Path.GetFileName(f) == StateName;
        }
        if (!hadState) File.Delete(Path.Combine(project, StateName));
        return Path.GetFileName(latest);
    }
}
