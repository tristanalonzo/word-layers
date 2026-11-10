using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace WordLayers.Engine;

/// <summary>A problem the user can understand and act on.</summary>
public class EditException(string message) : Exception(message);

/// <summary>Small helpers shared by the editor: ids, colors, text content, times.</summary>
public static partial class Draft
{
    /// <summary>Makes new ids. Tests replace it with a counter.</summary>
    public static Func<string> NewId { get; set; } = DefaultNewId;

    /// <summary>New unique id in CapCut's own format (uppercase, third group lowercase).</summary>
    public static string DefaultNewId()
    {
        var p = Guid.NewGuid().ToString().ToUpperInvariant().Split('-');
        p[2] = p[2].ToLowerInvariant();
        return string.Join("-", p);
    }

    // ------------------------------------------------------------ colors

    public static string RgbHex(JsonNode? c)
    {
        try
        {
            if (c is not JsonArray a || a.Count < 3) return "#FFFFFF";
            var sb = new StringBuilder("#");
            for (var i = 0; i < 3; i++)
            {
                var v = Math.Max(0, Math.Min(255, PyRound(Json.AsNum(a[i]) * 255)));
                sb.Append(((long)v).ToString("X2", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }
        catch (Exception e) when (e is InvalidDataException or FormatException)
        {
            return "#FFFFFF";
        }
    }

    public static JsonArray HexRgb(string? hex)
    {
        var h = (hex ?? "None").TrimStart('#');
        if (!HexColor().IsMatch(h)) throw new EditException($"Not a color: #{h}");
        return new JsonArray(
            Json.Float(int.Parse(h[0..2], NumberStyles.HexNumber) / 255.0),
            Json.Float(int.Parse(h[2..4], NumberStyles.HexNumber) / 255.0),
            Json.Float(int.Parse(h[4..6], NumberStyles.HexNumber) / 255.0));
    }

    [GeneratedRegex("^[0-9a-fA-F]{6}$")]
    private static partial Regex HexColor();

    /// <summary>Python's round(): halves go to the even neighbour.</summary>
    public static double PyRound(double v) => Math.Round(v, MidpointRounding.ToEven);

    /// <summary>Python's round(v, digits).</summary>
    public static double PyRound(double v, int digits) =>
        double.Parse(Math.Round((decimal)v, digits, MidpointRounding.ToEven).ToString(CultureInfo.InvariantCulture),
                     CultureInfo.InvariantCulture);

    // ------------------------------------------------------------ text

    /// <summary>Letters and digits in a word.</summary>
    public static int Letters(string word) =>
        word.EnumerateRunes().Count(r => Rune.IsLetter(r) || Rune.IsNumber(r));

    /// <summary>Python's str.isspace() for one character.</summary>
    public static bool IsSpace(char c) => char.IsWhiteSpace(c) || c is >= '\x1c' and <= '\x1f';

    /// <summary>Runs of non-space characters: (start, length) in UTF-16 units.</summary>
    public static List<(int Start, int Length)> Words(string text)
    {
        var words = new List<(int, int)>();
        var i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && IsSpace(text[i])) i++;
            var start = i;
            while (i < text.Length && !IsSpace(text[i])) i++;
            if (i > start) words.Add((start, i - start));
        }
        return words;
    }

    /// <summary>Python's str.split() with no arguments.</summary>
    public static List<string> SplitWords(string text) => Words(text).Select(w => text.Substring(w.Start, w.Length)).ToList();

    /// <summary>Python's str.strip() with no arguments.</summary>
    public static string Strip(string text)
    {
        int a = 0, b = text.Length;
        while (a < b && IsSpace(text[a])) a++;
        while (b > a && IsSpace(text[b - 1])) b--;
        return text[a..b];
    }

    /// <summary>Style ranges may be counted in different units depending on the CapCut version.</summary>
    public static readonly Func<string, long>[] Units =
    [
        s => s.EnumerateRunes().Count(),             // characters
        s => s.Length,                               // UTF-16 units
        s => s.Length * 2L,                          // UTF-16 bytes
        s => Encoding.UTF8.GetByteCount(s),          // UTF-8 bytes
    ];

    public static bool ValidRange(JsonNode? st)
    {
        if (st is not JsonObject o || o["range"] is not JsonArray r || r.Count != 2) return false;
        return Json.IsInt(r[0]) && Json.IsInt(r[1]);
    }

    public static Func<string, long> DetectUnit(string text, IEnumerable<JsonNode?> styles)
    {
        var ends = styles.Where(ValidRange).Select(s => Json.AsInt(s!["range"]![1])).ToList();
        if (ends.Count > 0)
        {
            var max = ends.Max();
            foreach (var measure in Units)
                if (measure(text) == max) return measure;
        }
        return Units[1];
    }

    /// <summary>Parsed content of a text material, or null if it is not plain text.</summary>
    public static JsonObject? ReadContent(JsonObject? material)
    {
        if (material is null) return null;
        var raw = material.TryGetPropertyValue("content", out var c) ? c : Json.Str("");
        var text = Json.AsStr(raw);
        if (text is null) return null;
        try
        {
            if (Json.Parse(text) is JsonObject content && Json.AsStr(content["text"]) is not null) return content;
        }
        catch (System.Text.Json.JsonException) { }
        return null;
    }

    /// <summary>(word, content JSON) for each word, with style ranges cut down to the word.</summary>
    public static List<(string Word, string Content)> SplitContent(JsonObject content)
    {
        var text = Json.AsStr(content["text"])!;
        var styles = content["styles"] is JsonArray sa && sa.Count > 0 ? sa.ToList() : [];
        var measure = DetectUnit(text, styles);
        var output = new List<(string, string)>();
        foreach (var (start, length) in Words(text))
        {
            long ws = measure(text[..start]), we = measure(text[..(start + length)]);
            var newStyles = new JsonArray();
            foreach (var st in styles)
            {
                if (!ValidRange(st)) continue;
                var range = (JsonArray)st!["range"]!;
                long a = Math.Max(Json.AsInt(range[0]), ws), b = Math.Min(Json.AsInt(range[1]), we);
                if (a < b)
                {
                    var ns = (JsonObject)st.DeepClone();
                    ns["range"] = new JsonArray(Json.Int(a - ws), Json.Int(b - ws));
                    newStyles.Add(ns);
                }
            }
            if (newStyles.Count == 0 && styles.Count > 0)
            {
                var ns = (JsonObject)styles[0]!.DeepClone();
                ns["range"] = new JsonArray(Json.Int(0), Json.Int(we - ws));
                newStyles.Add(ns);
            }
            var word = text.Substring(start, length);
            var nc = (JsonObject)content.DeepClone();
            nc["text"] = word;
            if (content.ContainsKey("styles")) nc["styles"] = newStyles;
            output.Add((word, Json.Dumps(nc)));
        }
        return output;
    }

    /// <summary>Shrink in and out animations so they fit inside a shorter clip.</summary>
    public static void FitAnimations(JsonObject material, long clipDur)
    {
        if (material["animations"] is not JsonArray anims) return;
        bool Ok(JsonNode? a, string kind) =>
            a is JsonObject o && Json.AsStr(o["type"]) == kind && Json.IsNum(o["duration"]);
        var ins = anims.Where(a => Ok(a, "in")).Cast<JsonObject>().ToList();
        var outs = anims.Where(a => Ok(a, "out")).Cast<JsonObject>().ToList();
        var both = ins.Concat(outs).ToList();
        // Python sums ints as ints and switches to float when any duration is a float
        var anyFloat = both.Any(a => Json.KindOf(a["duration"]) == Json.Kind.Float);
        double total = anyFloat ? both.Sum(a => Json.AsNum(a["duration"])) : both.Sum(a => Json.AsInt(a["duration"]));
        var scale = total > 0 ? Math.Min(1.0, clipDur / total) : 1.0;
        foreach (var a in both)
            a["duration"] = Json.Int((long)(Json.AsNum(a["duration"]) * scale));
        foreach (var a in ins) a["start"] = Json.Int(0);
        foreach (var a in outs) a["start"] = Json.Int(Math.Max(0, clipDur - Json.AsInt(a["duration"])));
    }

    // ------------------------------------------------------------ segments and times

    public static JsonObject Range(JsonObject seg) => (JsonObject)seg["target_timerange"]!;
    public static long SegStart(JsonObject seg) => Json.AsInt(Range(seg)["start"]);
    public static long SegDur(JsonObject seg) => Json.AsInt(Range(seg)["duration"]);
    public static long SegEnd(JsonObject seg) => SegStart(seg) + SegDur(seg);

    public static bool HasTime(JsonNode? seg) =>
        seg is JsonObject o && o["target_timerange"] is JsonObject tr && Json.IsInt(tr["start"]) && Json.IsInt(tr["duration"]);

    /// <summary>Split n words into groups no larger than `biggest`, as evenly as possible.</summary>
    public static List<int> ChunkSizes(int n, int biggest)
    {
        var k = (n + biggest - 1) / biggest;
        int b = n / k, extra = n % k;
        return [.. Enumerable.Repeat(b + 1, extra), .. Enumerable.Repeat(b, k - extra)];
    }
}
