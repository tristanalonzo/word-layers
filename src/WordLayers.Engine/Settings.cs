using System.Text.Json.Nodes;

namespace WordLayers.Engine;

/// <summary>Layering settings. Stored in ~/.capcut_word_layers.json together with other keys.</summary>
public sealed class Settings
{
    public const string Vertical = "vertical";
    public const string Horizontal = "horizontal";

    public int ShortMax { get; set; } = 4;         // a word with this many letters or fewer is "short"
    public int GroupMax { get; set; } = 4;         // most words stacked in one group
    public bool AutoOffset { get; set; } = true;   // place stacked words apart
    public double Gap { get; set; } = 1.0;         // vertical: distance between words, in line heights
    public double ShiftX { get; set; } = 0.0;      // vertical: sideways step per word, in font sizes
    public double PreviewScale { get; set; } = 5.3; // preview pixels per CapCut size point at 1080p
    public string Direction { get; set; } = Vertical; // stack words top to bottom, or side by side
    public double WordGap { get; set; } = 0.3;     // horizontal: space between words, in font sizes

    public Settings Clone() => (Settings)MemberwiseClone();

    static readonly string[] Keys =
        ["short_max", "group_max", "auto_offset", "gap", "shift_x", "preview_scale", "direction", "word_gap"];

    /// <summary>The values that decide where layered words go.</summary>
    internal (bool, double, double, double, string, double) LayoutKey =>
        (AutoOffset, Gap, ShiftX, PreviewScale, Direction, WordGap);

    public JsonObject ToJson() => new()
    {
        ["short_max"] = Json.Int(ShortMax),
        ["group_max"] = Json.Int(GroupMax),
        ["auto_offset"] = Json.Bool(AutoOffset),
        ["gap"] = Json.Float(Gap),
        ["shift_x"] = Json.Float(ShiftX),
        ["preview_scale"] = Json.Float(PreviewScale),
        ["direction"] = Json.Str(Direction),
        ["word_gap"] = Json.Float(WordGap),
    };

    /// <summary>
    /// Apply known keys from a patch, converting like the Python version (int(), float(), bool()).
    /// With `strict` false, values of the wrong type are skipped instead (used when reading the file).
    /// </summary>
    public void Apply(JsonObject? patch, bool strict = true)
    {
        if (patch is null) return;
        foreach (var key in Keys)
        {
            if (!patch.TryGetPropertyValue(key, out var v)) continue;
            if (key == "direction")
            {
                if (Json.AsStr(v) is Vertical or Horizontal) Direction = Json.AsStr(v)!;
                else if (strict) throw new EditException("Direction must be vertical or horizontal.");
                continue;
            }
            if (!strict && Json.KindOf(v) is not (Json.Kind.Int or Json.Kind.Float or Json.Kind.Bool)) continue;
            switch (key)
            {
                case "short_max": ShortMax = (int)Math.Truncate(Json.AsNum(v)); break;
                case "group_max": GroupMax = (int)Math.Truncate(Json.AsNum(v)); break;
                case "auto_offset": AutoOffset = Json.Truthy(v); break;
                case "gap": Gap = Json.AsNum(v); break;
                case "shift_x": ShiftX = Json.AsNum(v); break;
                case "preview_scale": PreviewScale = Json.AsNum(v); break;
                case "word_gap": WordGap = Json.AsNum(v); break;
            }
        }
    }

    public void Clamp()
    {
        ShortMax = Math.Max(1, Math.Min(20, ShortMax));
        GroupMax = Math.Max(2, Math.Min(8, GroupMax));
        PreviewScale = Math.Max(0.5, Math.Min(30.0, PreviewScale));
        WordGap = Math.Max(-1.0, Math.Min(5.0, WordGap));
    }
}

/// <summary>Measures text so words can be placed side by side. The window supplies a real one.</summary>
public interface ITextMeasurer
{
    /// <summary>Width in pixels of `text` drawn with the font file at `fontPath` (may be empty) at `sizePx` pixels.</summary>
    double Width(string text, string fontPath, double sizePx);
}

/// <summary>A rough measurer for when no font is available: an average letter is 0.55 of the size.</summary>
public sealed class ApproxMeasurer : ITextMeasurer
{
    public double Width(string text, string fontPath, double sizePx) => text.EnumerateRunes().Count() * sizePx * 0.55;
}
