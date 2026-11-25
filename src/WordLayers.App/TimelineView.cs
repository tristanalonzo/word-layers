using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using WordLayers.Engine;

namespace WordLayers.App;

/// <summary>
/// The timeline: ruler, text tracks (top row = top layer, like CapCut), clips and playhead.
/// Everything is drawn in OnRender, and only what is on screen, so long projects stay fast.
/// </summary>
public sealed class TimelineView : FrameworkElement
{
    public const double Gut = 54, Row = 38, RulerH = 24, NewRowH = 18;

    readonly Session _s;
    public double Pps { get; private set; } = 220;     // pixels per second
    public double ScrollX { get; private set; }
    public double ScrollY { get; private set; }

    public event Action? ScrollChanged;
    /// <summary>Move these clips by a time offset and a number of tracks (positive = up).</summary>
    public event Action<List<string>, long, int>? MoveRequested;
    /// <summary>Trim one clip to a new start and length.</summary>
    public event Action<string, long, long>? TrimRequested;

    enum Mode { None, PendingClip, PendingEmpty, Move, TrimLeft, TrimRight, Marquee, Scrub }
    Mode _mode;
    Point _down;
    ClipView? _primary;
    string _edge = "";
    long _dt, _trimStart, _trimDur;
    int _dTrack;
    bool _toNew;
    Rect _marquee;
    string? _hover;

    static readonly Brush BgBrush = Frozen(Color.FromRgb(0x1C, 0x1C, 0x1F));
    static readonly Brush PanelBrush = Frozen(Color.FromRgb(0x20, 0x20, 0x23));
    static readonly Brush LineBrush = Frozen(Color.FromRgb(0x34, 0x34, 0x3A));
    static readonly Brush RowLine = Frozen(Color.FromRgb(0x26, 0x26, 0x2A));
    static readonly Brush DimBrush = Frozen(Color.FromRgb(0x8D, 0x8D, 0x96));
    static readonly Brush ClipBrush = Frozen(Color.FromRgb(0xA0, 0x4B, 0x3A));
    static readonly Brush ClipHiBrush = Frozen(Color.FromRgb(0xBB, 0x5A, 0x46));
    static readonly Brush LabelBg = Frozen(Color.FromArgb(0x29, 0xFF, 0xFF, 0xFF));
    static readonly Brush HotRow = Frozen(Color.FromArgb(0x18, 0x27, 0xC4, 0xD2));
    static readonly Brush HotNew = Frozen(Color.FromArgb(0x2E, 0x27, 0xC4, 0xD2));
    static readonly Brush AccentBrush = Frozen(Color.FromRgb(0x27, 0xC4, 0xD2));
    static readonly Brush MarqueeFill = Frozen(Color.FromArgb(0x1F, 0x27, 0xC4, 0xD2));
    static readonly Brush LockBrush = Frozen(Color.FromRgb(0xF0, 0xC6, 0x6B));
    static readonly Brush LockedText = Frozen(Color.FromRgb(0xD9, 0xC9, 0xC4));
    static readonly Brush TextBrush = Frozen(Color.FromRgb(0xE6, 0xE6, 0xE8));
    static readonly Pen SelPen = FrozenPen(Brushes.White, 1.5);
    static readonly Pen PlayPen = FrozenPen(Brushes.White, 1);
    static readonly Pen AccentPen = FrozenPen(AccentBrush, 1);
    static readonly Pen RowPen = FrozenPen(RowLine, 1);
    static readonly Pen LinePen = FrozenPen(LineBrush, 1);
    static readonly Pen TickPen = FrozenPen(Frozen(Color.FromRgb(0x4A, 0x4A, 0x52)), 1);
    static readonly Pen DashPen = MakeDash();
    static readonly Brush LockedBrush = MakeStripes();
    static readonly Typeface Ui = new("Segoe UI");
    static readonly Geometry LockIcon = (Geometry)Application.Current.FindResource("IcLock");
    static readonly Geometry TextIcon = (Geometry)Application.Current.FindResource("IcText");

