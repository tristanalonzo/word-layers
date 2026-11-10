using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace WordLayers.App;

/// <summary>A colour swatch that opens a small picker: saturation/brightness square, hue strip, hex box, presets.</summary>
public sealed class ColorButton : Button
{
    static readonly string[] Presets =
        ["#FFFFFF", "#000000", "#FFE600", "#FF3B30", "#FF8A00", "#34C759", "#27C4D2", "#2F7BFF", "#AF52DE", "#FF2D92"];

    readonly Border _swatch;
    readonly Popup _popup;
    readonly Border _square;
    readonly Ellipse _svMarker;
    readonly Border _hueMarker;
    readonly TextBox _hex;
    double _h, _sv_s = 1, _sv_v = 1;
    bool _updating;

    public string Hex { get; private set; } = "#FFFFFF";

    /// <summary>Raised while the user picks (a drag raises it many times).</summary>
    public event Action<string>? ColorPicked;

    public ColorButton()
    {
        // implicit styles only match the exact type, so take the app's Button style explicitly
        SetResourceReference(StyleProperty, typeof(Button));
        Padding = new Thickness(3);
        Width = 40;
        Height = 28;
        _swatch = new Border
        {
            Width = 30, Height = 18, CornerRadius = new CornerRadius(3), Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
        };
        Content = _swatch;
        ToolTip = "Pick a color";

        _square = new Border { Width = 200, Height = 150, CornerRadius = new CornerRadius(4), Cursor = Cursors.Cross };
        var white = new Border
        {
            CornerRadius = new CornerRadius(4),
            Background = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0),
        };
        var black = new Border
        {
            CornerRadius = new CornerRadius(4),
            Background = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90),
        };
        _svMarker = new Ellipse { Width = 12, Height = 12, Stroke = Brushes.White, StrokeThickness = 2, IsHitTestVisible = false };
        var svCanvas = new Canvas { IsHitTestVisible = false };
        svCanvas.Children.Add(_svMarker);
        _square.Child = new Grid { Children = { white, black, svCanvas } };
        _square.MouseLeftButtonDown += (_, e) => { _square.CaptureMouse(); PickSv(e.GetPosition(_square)); };
        _square.MouseMove += (_, e) => { if (_square.IsMouseCaptured) PickSv(e.GetPosition(_square)); };
        _square.MouseLeftButtonUp += (_, _) => _square.ReleaseMouseCapture();

        var hueStops = new GradientStopCollection();
        for (var i = 0; i <= 6; i++) hueStops.Add(new GradientStop(FromHsv(i * 60 % 360, 1, 1), i / 6.0));
        var hue = new Border
        {
            Width = 200, Height = 14, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 10, 0, 0),
            Background = new LinearGradientBrush(hueStops, 0), Cursor = Cursors.Hand,
        };
        _hueMarker = new Border
        {
            Width = 8, Height = 18, CornerRadius = new CornerRadius(3), BorderBrush = Brushes.White,
            BorderThickness = new Thickness(2), Margin = new Thickness(0, -2, 0, 0), IsHitTestVisible = false,
        };
        var hueCanvas = new Canvas { IsHitTestVisible = false };
        hueCanvas.Children.Add(_hueMarker);
        hue.Child = hueCanvas;
        hue.MouseLeftButtonDown += (_, e) => { hue.CaptureMouse(); PickHue(e.GetPosition(hue).X, hue.Width); };
        hue.MouseMove += (_, e) => { if (hue.IsMouseCaptured) PickHue(e.GetPosition(hue).X, hue.Width); };
        hue.MouseLeftButtonUp += (_, _) => hue.ReleaseMouseCapture();

        _hex = new TextBox { Width = 90, Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        _hex.KeyDown += (_, e) => { if (e.Key == Key.Enter) CommitHex(); };
        _hex.LostKeyboardFocus += (_, _) => CommitHex();

        var presets = new WrapPanel { Margin = new Thickness(0, 10, 0, 0), Width = 200 };
        foreach (var p in Presets)
        {
            var b = new Border
            {
                Width = 16, Height = 16, Margin = new Thickness(0, 0, 4, 4), CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(p)),
                BorderBrush = (Brush)FindResource("LineHi"), BorderThickness = new Thickness(1), Cursor = Cursors.Hand,
                ToolTip = p,
            };
            b.MouseLeftButtonDown += (_, _) => Pick(p);
            presets.Children.Add(b);
        }

        _popup = new Popup
        {
            PlacementTarget = this, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true,
            Child = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x23, 0x23, 0x27)), BorderBrush = (Brush)FindResource("LineHi"),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12),
                Margin = new Thickness(0, 4, 0, 0),
                Child = new StackPanel { Children = { _square, hue, presets, _hex } },
            },
        };
        Click += (_, _) => { SyncPicker(); _popup.IsOpen = true; };
    }

    /// <summary>Show a colour without raising ColorPicked.</summary>
    public void SetHex(string hex)
    {
        Hex = Normal(hex);
        _swatch.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(Hex));
        if (!_popup.IsOpen) SyncPicker();
    }

    static string Normal(string hex)
    {
        try
        {
            var c = (Color)ColorConverter.ConvertFromString(hex.StartsWith('#') ? hex : "#" + hex);
            return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        }
        catch (FormatException) { return "#FFFFFF"; }
    }

    void Pick(string hex)
    {
        SetHex(hex);
        SyncPicker();
        ColorPicked?.Invoke(Hex);
    }

    void CommitHex()
    {
        if (_updating) return;
        var text = _hex.Text.Trim();
        if (System.Text.RegularExpressions.Regex.IsMatch(text, "^#?[0-9a-fA-F]{6}$")) Pick(text);
        else _hex.Text = Hex;
    }

    void SyncPicker()
    {
        var c = (Color)ColorConverter.ConvertFromString(Hex);
        ToHsv(c, out var h, out var s, out var v);
        if (s > 0 && v > 0) _h = h;
        _sv_s = s;
        _sv_v = v;
        UpdatePicker();
    }

    void UpdatePicker()
    {
        _updating = true;
        _square.Background = new SolidColorBrush(FromHsv(_h, 1, 1));
        Canvas.SetLeft(_svMarker, _sv_s * _square.Width - 6);
        Canvas.SetTop(_svMarker, (1 - _sv_v) * _square.Height - 6);
        Canvas.SetLeft(_hueMarker, _h / 360 * 200 - 4);
        _hex.Text = Hex;
        _updating = false;
    }

    void PickSv(Point p)
    {
        _sv_s = Math.Max(0, Math.Min(1, p.X / _square.Width));
        _sv_v = Math.Max(0, Math.Min(1, 1 - p.Y / _square.Height));
        FromPicker();
    }

    void PickHue(double x, double width)
    {
        _h = Math.Max(0, Math.Min(359.9, x / width * 360));
        FromPicker();
    }

    void FromPicker()
    {
        var c = FromHsv(_h, _sv_s, _sv_v);
        Hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        _swatch.Background = new SolidColorBrush(c);
        UpdatePicker();
        ColorPicked?.Invoke(Hex);
    }

    static Color FromHsv(double h, double s, double v)
    {
        var c = v * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = v - c;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0.0), < 120 => (x, c, 0.0), < 180 => (0.0, c, x),
            < 240 => (0.0, x, c), < 300 => (x, 0.0, c), _ => (c, 0.0, x),
        };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    static void ToHsv(Color c, out double h, out double s, out double v)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        v = max;
        s = max == 0 ? 0 : d / max;
        if (d == 0) h = 0;
        else if (max == r) h = 60 * ((g - b) / d % 6);
        else if (max == g) h = 60 * ((b - r) / d + 2);
        else h = 60 * ((r - g) / d + 4);
        if (h < 0) h += 360;
    }

    public override string ToString() => Hex.ToString(CultureInfo.InvariantCulture);
}
