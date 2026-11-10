using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WordLayers.Engine;

/// <summary>
/// Reading and writing CapCut's JSON.
///
/// Numbers read from a file keep their original text. Numbers the engine writes
/// follow the Python version: whole numbers for times and indexes, and decimals
/// (always with a point, like 1.0) for positions, sizes and colors.
/// </summary>
public static class Json
{
    static readonly JsonDocumentOptions DocOptions = new() { MaxDepth = 512 };

    public static JsonNode? Parse(string text) => JsonNode.Parse(text, null, DocOptions);

    /// <summary>UTF-8 bytes, with or without a byte order mark.</summary>
    public static JsonNode? ParseBytes(byte[] raw)
    {
        var text = new UTF8Encoding(false, true).GetString(raw);
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];
        return Parse(text);
    }

    // ------------------------------------------------------------ creating values

    public static JsonValue Int(long v) => JsonValue.Create(v);
    public static JsonValue Float(double v) => JsonValue.Create(v);
    public static JsonValue Str(string v) => JsonValue.Create(v);
    public static JsonValue Bool(bool v) => JsonValue.Create(v);

    // ------------------------------------------------------------ reading values

    public enum Kind { None, Null, Bool, Int, Float, String, Object, Array }

    public static Kind KindOf(JsonNode? n)
    {
        switch (n)
        {
            case null: return Kind.Null;
            case JsonObject: return Kind.Object;
            case JsonArray: return Kind.Array;
            case JsonValue v:
                if (v.TryGetValue<JsonElement>(out var el))
                {
                    return el.ValueKind switch
                    {
                        JsonValueKind.String => Kind.String,
                        JsonValueKind.True or JsonValueKind.False => Kind.Bool,
                        JsonValueKind.Null => Kind.Null,
                        JsonValueKind.Number => IsWholeText(el.GetRawText()) ? Kind.Int : Kind.Float,
                        _ => Kind.None,
                    };
                }
                if (v.TryGetValue<long>(out _) || v.TryGetValue<int>(out _)) return Kind.Int;
                if (v.TryGetValue<double>(out _) || v.TryGetValue<float>(out _) || v.TryGetValue<decimal>(out _)) return Kind.Float;
                if (v.TryGetValue<bool>(out _)) return Kind.Bool;
                if (v.TryGetValue<string>(out _)) return Kind.String;
                return Kind.None;
        }
        return Kind.None;
    }

    static bool IsWholeText(string raw) => raw.IndexOfAny(['.', 'e', 'E']) < 0;

    /// <summary>Python's isinstance(x, int) for JSON values (booleans excluded).</summary>
    public static bool IsInt(JsonNode? n) => KindOf(n) == Kind.Int;

    /// <summary>Python's isinstance(x, (int, float)).</summary>
    public static bool IsNum(JsonNode? n) => KindOf(n) is Kind.Int or Kind.Float;

    public static long AsInt(JsonNode? n)
    {
        if (n is JsonValue v)
        {
            if (v.TryGetValue<JsonElement>(out var el) && el.ValueKind == JsonValueKind.Number)
                return el.TryGetInt64(out var l) ? l : (long)el.GetDouble();
            if (v.TryGetValue<long>(out var a)) return a;
            if (v.TryGetValue<int>(out var b)) return b;
            if (v.TryGetValue<double>(out var c)) return (long)c;
        }
        throw new InvalidDataException("Expected a whole number.");
    }

    public static double AsNum(JsonNode? n)
    {
        if (n is JsonValue v)
        {
            if (v.TryGetValue<JsonElement>(out var el))
            {
                if (el.ValueKind == JsonValueKind.Number) return el.GetDouble();
                if (el.ValueKind == JsonValueKind.True) return 1;
                if (el.ValueKind == JsonValueKind.False) return 0;
                if (el.ValueKind == JsonValueKind.String) return double.Parse(el.GetString()!, CultureInfo.InvariantCulture);
            }
            if (v.TryGetValue<double>(out var d)) return d;
            if (v.TryGetValue<long>(out var l)) return l;
            if (v.TryGetValue<int>(out var i)) return i;
            if (v.TryGetValue<float>(out var f)) return f;
            if (v.TryGetValue<bool>(out var b)) return b ? 1 : 0;
            if (v.TryGetValue<string>(out var s)) return double.Parse(s, CultureInfo.InvariantCulture);
        }
        throw new InvalidDataException("Expected a number.");
    }

    /// <summary>Python's float(x): numbers, booleans and numeric strings.</summary>
    public static double ToFloat(JsonNode? n, double fallback)
    {
        if (n is null) return fallback;
        try { return AsNum(n); } catch (Exception e) when (e is InvalidDataException or FormatException) { return fallback; }
    }

    public static string? AsStr(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public static bool AsBool(JsonNode? n) => Truthy(n);

    /// <summary>Python truthiness.</summary>
    public static bool Truthy(JsonNode? n)
    {
        switch (KindOf(n))
        {
            case Kind.Null or Kind.None: return false;
            case Kind.Object: return ((JsonObject)n!).Count > 0;
            case Kind.Array: return ((JsonArray)n!).Count > 0;
            case Kind.String: return AsStr(n)!.Length > 0;
            case Kind.Bool:
                var v = (JsonValue)n!;
                if (v.TryGetValue<JsonElement>(out var el)) return el.ValueKind == JsonValueKind.True;
                return v.GetValue<bool>();
            default: return AsNum(n) != 0;
        }
    }

    public static JsonObject? Obj(JsonNode? n) => n as JsonObject;
    public static JsonArray? Arr(JsonNode? n) => n as JsonArray;

    /// <summary>obj.get(key) as an object, or an empty detached object (Python's `x.get(k) or {}`).</summary>
    public static JsonObject ObjOrEmpty(JsonNode? n) => n is JsonObject o && o.Count > 0 ? o : new JsonObject();

    public static JsonNode? Clone(JsonNode? n) => n?.DeepClone();

    /// <summary>
    /// Python's `d.setdefault(key, {})`. A missing key gets a new object. A key holding
    /// something else is an error, as it would be in the Python version.
    /// </summary>
    public static JsonObject SetDefaultObj(JsonObject o, string key)
    {
        if (!o.TryGetPropertyValue(key, out var v)) { var created = new JsonObject(); o[key] = created; return created; }
        return v as JsonObject ?? throw new InvalidDataException($"\"{key}\" is not an object.");
    }

    public static JsonArray SetDefaultArr(JsonObject o, string key)
    {
        if (!o.TryGetPropertyValue(key, out var v)) { var created = new JsonArray(); o[key] = created; return created; }
        return v as JsonArray ?? throw new InvalidDataException($"\"{key}\" is not a list.");
    }

    /// <summary>Replace the items of an array with these nodes (which may already be in it).</summary>
    public static void ReplaceItems(JsonArray arr, IEnumerable<JsonNode?> items)
    {
        var list = items.ToList();
        arr.Clear();
        foreach (var n in list) arr.Add(n);
    }

    /// <summary>Remove a node from whichever array or object holds it.</summary>
    public static void Detach(JsonNode n)
    {
        switch (n.Parent)
        {
            case JsonArray a: a.Remove(n); break;
            case JsonObject o:
                var key = o.First(kv => ReferenceEquals(kv.Value, n)).Key;
                o.Remove(key);
                break;
        }
    }

    /// <summary>Strings stored in an array, skipping anything else.</summary>
    public static IEnumerable<string> Strings(JsonNode? n) =>
        n is JsonArray a ? a.Select(AsStr).Where(s => s is not null)!.Cast<string>() : [];

    // ------------------------------------------------------------ writing

    /// <summary>Compact JSON, like Python's json.dumps(obj, ensure_ascii=False, separators=(",", ":")).</summary>
    public static string Dumps(JsonNode? n)
    {
        var sb = new StringBuilder(1 << 16);
        Write(sb, n, 0, 0);
        return sb.ToString();
    }

    /// <summary>Indented JSON for the tool's own small files.</summary>
    public static string DumpsIndented(JsonNode? n, int indent = 1)
    {
        var sb = new StringBuilder();
        Write(sb, n, indent, 0);
        return sb.ToString();
    }

    static void Write(StringBuilder sb, JsonNode? n, int indent, int depth)
    {
        switch (n)
        {
            case null:
                sb.Append("null");
                return;
            case JsonObject o:
                if (o.Count == 0) { sb.Append("{}"); return; }
                sb.Append('{');
                var first = true;
                foreach (var (key, value) in o)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    NewLine(sb, indent, depth + 1);
                    WriteString(sb, key);
                    sb.Append(indent > 0 ? ": " : ":");
                    Write(sb, value, indent, depth + 1);
                }
                NewLine(sb, indent, depth);
                sb.Append('}');
                return;
            case JsonArray a:
                if (a.Count == 0) { sb.Append("[]"); return; }
                sb.Append('[');
                for (var i = 0; i < a.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    NewLine(sb, indent, depth + 1);
                    Write(sb, a[i], indent, depth + 1);
                }
                NewLine(sb, indent, depth);
                sb.Append(']');
                return;
            case JsonValue v:
                WriteValue(sb, v);
                return;
        }
    }

    static void NewLine(StringBuilder sb, int indent, int depth)
    {
        if (indent > 0) sb.Append('\n').Append(' ', indent * depth);
    }

    static void WriteValue(StringBuilder sb, JsonValue v)
    {
        if (v.TryGetValue<JsonElement>(out var el))
        {
            switch (el.ValueKind)
            {
                case JsonValueKind.String: WriteString(sb, el.GetString()!); return;
                case JsonValueKind.Number: sb.Append(el.GetRawText()); return;
                case JsonValueKind.True: sb.Append("true"); return;
                case JsonValueKind.False: sb.Append("false"); return;
                default: sb.Append("null"); return;
            }
        }
        if (v.TryGetValue<string>(out var s)) { WriteString(sb, s); return; }
        if (v.TryGetValue<bool>(out var b)) { sb.Append(b ? "true" : "false"); return; }
        if (v.TryGetValue<long>(out var l)) { sb.Append(l.ToString(CultureInfo.InvariantCulture)); return; }
        if (v.TryGetValue<int>(out var i)) { sb.Append(i.ToString(CultureInfo.InvariantCulture)); return; }
        if (v.TryGetValue<double>(out var d)) { sb.Append(PyFloat(d)); return; }
        if (v.TryGetValue<float>(out var f)) { sb.Append(PyFloat(f)); return; }
        if (v.TryGetValue<decimal>(out var m)) { sb.Append(PyFloat((double)m)); return; }
        sb.Append(v.ToJsonString());
    }

    /// <summary>Python's string escaping with ensure_ascii=False.</summary>
    static void WriteString(StringBuilder sb, string s)
    {
        sb.Append('"');
        foreach (var c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                default:
                    if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }

    /// <summary>Python's repr() of a float: shortest round-trip digits, always with a point or an exponent.</summary>
    public static string PyFloat(double d)
    {
        if (double.IsNaN(d)) return "NaN";
        if (double.IsPositiveInfinity(d)) return "Infinity";
        if (double.IsNegativeInfinity(d)) return "-Infinity";
        if (d == 0) return double.IsNegative(d) ? "-0.0" : "0.0";

        var r = d.ToString("R", CultureInfo.InvariantCulture);
        var neg = r[0] == '-';
        if (neg) r = r[1..];
        var exp10 = 0;
        var mant = r;
        var ei = r.IndexOfAny(['E', 'e']);
        if (ei >= 0)
        {
            exp10 = int.Parse(r[(ei + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            mant = r[..ei];
        }
        var dot = mant.IndexOf('.');
        var intPart = dot >= 0 ? mant[..dot] : mant;
        var frac = dot >= 0 ? mant[(dot + 1)..] : "";
        var all = intPart + frac;
        var point = intPart.Length + exp10;           // decimal point position within `all`
        var lead = all.Length - all.TrimStart('0').Length;
        all = all.TrimStart('0');
        point -= lead;
        all = all.TrimEnd('0');
        if (all.Length == 0) return neg ? "-0.0" : "0.0";

        var e = point - 1;
        string text;
        if (e >= -4 && e < 16)
        {
            if (point <= 0) text = "0." + new string('0', -point) + all;
            else if (point >= all.Length) text = all + new string('0', point - all.Length) + ".0";
            else text = all[..point] + "." + all[point..];
        }
        else
        {
            var m = all.Length == 1 ? all : all[0] + "." + all[1..];
            text = m + "e" + (e < 0 ? "-" : "+") + Math.Abs(e).ToString("00", CultureInfo.InvariantCulture);
        }
        return neg ? "-" + text : text;
    }
}
