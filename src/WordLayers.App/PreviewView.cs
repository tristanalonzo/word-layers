using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using WordLayers.Engine;

namespace WordLayers.App;

/// <summary>
/// Text preview of the frame at the playhead. Sizes and effects are approximate; there is
/// no video frame, curve or animation. Dragging text moves the selected clips on screen.
/// </summary>
public sealed class PreviewView : FrameworkElement
{
    readonly Session _s;
    readonly FontCatalog _fonts;
    readonly VisualCollection _layers;
    readonly List<(string Id, Rect Box)> _hits = [];
    Rect _canvas;
    Point _down;
    bool _dragging;
    Vector _offset;   // live drag offset in transform units

    /// <summary>Move these clips on screen by (dx, dy) transform units.</summary>
    public event Action<List<string>, double, double>? NudgeRequested;

    static readonly Brush StageBrush = Frozen(Color.FromRgb(0x11, 0x11, 0x13));
    static readonly Brush DimBrush = Frozen(Color.FromRgb(0x8D, 0x8D, 0x96));
    static readonly Pen FramePen = FrozenPen(Frozen(Color.FromRgb(0x34, 0x34, 0x3A)), 1);
    static readonly Pen CrossPen = FrozenPen(Frozen(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF)), 1);
    static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    static Pen FrozenPen(Brush b, double w) { var p = new Pen(b, w); p.Freeze(); return p; }

    public PreviewView(Session session, FontCatalog fonts)
    {
        _s = session;
        _fonts = fonts;
        _layers = new VisualCollection(this);
        ClipToBounds = true;
        Focusable = true;
        FocusVisualStyle = null;
        _s.ViewChanged += Redraw;
        _s.SelectionChanged += Redraw;
        _s.PlayheadChanged += Redraw;
        SizeChanged += (_, _) => Redraw();
    }

    protected override int VisualChildrenCount => _layers.Count;
    protected override Visual GetVisualChild(int index) => _layers[index];

    double Dpi => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    static Color ParseColor(string hex, double alpha = 1)
    {
        try
        {
            var c = (Color)ColorConverter.ConvertFromString(hex);
            c.A = (byte)Math.Round(Math.Max(0, Math.Min(1, alpha)) * 255);
            return c;
        }
        catch (FormatException) { return Colors.White; }
    }

    static Brush Solid(string hex, double alpha = 1)
    {
        var b = new SolidColorBrush(ParseColor(hex, alpha));
        b.Freeze();
        return b;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(StageBrush, null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (_canvas.Width <= 0) return;
        dc.DrawRectangle(Brushes.Black, FramePen, _canvas);
        dc.DrawLine(CrossPen, new Point(_canvas.X + _canvas.Width / 2, _canvas.Y), new Point(_canvas.X + _canvas.Width / 2, _canvas.Bottom));
        dc.DrawLine(CrossPen, new Point(_canvas.X, _canvas.Y + _canvas.Height / 2), new Point(_canvas.Right, _canvas.Y + _canvas.Height / 2));
        var note = new FormattedText("Text preview only. Sizes and effects are approximate.", CultureInfo.CurrentUICulture,
                                     FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, DimBrush, Dpi);
        dc.DrawText(note, new Point(12, ActualHeight - note.Height - 6));
    }

    /// <summary>Rebuild the drawing for the current playhead, selection and drag.</summary>
    public void Redraw()
    {
        _layers.Clear();
        _hits.Clear();
        var view = _s.View;
        double cw = view?.CanvasW ?? 1920, ch = view?.CanvasH ?? 1080;
        double availW = ActualWidth - 28, availH = ActualHeight - 40;
        var k = Math.Max(0.01, Math.Min(availW / cw, availH / ch));
        double W = Math.Max(50, Math.Floor(cw * k)), H = Math.Max(50, Math.Floor(ch * k));
        _canvas = new Rect(Math.Round((ActualWidth - W) / 2), Math.Round((ActualHeight - 12 - H) / 2), W, H);
        InvalidateVisual();
        if (view is null) return;

        var clip = new RectangleGeometry(_canvas);
        clip.Freeze();
        foreach (var t in view.Tracks)
        {
            foreach (var c in t.Clips)
            {
                if (c.Hidden || !(c.Start <= _s.Playhead && _s.Playhead < c.End)) continue;
                DrawClip(c, view, k, clip);
            }
        }
    }

    void DrawClip(ClipView c, ProjectView view, double k, Geometry clip)
    {
        var st = c.Style;
        var selected = _s.Selection.Contains(c.Id);
        var px = st.Size * view.Settings.PreviewScale * Math.Min(view.CanvasW, view.CanvasH) / 1080 * c.Scale * k;
        if (px <= 0.5) return;
        var off = selected && _dragging && !c.Locked ? _offset : new Vector();
        var cx = _canvas.X + _canvas.Width / 2 + (c.X + off.X) * _canvas.Width / 2;
        var cy = _canvas.Y + _canvas.Height / 2 - (c.Y + off.Y) * _canvas.Height / 2;

        var ft = new FormattedText(c.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                                   _fonts.TypefaceFor(st.Font), px, Brushes.White, Dpi);
        var width = ft.WidthIncludingTrailingWhitespace;
        ft.MaxTextWidth = Math.Max(1, width + 1);
        ft.TextAlignment = TextAlignment.Center;
        var height = ft.Height;
        var origin = new Point(cx - (width + 1) / 2, cy - height / 2);
        var geo = ft.BuildGeometry(origin);
        geo.Freeze();
        var rotate = new RotateTransform(-c.Rot, cx, cy);
        rotate.Freeze();

        DrawingVisual Layer(Effect? effect = null)
        {
            var v = new DrawingVisual { Effect = effect, Clip = clip };
            _layers.Add(v);
            return v;
        }

        if (st.Glow.On)
        {
            var radius = (0.1 + st.Glow.Range / 100 * 1.5) * px;
            using var dc = Layer(new BlurEffect { Radius = Math.Min(200, radius), RenderingBias = RenderingBias.Performance }).RenderOpen();
            dc.PushTransform(rotate);
            var brush = Solid(st.Glow.Color, Math.Min(1, 0.3 + st.Glow.Strength / 100));
            dc.DrawGeometry(brush, null, geo);
            dc.DrawGeometry(brush, null, geo);
            dc.Pop();
        }
        Pen? stroke = null;
        if (st.Stroke.On && st.Stroke.Width > 0)
        {
            stroke = new Pen(Solid(st.Stroke.Color), st.Stroke.Width / 100 * 0.2 * px * 2) { LineJoin = PenLineJoin.Round };
            stroke.Freeze();
        }
        if (st.Shadow.On)
        {
            var a = st.Shadow.Angle * Math.PI / 180;
            var d = st.Shadow.Distance / 100 * px * 2;
            var blur = st.Shadow.Blur / 100 * px * 0.5;
            using var dc = Layer(blur > 0.5 ? new BlurEffect { Radius = Math.Min(200, blur), RenderingBias = RenderingBias.Performance } : null).RenderOpen();
            dc.PushTransform(rotate);
            dc.PushTransform(new TranslateTransform(Math.Cos(a) * d, -Math.Sin(a) * d));
            var brush = Solid(st.Shadow.Color, st.Shadow.Alpha / 100);
            var pen = stroke is null ? null : new Pen(brush, stroke.Thickness) { LineJoin = PenLineJoin.Round };
            dc.DrawGeometry(brush, pen, geo);
            dc.Pop();
            dc.Pop();
        }
        using (var dc = Layer().RenderOpen())
        {
            dc.PushTransform(rotate);
            if (st.Background.On)
            {
                double pw = width + px * 0.5, ph = height + px * 0.25;
                var r = st.Background.Radius / 100 * ph / 2;
                dc.DrawRoundedRectangle(Solid(st.Background.Color, st.Background.Alpha / 100), null,
                                        new Rect(cx - pw / 2, cy - ph / 2, pw, ph), r, r);
            }
            if (stroke is not null) dc.DrawGeometry(null, stroke, geo);
            dc.DrawGeometry(Solid(st.Color), null, geo);
            double bw = width + px * 0.4, bh = height + px * 0.1;
            var box = new Rect(cx - bw / 2, cy - bh / 2, bw, bh);
            if (selected)
            {
                var pen = new Pen(Solid(c.Locked ? "#F0C66B" : "#27C4D2"), 1.5) { DashStyle = new DashStyle([3, 2.5], 0) };
                dc.DrawRectangle(null, pen, box);
            }
            dc.Pop();
            _hits.Add((c.Id, box));
        }
    }

    // ---------------------------------------------------------------- mouse

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (_s.View is null) return;
        var p = e.GetPosition(this);
        var hit = Enumerable.Reverse(_hits).FirstOrDefault(h => h.Box.Contains(p));
        if (hit.Id is null)
        {
            _s.ClearSelection();
            return;
        }
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0)
        {
            _s.Toggle(hit.Id);
            return;
        }
        if (!_s.Selection.Contains(hit.Id)) _s.Select([hit.Id]);
        var clip = _s.Clip(hit.Id);
        if (clip is not null && !clip.Locked)
        {
            _down = p;
            _dragging = true;
            _offset = new Vector();
            CaptureMouse();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (!_dragging)
        {
            Cursor = _hits.Any(h => h.Box.Contains(p)) ? Cursors.SizeAll : null;
            return;
        }
        var d = p - _down;
        _offset = new Vector(d.X / (_canvas.Width / 2), -d.Y / (_canvas.Height / 2));
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            if (Math.Abs(d.X) > Math.Abs(d.Y)) _offset.Y = 0;
            else _offset.X = 0;
        }
        Redraw();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        ReleaseMouseCapture();
        var o = _offset;
        _offset = new Vector();
        if (Math.Abs(o.X) > 1e-4 || Math.Abs(o.Y) > 1e-4) NudgeRequested?.Invoke(_s.SelectedInOrder, o.X, o.Y);
        else Redraw();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        _offset = new Vector();
        Redraw();
    }
}
