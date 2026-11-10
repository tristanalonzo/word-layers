using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Media;
using WordLayers.Engine;

namespace WordLayers.App;

public sealed record FontItem(string Path, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// Fonts the user can pick (Windows fonts, CapCut's fonts, fonts used in the project),
/// fonts for the preview, and text measuring for side-by-side layering.
/// </summary>
public sealed class FontCatalog : ITextMeasurer
{
    static readonly string[] Extensions = [".ttf", ".otf"];
    readonly ConcurrentDictionary<string, GlyphTypeface?> _glyphs = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Typeface> _typefaces = new(StringComparer.OrdinalIgnoreCase);
    static readonly Typeface Fallback = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    /// <summary>A font file on a local drive. Network paths are refused: opening one can leak Windows login hashes.</summary>
    public static string? LocalFont(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith(@"\\") || path.StartsWith("//")) return null;
        try
        {
            var p = Path.GetFullPath(path.Replace('/', '\\'));
            return Extensions.Contains(Path.GetExtension(p).ToLowerInvariant()) && File.Exists(p) ? p : null;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException) { return null; }
    }

    GlyphTypeface? Glyphs(string path)
    {
        var local = LocalFont(path);
        if (local is null) return null;
        return _glyphs.GetOrAdd(local, p =>
        {
            try { return new GlyphTypeface(new Uri(p)); }
            catch (Exception e) when (e is IOException or UriFormatException or NotSupportedException or ArgumentException) { return null; }
        });
    }

    static string Pick(IDictionary<System.Globalization.CultureInfo, string> names)
    {
        foreach (var (culture, name) in names)
            if (culture.Name.StartsWith("en", StringComparison.OrdinalIgnoreCase)) return name;
        return names.Values.FirstOrDefault() ?? "";
    }

    /// <summary>Display name: family, plus the face when it is not the regular one.</summary>
    public string NameOf(string path)
    {
        var g = Glyphs(path);
        if (g is null) return Path.GetFileNameWithoutExtension(path);
        var family = Pick(g.Win32FamilyNames);
        if (family.Length == 0) family = Pick(g.FamilyNames);
        var face = Pick(g.Win32FaceNames);
        if (family.Length == 0) return Path.GetFileNameWithoutExtension(path);
        return face.Length == 0 || face is "Regular" or "Normal" ? family : $"{family} {face}";
    }

    /// <summary>Scan the font folders. Slow: run it off the UI thread.</summary>
    public List<FontItem> Scan(IEnumerable<string> alsoInclude)
    {
        var folders = new List<(string Dir, bool Deep)>();
        var windir = Environment.GetEnvironmentVariable("WINDIR");
        if (!string.IsNullOrEmpty(windir)) folders.Add((Path.Combine(windir, "Fonts"), false));
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        folders.Add((Path.Combine(local, "Microsoft", "Windows", "Fonts"), false));
        folders.Add((Path.Combine(local, "CapCut", "User Data", "Cache", "effect"), true));
        folders.Add((Path.Combine(local, "CapCut", "Apps"), true));
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (dir, deep) in folders)
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                var seen = 0;
                var opts = new EnumerationOptions { RecurseSubdirectories = deep, IgnoreInaccessible = true };
                foreach (var f in Directory.EnumerateFiles(dir, "*", opts))
                {
                    if (++seen > 60000 || found.Count > 1500) break;
                    if (Extensions.Contains(Path.GetExtension(f).ToLowerInvariant())) found.Add(f);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        foreach (var p in alsoInclude)
            if (LocalFont(p) is { } lp) found.Add(lp);
        return found.Select(p => new FontItem(Normal(p), NameOf(p)))
                    .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
    }

    /// <summary>CapCut writes font paths with forward slashes.</summary>
    public static string Normal(string path) => path.Replace('\\', '/');

    /// <summary>A typeface for drawing with this font file. Falls back to Segoe UI. UI thread only.</summary>
    public Typeface TypefaceFor(string fontPath)
    {
        if (_typefaces.TryGetValue(fontPath, out var tf)) return tf;
        tf = Fallback;
        var local = LocalFont(fontPath);
        var g = local is null ? null : Glyphs(local);
        if (local is not null && g is not null)
        {
            try
            {
                var family = Pick(g.FamilyNames);
                var dir = new Uri(Path.GetDirectoryName(local)!.TrimEnd('\\') + "\\");
                var ff = new FontFamily(dir, "./" + Path.GetFileName(local) + "#" + family);
                tf = new Typeface(ff, g.Style, g.Weight, g.Stretch);
            }
            catch (Exception e) when (e is ArgumentException or UriFormatException) { }
        }
        _typefaces[fontPath] = tf;
        return tf;
    }

    /// <summary>Text width from the font's own letter widths. Safe to call from any thread.</summary>
    public double Width(string text, string fontPath, double sizePx)
    {
        var g = Glyphs(fontPath);
        if (g is null) return new ApproxMeasurer().Width(text, fontPath, sizePx);
        double width = 0;
        foreach (var r in text.EnumerateRunes())
            width += g.CharacterToGlyphMap.TryGetValue(r.Value, out var glyph) ? g.AdvanceWidths[glyph] * sizePx : sizePx * 0.55;
        return width;
    }
}