    static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    static Pen FrozenPen(Brush b, double w) { var p = new Pen(b, w); p.Freeze(); return p; }
    static Pen MakeDash()
    {
        var p = new Pen(Frozen(Color.FromRgb(0x4A, 0x4A, 0x52)), 1) { DashStyle = new DashStyle([4, 3], 0) };
        p.Freeze();
        return p;
    }
    static Brush MakeStripes()
    {
        var g = new DrawingGroup();
        g.Children.Add(new GeometryDrawing(Frozen(Color.FromRgb(0x4A, 0x38, 0x33)), null, new RectangleGeometry(new Rect(0, 0, 14, 14))));
        g.Children.Add(new GeometryDrawing(Frozen(Color.FromRgb(0x5B, 0x46, 0x40)), null,
            Geometry.Parse("M0,0 L7,0 L0,7 Z M14,0 L14,7 L7,14 L0,14 Z")));
        var b = new DrawingBrush(g) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 14, 14), ViewportUnits = BrushMappingMode.Absolute };
        b.Freeze();
        return b;
    }

    public TimelineView(Session session)
    {
        _s = session;
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        _s.ViewChanged += () => { ClampScroll(); InvalidateVisual(); };
        _s.SelectionChanged += InvalidateVisual;
        _s.PlayheadChanged += InvalidateVisual;
        SizeChanged += (_, _) => { ClampScroll(); InvalidateVisual(); };
    }

    // ---------------------------------------------------------------- geometry

    double Dpi => VisualTreeHelper.GetDpi(this).PixelsPerDip;
    double X(long t) => Gut + t / 1e6 * Pps - ScrollX;
    double T(double x) => (x - Gut + ScrollX) / Pps * 1e6;
    int TrackCount => _s.View?.Tracks.Count ?? 0;
    double RowTop(int displayRow) => RulerH + NewRowH + displayRow * Row - ScrollY;
    int DisplayRow(int track) => TrackCount - 1 - track;

    public double ContentWidth => Gut + (_s.Duration + 2_000_000) / 1e6 * Pps + 300;
    public double ContentHeight => RulerH + NewRowH + TrackCount * Row + 30;
    public double MaxScrollX => Math.Max(0, ContentWidth - ActualWidth);
    public double MaxScrollY => Math.Max(0, ContentHeight - ActualHeight);

    public void SetScroll(double x, double y)
    {
        var nx = Math.Max(0, Math.Min(MaxScrollX, x));
        var ny = Math.Max(0, Math.Min(MaxScrollY, y));
        if (nx == ScrollX && ny == ScrollY) return;
        ScrollX = nx;
        ScrollY = ny;
        ScrollChanged?.Invoke();
        InvalidateVisual();
    }

    void ClampScroll() => SetScroll(ScrollX, ScrollY);

    public void Zoom(double factor, double? anchorX = null)
    {
        var ax = anchorX ?? Math.Max(Gut, (ActualWidth + Gut) / 2);
        var t = T(ax);
        Pps = Math.Max(10, Math.Min(4000, Pps * factor));
        ScrollX = Gut + t / 1e6 * Pps - ax;
        ClampScroll();
        ScrollChanged?.Invoke();
        InvalidateVisual();
    }

    public void Fit()
    {
        var seconds = Math.Max(1, _s.Duration / 1e6);
        Pps = Math.Max(20, Math.Min(2000, (Math.Max(200, ActualWidth) - Gut - 40) / seconds));
        ScrollX = 0;
        ClampScroll();
        ScrollChanged?.Invoke();
        InvalidateVisual();
    }

    /// <summary>Scroll so the playhead stays in view during playback.</summary>
    public void Follow()
    {
        var x = X(_s.Playhead);
        if (x > ActualWidth - 40 || x < Gut) SetScroll(ScrollX + x - Gut - 80, ScrollY);
    }

    static string GroupColorHex(string g)
    {
        var h = 0;
        foreach (var ch in g) h = (h * 31 + ch) % 360;
        return HslHex(h, 0.8, 0.62);
    }

    static string HslHex(double h, double s, double l)
    {
        var c = (1 - Math.Abs(2 * l - 1)) * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = l - c / 2;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0.0), < 120 => (x, c, 0.0), < 180 => (0.0, c, x),
            < 240 => (0.0, x, c), < 300 => (x, 0.0, c), _ => (c, 0.0, x),
        };
        return $"#{(int)((r + m) * 255):X2}{(int)((g + m) * 255):X2}{(int)((b + m) * 255):X2}";
    }

    readonly Dictionary<string, Brush> _groupBrushes = [];
    Brush GroupBrush(string g)
    {
        if (!_groupBrushes.TryGetValue(g, out var b))
        {
            b = (Brush)new BrushConverter().ConvertFromString(GroupColorHex(g))!;
            b.Freeze();
            _groupBrushes[g] = b;
        }
        return b;
    }

    FormattedText Label(string text, double size, Brush brush) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Ui, size, brush, Dpi);

    // ---------------------------------------------------------------- drawing

    bool Moving => _mode == Mode.Move;

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(BgBrush, null, new Rect(0, 0, w, h));
        var view = _s.View;
        if (view is null)
        {
            var hint = Label("Open a CapCut project to see its text clips here.", 13, DimBrush);
            dc.DrawText(hint, new Point(Math.Max(10, (w - hint.Width) / 2), Math.Max(10, (h - hint.Height) / 2)));
            return;
        }
        var n = view.Tracks.Count;
        double t0 = T(Gut), t1 = T(w);

        // rows
        var hotRow = Moving && !_toNew && _primary is not null ? DisplayRow(_s.TrackOf(_primary.Id) + _dTrack) : -1;
        for (var r = 0; r < n; r++)
        {
            var top = RowTop(r);
            if (top > h || top + Row < RulerH) continue;
            if (r == hotRow) dc.DrawRectangle(HotRow, null, new Rect(Gut, top, w, Row));
            dc.DrawLine(RowPen, new Point(Gut, top + Row - 0.5), new Point(w, top + Row - 0.5));
        }

        // "+ new track" row, shown while dragging
        var newTop = RulerH - ScrollY;
        if (Moving && newTop + NewRowH > RulerH)
        {
            if (_toNew) dc.DrawRectangle(HotNew, null, new Rect(Gut, newTop, w, NewRowH));
            dc.DrawLine(DashPen, new Point(Gut, newTop + NewRowH - 0.5), new Point(w, newTop + NewRowH - 0.5));
            dc.DrawText(Label("+ new track", 10.5, _toNew ? TextBrush : DimBrush), new Point(Gut + 8, newTop + 2));
        }

        // clips that are not being dragged
        dc.PushClip(new RectangleGeometry(new Rect(Gut, RulerH, Math.Max(0, w - Gut), Math.Max(0, h - RulerH))));
        var moving = Moving ? _s.Selection : null;
        for (var t = 0; t < n; t++)
        {
            var top = RowTop(DisplayRow(t));
            if (top > h || top + Row < RulerH) continue;
            foreach (var c in view.Tracks[t].Clips)
            {
                if (c.End < t0 || c.Start > t1) continue;
                if (moving is not null && moving.Contains(c.Id)) continue;
                var start = c.Start;
                var dur = c.Dur;
                if (_mode is Mode.TrimLeft or Mode.TrimRight && _primary?.Id == c.Id) { start = _trimStart; dur = _trimDur; }
                DrawClip(dc, c, start, dur, top);
            }
        }
        // dragged clips at their new place
        if (moving is not null)
        {
            foreach (var id in moving)
            {
                if (_s.Clip(id) is not { } c) continue;
                if (c.Locked) continue;  // locked clips stay in place
                var track = _s.TrackOf(id) + (_toNew ? TrackCount - _s.TrackOf(_primary!.Id) : _dTrack);
                var top = track >= n ? RulerH - ScrollY : RowTop(DisplayRow(track));
                DrawClip(dc, c, c.Start + _dt, c.Dur, top, ghost: true);
            }
        }
        dc.Pop();

        // marquee
        if (_mode == Mode.Marquee) dc.DrawRectangle(MarqueeFill, AccentPen, _marquee);

        // track headers
        dc.DrawRectangle(PanelBrush, null, new Rect(0, RulerH, Gut, Math.Max(0, h - RulerH)));
        dc.DrawLine(LinePen, new Point(Gut - 0.5, RulerH), new Point(Gut - 0.5, h));
        dc.PushClip(new RectangleGeometry(new Rect(0, RulerH, Gut, Math.Max(0, h - RulerH))));
        for (var r = 0; r < n; r++)
        {
            var top = RowTop(r);
            if (top > h || top + Row < RulerH) continue;
            dc.PushTransform(new TranslateTransform(Gut / 2 - 7, top + Row / 2 - 7));
            dc.PushTransform(new ScaleTransform(14 / 24.0, 14 / 24.0));
            dc.DrawGeometry(DimBrush, null, TextIcon);
            dc.Pop();
            dc.Pop();
            dc.DrawLine(RowPen, new Point(0, top + Row - 0.5), new Point(Gut, top + Row - 0.5));
        }
        dc.Pop();

        DrawRuler(dc, w);

        // playhead
        var px = X(_s.Playhead);
        if (px >= Gut - 1 && px <= w)
        {
            dc.DrawLine(PlayPen, new Point(Math.Round(px) + 0.5, 0), new Point(Math.Round(px) + 0.5, h));
            var tri = new StreamGeometry();
            using (var g = tri.Open())
            {
                g.BeginFigure(new Point(px - 6, 0), true, true);
                g.LineTo(new Point(px + 6, 0), false, false);
                g.LineTo(new Point(px, 9), false, false);
            }
            dc.DrawGeometry(Brushes.White, null, tri);
        }
    }

    void DrawRuler(DrawingContext dc, double w)
    {
        dc.DrawRectangle(PanelBrush, null, new Rect(0, 0, w, RulerH));
        dc.DrawLine(LinePen, new Point(0, RulerH - 0.5), new Point(w, RulerH - 0.5));
        double[] steps = [1 / 30.0, 1 / 15.0, 0.1, 0.2, 0.5, 1, 2, 5, 10, 30, 60, 120, 300, 600];
        var step = steps.FirstOrDefault(s => s * Pps >= 70, 1200);
        var first = Math.Floor(T(Gut) / 1e6 / step) * step;
        dc.PushClip(new RectangleGeometry(new Rect(Gut, 0, Math.Max(0, w - Gut), RulerH)));
        for (var s = Math.Max(0, first); ; s += step)
        {
            var x = X((long)(s * 1e6));
            if (x > w) break;
            dc.DrawLine(TickPen, new Point(Math.Round(x) + 0.5, 6), new Point(Math.Round(x) + 0.5, RulerH));
            var label = step >= 1 ? $"{(int)(s / 60)}:{(int)Math.Round(s % 60):00}" : $"{s:0.00}s";
            dc.DrawText(Label(label, 10, DimBrush), new Point(x + 4, 4));
            for (var k = 1; k < 5; k++)  // minor ticks
            {
                var mx = X((long)((s + step * k / 5) * 1e6));
                dc.DrawLine(TickPen, new Point(Math.Round(mx) + 0.5, RulerH - 5), new Point(Math.Round(mx) + 0.5, RulerH));
            }
        }
        dc.Pop();
        dc.DrawRectangle(PanelBrush, null, new Rect(0, 0, Gut, RulerH));
        dc.DrawLine(LinePen, new Point(Gut - 0.5, 0), new Point(Gut - 0.5, RulerH));
    }

    void DrawClip(DrawingContext dc, ClipView c, long start, long dur, double rowTop, bool ghost = false)
    {
        var x = X(start);
        var width = Math.Max(4, dur / 1e6 * Pps - 1);
        var rect = new Rect(x, rowTop + 4, width, Row - 9);
        var selected = _s.Selection.Contains(c.Id);
        var fill = c.Locked ? LockedBrush : (_hover == c.Id || ghost ? ClipHiBrush : ClipBrush);
        var dim = ghost || c.Hidden;
        if (dim) dc.PushOpacity(c.Hidden ? 0.4 : 0.85);
        dc.DrawRoundedRectangle(fill, selected ? SelPen : null, rect, 5, 5);
        dc.PushClip(new RectangleGeometry(rect, 5, 5));
        if (c.Group is not null) dc.DrawRectangle(GroupBrush(c.Group), null, new Rect(rect.X, rect.Y, 3, rect.Height));
        if (width > 18)
        {
            var label = Label(c.Text.Replace('\n', ' '), 12, c.Locked ? LockedText : TextBrush);
            label.MaxTextWidth = Math.Max(1, width - 22 - (c.Locked ? 16 : 0));
            label.MaxLineCount = 1;
            label.Trimming = TextTrimming.CharacterEllipsis;
            var pill = new Rect(rect.X + 7, rect.Y + (rect.Height - 18) / 2, Math.Min(label.WidthIncludingTrailingWhitespace + 10, width - 12), 18);
            dc.DrawRoundedRectangle(c.Locked ? Frozen(Color.FromArgb(0x59, 0, 0, 0)) : LabelBg, null, pill, 3, 3);
            dc.DrawText(label, new Point(pill.X + 5, pill.Y + (18 - label.Height) / 2));
        }
        if (c.Locked && width > 24)
        {
            dc.PushTransform(new TranslateTransform(rect.Right - 18, rect.Y + rect.Height / 2 - 6.5));
            dc.PushTransform(new ScaleTransform(13 / 24.0, 13 / 24.0));
            dc.DrawGeometry(LockBrush, null, LockIcon);
            dc.Pop();
            dc.Pop();
        }
        dc.Pop();
        if (dim) dc.Pop();
    }

    // ---------------------------------------------------------------- hit testing

    (ClipView Clip, string Edge)? HitClip(Point p)
    {
        var view = _s.View;
        if (view is null || p.X < Gut || p.Y < RulerH + NewRowH - ScrollY) return null;
        var row = (int)Math.Floor((p.Y - RulerH - NewRowH + ScrollY) / Row);
        var track = TrackCount - 1 - row;
        if (track < 0 || track >= TrackCount) return null;
        var top = RowTop(row);
        if (p.Y < top + 4 || p.Y > top + Row - 5) return null;
        foreach (var c in view.Tracks[track].Clips)
        {
            double x0 = X(c.Start), x1 = x0 + Math.Max(4, c.Dur / 1e6 * Pps - 1);
            if (p.X < x0 || p.X > x1) continue;
            var edge = x1 - x0 > 16 ? (p.X - x0 < 7 ? "l" : x1 - p.X < 7 ? "r" : "") : "";
            return (c, edge);
        }
        return null;
    }

    long Snap(double t, HashSet<string> ignore)
    {
        var best = _s.SnapFrame(t);
        var limit = 8 / Pps * 1e6;
        void Try(long s)
        {
            if (Math.Abs(s - t) < limit) { limit = Math.Abs(s - t); best = s; }
        }
        Try(0);
        Try(_s.Playhead);
        foreach (var c in _s.View!.AllClips)
        {
            if (ignore.Contains(c.Id)) continue;
            Try(c.Start);
            Try(c.End);
        }
        return best;
    }

    // ---------------------------------------------------------------- mouse

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (_s.View is null) return;
        var p = e.GetPosition(this);
        _down = p;
        CaptureMouse();
        if (p.Y < RulerH && p.X >= Gut)
        {
            _mode = Mode.Scrub;
            _s.SetPlayhead(_s.SnapFrame(T(p.X)));
            return;
        }
        var hit = HitClip(p);
        var mods = Keyboard.Modifiers;
        if (hit is { } h)
        {
            if ((mods & (ModifierKeys.Control | ModifierKeys.Shift)) != 0)
            {
                _s.Toggle(h.Clip.Id);
                _mode = Mode.None;
                return;
            }
            if (!_s.Selection.Contains(h.Clip.Id)) _s.Select([h.Clip.Id]);
            _primary = h.Clip;
            _edge = h.Edge;
            _mode = Mode.PendingClip;
        }
        else _mode = p.X >= Gut ? Mode.PendingEmpty : Mode.None;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_mode == Mode.None)
        {
            var hit = HitClip(p);
            var id = hit?.Clip.Id;
            Cursor = hit is { Edge: "l" or "r" } ? Cursors.SizeWE : hit is not null ? Cursors.Hand : p.Y < RulerH ? Cursors.IBeam : null;
            if (id != _hover) { _hover = id; InvalidateVisual(); }
            return;
        }
        if (_mode == Mode.Scrub)
        {
            _s.SetPlayhead(_s.SnapFrame(T(p.X)));
            return;
        }
        if (_mode is Mode.PendingClip or Mode.PendingEmpty)
        {
            if ((p - _down).Length < 4) return;
            if (_mode == Mode.PendingClip && _primary?.Locked == true) return;
            _mode = _mode == Mode.PendingEmpty ? Mode.Marquee : _edge switch { "l" => Mode.TrimLeft, "r" => Mode.TrimRight, _ => Mode.Move };
        }
        var c = _primary;
        var dt = (p.X - _down.X) / Pps * 1e6;
        switch (_mode)
        {
            case Mode.Move when c is not null:
            {
                var moving = _s.Selection.Where(id => _s.Clip(id)?.Locked != true).ToHashSet();
                var start = Snap(c.Start + dt, moving);
                var end = Snap(c.Start + dt + c.Dur, moving);   // let the right edge snap too
                if (Math.Abs(end - (c.Start + dt + c.Dur)) < Math.Abs(start - (c.Start + dt))) start = end - c.Dur;
                var earliest = moving.Select(id => _s.Clip(id)?.Start ?? 0).DefaultIfEmpty(0).Min();
                _dt = Math.Max(-earliest, start - c.Start);
                var myTrack = _s.TrackOf(c.Id);
                _toNew = p.Y < RulerH + NewRowH - ScrollY;
                if (_toNew) _dTrack = TrackCount - myTrack;
                else
                {
                    var row = (int)Math.Floor((p.Y - RulerH - NewRowH + ScrollY) / Row);
                    var target = Math.Max(0, Math.Min(TrackCount - 1, TrackCount - 1 - row));
                    var lowest = moving.Select(_s.TrackOf).DefaultIfEmpty(0).Min();
                    _dTrack = Math.Max(-lowest, target - myTrack);
                }
                break;
            }
            case Mode.TrimLeft when c is not null:
                _trimStart = Math.Max(0, Math.Min(c.End - (long)_s.Frame, Snap(c.Start + dt, [c.Id])));
                _trimDur = c.End - _trimStart;
                break;
            case Mode.TrimRight when c is not null:
                _trimStart = c.Start;
                _trimDur = Math.Max((long)_s.Frame, Snap(c.End + dt, [c.Id]) - c.Start);
                break;
            case Mode.Marquee:
                _marquee = new Rect(_down, p);
                break;
        }
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        var mode = _mode;
        _mode = Mode.None;
        ReleaseMouseCapture();
        switch (mode)
        {
            case Mode.PendingClip when _primary is not null:
                _s.Select([_primary.Id]);
                break;
            case Mode.PendingEmpty:
                _s.ClearSelection();
                _s.SetPlayhead(_s.SnapFrame(T(p.X)));
                break;
            case Mode.Move when _dt != 0 || _dTrack != 0:
                MoveRequested?.Invoke(_s.SelectedInOrder, _dt, _dTrack);
                break;
            case Mode.TrimLeft or Mode.TrimRight when _primary is not null:
                if (_trimStart != _primary.Start || _trimDur != _primary.Dur) TrimRequested?.Invoke(_primary.Id, _trimStart, _trimDur);
                break;
            case Mode.Marquee:
                var add = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
                var picked = add ? new HashSet<string>(_s.Selection) : [];
                for (var t = 0; t < TrackCount; t++)
                {
                    var top = RowTop(DisplayRow(t)) + 4;
                    foreach (var c in _s.View!.Tracks[t].Clips)
                    {
                        var r = new Rect(X(c.Start), top, Math.Max(4, c.Dur / 1e6 * Pps - 1), Row - 9);
                        if (r.IntersectsWith(_marquee)) picked.Add(c.Id);
                    }
                }
                _s.Select(picked);
                break;
        }
        _dt = 0;
        _dTrack = 0;
        _toNew = false;
        _primary = null;
        InvalidateVisual();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (_mode is Mode.Move or Mode.TrimLeft or Mode.TrimRight or Mode.Marquee) CancelDrag();
    }

    public void CancelDrag()
    {
        _mode = Mode.None;
        _dt = 0;
        _dTrack = 0;
        _toNew = false;
        _primary = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        InvalidateVisual();
    }

    public bool Dragging => _mode is Mode.Move or Mode.TrimLeft or Mode.TrimRight or Mode.Marquee;

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (_hover is null) return;
        _hover = null;
        InvalidateVisual();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        if ((mods & ModifierKeys.Control) != 0) Zoom(e.Delta > 0 ? 1.2 : 1 / 1.2, e.GetPosition(this).X);
        else if ((mods & ModifierKeys.Shift) != 0 || MaxScrollY == 0) SetScroll(ScrollX - e.Delta, ScrollY);
        else SetScroll(ScrollX, ScrollY - e.Delta / 2.0);
        e.Handled = true;
    }
}
