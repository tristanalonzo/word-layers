using WordLayers.Engine;

namespace WordLayers.App;

/// <summary>
/// What the window is showing: the latest view from the engine, the selection and the
/// playhead. The timeline, preview and side panel all read from here.
/// </summary>
public sealed class Session
{
    public ProjectView? View { get; private set; }
    public HashSet<string> Selection { get; private set; } = [];
    public long Playhead { get; private set; }

    Dictionary<string, (ClipView Clip, int Track)> _clips = [];

    public event Action? ViewChanged;
    public event Action? SelectionChanged;
    public event Action? PlayheadChanged;

    public double Frame => 1_000_000 / (View?.Fps is > 0 ? View.Fps : 30);
    public long Duration => View?.Duration ?? 0;

    public ClipView? Clip(string id) => _clips.TryGetValue(id, out var c) ? c.Clip : null;

    /// <summary>Index of a clip's track among the text tracks (0 = bottom).</summary>
    public int TrackOf(string id) => _clips.TryGetValue(id, out var c) ? c.Track : -1;

    /// <summary>Selected ids, or null (meaning every clip) when nothing is selected.</summary>
    public List<string>? IdsOrAll => Selection.Count > 0 ? [.. Selection] : null;

    public List<string> SelectedInOrder =>
        View?.AllClips.Where(c => Selection.Contains(c.Id)).Select(c => c.Id).ToList() ?? [];

    public long SnapFrame(double t) => (long)Math.Round(Math.Round(t / Frame) * Frame);

    public void SetView(ProjectView? view, bool fresh = false)
    {
        View = view;
        _clips = [];
        if (view is not null)
            for (var t = 0; t < view.Tracks.Count; t++)
                foreach (var c in view.Tracks[t].Clips)
                    _clips[c.Id] = (c, t);
        var before = Selection.Count;
        if (fresh) Selection.Clear();
        else Selection.IntersectWith(_clips.Keys);
        if (fresh) Playhead = 0;
        Playhead = Math.Min(Playhead, Duration);
        ViewChanged?.Invoke();
        if (fresh || before != Selection.Count) SelectionChanged?.Invoke();
    }

    public void Select(IEnumerable<string> ids)
    {
        Selection = [.. ids.Where(_clips.ContainsKey)];
        SelectionChanged?.Invoke();
    }

    public void Toggle(string id)
    {
        if (!Selection.Remove(id)) Selection.Add(id);
        SelectionChanged?.Invoke();
    }

    public void ClearSelection()
    {
        if (Selection.Count == 0) return;
        Selection.Clear();
        SelectionChanged?.Invoke();
    }

    public void SetPlayhead(double t)
    {
        var p = (long)Math.Max(0, Math.Min(Duration, t));
        if (p == Playhead) return;
        Playhead = p;
        PlayheadChanged?.Invoke();
    }
}
