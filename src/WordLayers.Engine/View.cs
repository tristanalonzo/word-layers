using System.Text.Json.Nodes;

namespace WordLayers.Engine;

// What the window shows. Built by Editor.View() after every edit.

public sealed record StrokeView(bool On, string Color, double Width);
public sealed record ShadowView(bool On, string Color, double Alpha, double Blur, double Distance, double Angle);
public sealed record BackgroundView(bool On, string Color, double Alpha, double Radius);
public sealed record CurveView(bool On, double Angle);
public sealed record GlowView(bool On, string Color, double Strength, double Range, string Name);

public sealed record StyleView(
    string Font, double Size, string Color,
    StrokeView Stroke, ShadowView Shadow, BackgroundView Background, CurveView Curve, GlowView Glow,
    IReadOnlyList<string> Extra);

public sealed record ClipView(
    string Id, long Start, long Dur, string Text, double X, double Y, double Scale, double Rot,
    bool Locked, string? Group, StyleView Style, bool Hidden = false)
{
    public long End => Start + Dur;
}

public sealed record TrackView(string? Id, IReadOnlyList<ClipView> Clips);

public sealed record ProjectView(
    string Project, string Path, IReadOnlyList<string> Docs, int Doc,
    int CanvasW, int CanvasH, double Fps, long Duration,
    IReadOnlyList<TrackView> Tracks, Settings Settings, bool Dirty,
    bool CanUndo, bool CanRedo, bool HasClipboard, bool GlowReady)
{
    public IEnumerable<ClipView> AllClips => Tracks.SelectMany(t => t.Clips);

    /// <summary>The same shape as the Python version's view, for tests and debugging.</summary>
    public JsonObject ToJson()
    {
        static JsonObject Style(StyleView s) => new()
        {
            ["font"] = s.Font, ["size"] = s.Size, ["color"] = s.Color,
            ["stroke"] = new JsonObject { ["on"] = s.Stroke.On, ["color"] = s.Stroke.Color, ["width"] = s.Stroke.Width },
            ["shadow"] = new JsonObject
            {
                ["on"] = s.Shadow.On, ["color"] = s.Shadow.Color, ["alpha"] = s.Shadow.Alpha, ["blur"] = s.Shadow.Blur,
                ["distance"] = s.Shadow.Distance, ["angle"] = s.Shadow.Angle,
            },
            ["background"] = new JsonObject
            {
                ["on"] = s.Background.On, ["color"] = s.Background.Color, ["alpha"] = s.Background.Alpha,
                ["radius"] = s.Background.Radius,
            },
            ["curve"] = new JsonObject { ["on"] = s.Curve.On, ["angle"] = s.Curve.Angle },
            ["glow"] = new JsonObject
            {
                ["on"] = s.Glow.On, ["color"] = s.Glow.Color, ["strength"] = s.Glow.Strength, ["range"] = s.Glow.Range,
                ["name"] = s.Glow.Name,
            },
            ["extra"] = new JsonArray(s.Extra.Select(e => (JsonNode)e).ToArray()),
        };
        return new JsonObject
        {
            ["project"] = Project, ["path"] = Path,
            ["docs"] = new JsonArray(Docs.Select(d => (JsonNode)d).ToArray()), ["doc"] = Doc,
            ["canvas"] = new JsonObject { ["w"] = CanvasW, ["h"] = CanvasH },
            ["fps"] = Fps, ["duration"] = Duration,
            ["tracks"] = new JsonArray(Tracks.Select(t => (JsonNode)new JsonObject
            {
                ["id"] = t.Id,
                ["clips"] = new JsonArray(t.Clips.Select(c => (JsonNode)new JsonObject
                {
                    ["id"] = c.Id, ["start"] = c.Start, ["dur"] = c.Dur, ["text"] = c.Text, ["x"] = c.X, ["y"] = c.Y,
                    ["scale"] = c.Scale, ["rot"] = c.Rot, ["locked"] = c.Locked, ["group"] = c.Group,
                    ["style"] = Style(c.Style),
                }).ToArray()),
            }).ToArray()),
            ["settings"] = Settings.ToJson(), ["dirty"] = Dirty,
            ["can_undo"] = CanUndo, ["can_redo"] = CanRedo, ["has_clipboard"] = HasClipboard, ["glow_ready"] = GlowReady,
        };
    }
}

public sealed record SplitResult(int Count, IReadOnlyList<string> Ids);
public sealed record LockResult(bool Locked, int Count);
public sealed record VisibleResult(bool Visible, int Count);
public sealed record SaveResult(string Backup, int Files);
