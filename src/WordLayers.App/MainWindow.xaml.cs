using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WordLayers.Engine;

namespace WordLayers.App;

public enum ToastKind { Info, Ok, Error }

public partial class MainWindow : Window
{
    readonly Session _s = new();
    readonly FontCatalog _fonts = new();
    readonly TimelineView _timeline;
    readonly PreviewView _preview;
    readonly StartOptions _options;
    readonly SemaphoreSlim _gate = new(1, 1);
    Editor? _ed;
    List<FontItem> _fontList = [];
    bool _updating;          // true while the panels are being filled from the view
    bool _closingConfirmed;
    bool _playing;
    TimeSpan _lastTick;

    static CultureInfo Inv => CultureInfo.InvariantCulture;

    public MainWindow(StartOptions options)
    {
        _options = options;
        InitializeComponent();
        Native.DarkTitleBar(this);
        _timeline = new TimelineView(_s);
        _preview = new PreviewView(_s, _fonts);
        TimelineHost.Content = _timeline;
        PreviewHost.Content = _preview;

        _s.ViewChanged += OnViewChanged;
        _s.SelectionChanged += () => { RenderPanels(); RenderSelInfo(); };
        _s.PlayheadChanged += RenderTime;
        _timeline.ScrollChanged += SyncScrollBars;
        _timeline.SizeChanged += (_, _) => SyncScrollBars();
        _timeline.MoveRequested += (ids, dt, dTrack) => _ = DoSkippingLocked(ids, ed => ed.MoveClips(ids, dt, dTrack));
        _timeline.TrimRequested += (id, start, dur) => _ = Do(ed => ed.SetTime(id, start, dur));
        _preview.NudgeRequested += (ids, dx, dy) => _ = DoSkippingLocked(ids, ed => ed.NudgePos(ids, dx, dy));

        WirePanels();
        BuildKeysList();
        RestoreLayout();
        RenderAll();
        PreviewKeyDown += OnKey;
        Closing += OnClosing;
        Loaded += OnLoaded;
    }

    // ---------------------------------------------------------------- startup

    async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (_options.Project is { } p) await OpenProject(p, 0);
        else if (_options.Screenshot is null) await ShowPicker(canCancel: false);
        if (_options.Playhead is { } ph) _s.SetPlayhead(ph * 1e6);
        if (_options.SelectAll && _s.View is not null) _s.Select(_s.View.AllClips.Select(c => c.Id));
        if (_options.Screenshot is { } shot)
        {
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(400);
            SaveScreenshot(shot);
            _closingConfirmed = true;
            Close();
        }
    }

    void SaveScreenshot(string path)
    {
        var root = (FrameworkElement)Content;
        var dpi = VisualTreeHelper.GetDpi(this);
        var bmp = new RenderTargetBitmap((int)(root.ActualWidth * dpi.DpiScaleX), (int)(root.ActualHeight * dpi.DpiScaleY),
                                         dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bmp.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var f = File.Create(path);
        enc.Save(f);
    }

    // ---------------------------------------------------------------- running edits

    /// <summary>
    /// Run an edit off the UI thread, then show the new view. Edits run one at a time, in order.
    /// Returns false when the edit was refused (the reason is shown as a notice).
    /// </summary>
    async Task<(bool Ok, T? Value)> Do<T>(Func<Editor, T> op, bool quiet = false)
    {
        var ed = _ed;
        if (ed is null) return (false, default);
        await _gate.WaitAsync();
        var slow = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        slow.Tick += (_, _) => { Mouse.OverrideCursor = Cursors.Wait; slow.Stop(); };
        slow.Start();
        try
        {
            var (value, view) = await Task.Run(() => (op(ed), ed.View()));
            if (ReferenceEquals(ed, _ed)) _s.SetView(view);
            return (true, value);
        }
        catch (EditException ex)
        {
            if (!quiet) Toast(ex.Message, ToastKind.Error);
            if (ReferenceEquals(ed, _ed)) _s.SetView(await Task.Run(ed.View));
            return (false, default);
        }
        catch (Exception ex)
        {
            App.Log(ex.ToString());
            Toast($"Something went wrong ({ex.GetType().Name}: {ex.Message}). Details are in {App.LogFile}.", ToastKind.Error);
            if (ReferenceEquals(ed, _ed)) _s.SetView(await Task.Run(ed.View));
            return (false, default);
        }
        finally
        {
            slow.Stop();
            Mouse.OverrideCursor = null;
            _gate.Release();
        }
    }

    Task<(bool Ok, bool Value)> Do(Action<Editor> op, bool quiet = false) => Do(ed => { op(ed); return true; }, quiet);

    async Task DoSkippingLocked(IReadOnlyCollection<string> ids, Func<Editor, int> op)
    {
        var (ok, n) = await Do(op);
        if (ok && n < ids.Count)
        {
            var skipped = ids.Count - n;
            Toast($"Left {Plural(skipped, "locked clip")} alone.", ToastKind.Info);
        }
    }

    async Task OpenProject(string path, int doc)
    {
        try
        {
            var ed = await Task.Run(() => new Editor(path, doc) { Measurer = _fonts });
            _ed = ed;
            var view = await Task.Run(ed.View);
            _s.SetView(view, fresh: true);
            _timeline.Fit();
            LoadFonts(view);
        }
        catch (EditException ex)
        {
            Toast(ex.Message, ToastKind.Error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            App.Log(ex.ToString());
            Toast($"Could not open that folder: {ex.Message}", ToastKind.Error);
        }
    }

    async void LoadFonts(ProjectView view)
    {
        var used = view.AllClips.Select(c => c.Style.Font).Where(f => f.Length > 0).Distinct().ToList();
        _fontList = await Task.Run(() => _fonts.Scan(used));
        RenderPanels();
    }

    // ---------------------------------------------------------------- notices

    public void Toast(string message, ToastKind kind = ToastKind.Info)
    {
        var accent = kind switch { ToastKind.Error => "Danger", ToastKind.Ok => "Ok", _ => "Accent" };
        var border = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x2D, 0x2D, 0x33)),
            BorderBrush = (Brush)FindResource(accent), BorderThickness = new Thickness(3, 0, 0, 0),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(14, 9, 14, 9), Margin = new Thickness(0, 6, 0, 0),
            MaxWidth = 620,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.45 },
            Child = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None },
        };
        Toasts.Children.Add(border);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(kind == ToastKind.Error ? 6500 : 3200) };
        timer.Tick += (_, _) => { timer.Stop(); Toasts.Children.Remove(border); };
        timer.Start();
    }

    static string Plural(int n, string word) => $"{n} {word}{(n == 1 ? "" : "s")}";

    // ---------------------------------------------------------------- rendering

    void OnViewChanged()
    {
        RenderHeader();
        RenderPanels();
        RenderSelInfo();
        RenderTime();
        SyncScrollBars();
    }

    void RenderAll()
    {
        RenderHeader();
        RenderPanels();
        RenderSelInfo();
        RenderTime();
    }

    void RenderHeader()
    {
        var v = _s.View;
        var has = v is not null;
        SaveBtn.IsEnabled = RestoreBtn.IsEnabled = ReloadBtn.IsEnabled = has;
        UndoBtn.IsEnabled = has && v!.CanUndo;
        RedoBtn.IsEnabled = has && v!.CanRedo;
        StatusText.Text = has ? v!.Project + (v.Dirty ? "  ·  unsaved changes" : "  ·  saved") : "No project open";
        StatusText.Foreground = (Brush)FindResource(has && v!.Dirty ? "Warn" : "Dim");
        Title = (has ? (v!.Dirty ? "• " : "") + v.Project + " – " : "") + "Word Layers";
        _updating = true;
        DocBox.Visibility = has && v!.Docs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (has)
        {
            if (DocBox.Items.Count != v!.Docs.Count || !DocBox.Items.Cast<string>().SequenceEqual(v.Docs))
            {
                DocBox.Items.Clear();
                foreach (var d in v.Docs) DocBox.Items.Add(d);
            }
            DocBox.SelectedIndex = v.Doc;
        }
        _updating = false;
    }

    void RenderSelInfo()
    {
        var v = _s.View;
        if (v is null) { SelInfo.Text = ""; return; }
        var n = _s.Selection.Count;
        var locked = _s.Selection.Count(id => _s.Clip(id)?.Locked == true);
        SelInfo.Text = n > 0 ? $"{n} selected{(locked > 0 ? $", {locked} locked" : "")}" : Plural(v.AllClips.Count(), "text clip");
    }

    static string Clock(long us)
    {
        var t = TimeSpan.FromTicks(us * 10);
        return $"{(int)t.TotalMinutes:00}:{t.Seconds:00}.{t.Milliseconds / 10:00}";
    }

    void RenderTime()
    {
        TimeText.Text = $"{Clock(_s.Playhead)} / {Clock(_s.Duration)}";
        _updating = true;
        Scrub.Maximum = Math.Max(1, _s.Duration);
        Scrub.Value = _s.Playhead;
        _updating = false;
    }

    void SyncScrollBars()
    {
        HScroll.Maximum = _timeline.MaxScrollX;
        HScroll.ViewportSize = Math.Max(1, _timeline.ActualWidth);
        HScroll.LargeChange = Math.Max(1, _timeline.ActualWidth * 0.8);
        HScroll.SmallChange = 40;
        HScroll.Value = _timeline.ScrollX;
        HScroll.Visibility = _timeline.MaxScrollX > 0 ? Visibility.Visible : Visibility.Collapsed;
        VScroll.Maximum = _timeline.MaxScrollY;
        VScroll.ViewportSize = Math.Max(1, _timeline.ActualHeight);
        VScroll.LargeChange = Math.Max(1, _timeline.ActualHeight * 0.8);
        VScroll.SmallChange = TimelineView.Row;
        VScroll.Value = _timeline.ScrollY;
        VScroll.Visibility = _timeline.MaxScrollY > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void HScroll_Scroll(object sender, ScrollEventArgs e) => _timeline.SetScroll(e.NewValue, _timeline.ScrollY);
    void VScroll_Scroll(object sender, ScrollEventArgs e) => _timeline.SetScroll(_timeline.ScrollX, e.NewValue);

    // ---------------------------------------------------------------- side panel

    static string Num(double v, string format = "0.##") => v.ToString(format, Inv);

    static bool TryNum(string text, out double v) =>
        double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, Inv, out v);

    void RenderPanels()
    {
        var v = _s.View;
        var has = v is not null;
        _updating = true;
        foreach (var b in FindButtons(Side)) b.IsEnabled = has;
        LayeringSection.IsEnabled = has;
        if (has)
        {
            var st = v!.Settings;
            SetText(ShortBox, st.ShortMax.ToString(Inv));
            SetText(GroupBox, st.GroupMax.ToString(Inv));
            AutoBox.IsChecked = st.AutoOffset;
            DirBox.SelectedIndex = st.Direction == Settings.Horizontal ? 1 : 0;
            GapSlider.Value = st.Gap;
            ShiftSlider.Value = st.ShiftX;
            WordGapSlider.Value = st.WordGap;
            GapVal.Text = Num(st.Gap, "0.00");
            ShiftVal.Text = Num(st.ShiftX, "0.00");
            WordGapVal.Text = Num(st.WordGap, "0.00");
            SetText(ScaleBox, Num(st.PreviewScale));
            var horizontal = st.Direction == Settings.Horizontal;
            VerticalOpts.Visibility = horizontal ? Visibility.Collapsed : Visibility.Visible;
            HorizontalOpts.Visibility = horizontal ? Visibility.Visible : Visibility.Collapsed;
            VerticalOpts.IsEnabled = HorizontalOpts.IsEnabled = st.AutoOffset;
        }

        var ids = _s.SelectedInOrder;
        var first = ids.Count > 0 ? _s.Clip(ids[0]) : null;
        StylePanel.IsEnabled = first is not null;
        StyleCount.Text = first is null ? "· select clips first" : $"· {Plural(ids.Count, "clip")}";
        CopyStyleBtn.IsEnabled = ids.Count == 1;
        PasteStyleBtn.IsEnabled = has && v!.HasClipboard;
        if (first is not null)
        {
            var st = first.Style;
            FillFonts(st.Font);
            SetText(SizeBox, Num(st.Size));
            ColorBtn.SetHex(st.Color);
            StrokeOn.IsChecked = st.Stroke.On;
            StrokeColor.SetHex(st.Stroke.Color);
            SetSlider(StrokeWidth, StrokeWidthVal, st.Stroke.Width);
            ShadowOn.IsChecked = st.Shadow.On;
            ShadowColor.SetHex(st.Shadow.Color);
            SetSlider(ShadowAlpha, ShadowAlphaVal, st.Shadow.Alpha);
            SetSlider(ShadowBlur, ShadowBlurVal, st.Shadow.Blur);
            SetSlider(ShadowDist, ShadowDistVal, st.Shadow.Distance);
            SetSlider(ShadowAngle, ShadowAngleVal, st.Shadow.Angle);
            GlowOn.IsChecked = st.Glow.On;
            GlowColor.SetHex(st.Glow.Color);
            SetSlider(GlowStrength, GlowStrengthVal, st.Glow.Strength);
            SetSlider(GlowRange, GlowRangeVal, st.Glow.Range);
            GlowName.Text = st.Glow.On ? st.Glow.Name : v!.GlowReady ? "" : "needs one example from CapCut";
            BgOn.IsChecked = st.Background.On;
            BgColor.SetHex(st.Background.Color);
            SetSlider(BgAlpha, BgAlphaVal, st.Background.Alpha);
            SetSlider(BgRadius, BgRadiusVal, st.Background.Radius);
            CurveOn.IsChecked = st.Curve.On;
            SetSlider(CurveAngle, CurveAngleVal, st.Curve.Angle);
            StrokeOpts.Visibility = Show(st.Stroke.On);
            ShadowOpts.Visibility = Show(st.Shadow.On);
            GlowOpts.Visibility = Show(st.Glow.On);
            BgOpts.Visibility = Show(st.Background.On);
            CurveOpts.Visibility = Show(st.Curve.On);
            ExtraRow.Visibility = Show(st.Extra.Count > 0);
        }
        else
        {
            foreach (var opts in new FrameworkElement[] { StrokeOpts, ShadowOpts, GlowOpts, BgOpts, CurveOpts, ExtraRow })
                opts.Visibility = Visibility.Collapsed;
            foreach (var toggle in new ToggleButton[] { StrokeOn, ShadowOn, GlowOn, BgOn, CurveOn }) toggle.IsChecked = false;
            GlowName.Text = "";
        }

        var one = ids.Count == 1 ? first : null;
        ClipPanel.IsEnabled = first is not null;
        ClipTextBox.IsEnabled = one is not null;
        SetText(ClipTextBox, one?.Text ?? "");
        SetText(XBox, first is null ? "" : Num(first.X, "0.###"));
        SetText(YBox, first is null ? "" : Num(first.Y, "0.###"));
        ClipInfo.Text = one is not null
            ? $"{one.Start / 1e6:0.00}s to {one.End / 1e6:0.00}s" + (one.Locked ? " · locked" : "") + (one.Hidden ? " · disabled" : "") + (one.Group is not null ? " · in a layered group" : "")
            : first is not null ? "Position shows the first selected clip. Changing it moves all selected clips by the same amount."
            : "Select a clip.";
        _updating = false;
    }

    static Visibility Show(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    static void SetText(TextBox box, string text)
    {
        if (!box.IsKeyboardFocusWithin) box.Text = text;
    }

    static void SetSlider(Slider s, TextBlock label, double value)
    {
        if (!s.IsMouseCaptureWithin) s.Value = value;
        label.Text = Math.Round(value).ToString(Inv);
    }

    static IEnumerable<Button> FindButtons(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button b && b.Tag is string) yield return b;
            foreach (var nested in FindButtons(child)) yield return nested;
        }
    }

    void FillFonts(string current)
    {
        if (FontBox.IsDropDownOpen) return;
        var list = _fontList;
        if (current.Length > 0 && !list.Any(f => string.Equals(f.Path, current, StringComparison.OrdinalIgnoreCase)))
            list = [new FontItem(current, _fonts.NameOf(current)), .. list];
        if (!ReferenceEquals(FontBox.Tag, list))
        {
            FontBox.ItemsSource = list;
            FontBox.Tag = list;
        }
        FontBox.SelectedItem = list.FirstOrDefault(f => string.Equals(f.Path, current, StringComparison.OrdinalIgnoreCase));
    }

    // ---------------------------------------------------------------- panel input

    readonly DispatcherTimer _styleTimer = new() { Interval = TimeSpan.FromMilliseconds(90) };
    readonly DispatcherTimer _settingsTimer = new() { Interval = TimeSpan.FromMilliseconds(90) };
    JsonObject? _pendingStyle;
    string _pendingKey = "";
    List<string> _pendingIds = [];

    /// <summary>Send a style change after a short pause, so a slider drag becomes one undo step.</summary>
    void PushStyle(JsonObject patch)
    {
        if (_updating || _s.Selection.Count == 0) return;
        _pendingStyle = patch;
        _pendingKey = "style:" + string.Join(",", patch.Select(kv => kv.Key));
        _pendingIds = _s.SelectedInOrder;
        _styleTimer.Stop();
        _styleTimer.Start();
    }

    void FlushStyle()
    {
        _styleTimer.Stop();
        if (_pendingStyle is not { } patch) return;
        _pendingStyle = null;
        var ids = _pendingIds;
        var key = _pendingKey;
        _ = Do(ed => ed.Style(ids, patch, key));
    }

    JsonObject StrokeNow() => new()
    {
        ["on"] = StrokeOn.IsChecked == true, ["color"] = StrokeColor.Hex, ["width"] = Math.Round(StrokeWidth.Value),
    };
    JsonObject ShadowNow() => new()
    {
        ["on"] = ShadowOn.IsChecked == true, ["color"] = ShadowColor.Hex, ["alpha"] = Math.Round(ShadowAlpha.Value),
        ["blur"] = Math.Round(ShadowBlur.Value), ["distance"] = Math.Round(ShadowDist.Value), ["angle"] = Math.Round(ShadowAngle.Value),
    };
    JsonObject GlowNow() => new()
    {
        ["on"] = GlowOn.IsChecked == true, ["color"] = GlowColor.Hex, ["strength"] = Math.Round(GlowStrength.Value),
        ["range"] = Math.Round(GlowRange.Value),
    };
    JsonObject BgNow() => new()
    {
        ["on"] = BgOn.IsChecked == true, ["color"] = BgColor.Hex, ["alpha"] = Math.Round(BgAlpha.Value), ["radius"] = Math.Round(BgRadius.Value),
    };
    JsonObject CurveNow() => new() { ["on"] = CurveOn.IsChecked == true, ["angle"] = Math.Round(CurveAngle.Value) };

    void PushSettings()
    {
        if (_updating) return;
        _settingsTimer.Stop();
        _settingsTimer.Start();
        GapVal.Text = Num(GapSlider.Value, "0.00");
        ShiftVal.Text = Num(ShiftSlider.Value, "0.00");
        WordGapVal.Text = Num(WordGapSlider.Value, "0.00");
    }

    void FlushSettings()
    {
        _settingsTimer.Stop();
        var v = _s.View;
        if (v is null) return;
        var st = v.Settings;
        var patch = new JsonObject
        {
            ["short_max"] = TryNum(ShortBox.Text, out var a) ? (int)a : st.ShortMax,
            ["group_max"] = TryNum(GroupBox.Text, out var b) ? (int)b : st.GroupMax,
            ["auto_offset"] = AutoBox.IsChecked == true,
            ["direction"] = (DirBox.SelectedItem as ComboBoxItem)?.Tag as string ?? Settings.Vertical,
            ["gap"] = Math.Round(GapSlider.Value, 2),
            ["shift_x"] = Math.Round(ShiftSlider.Value, 2),
            ["word_gap"] = Math.Round(WordGapSlider.Value, 2),
            ["preview_scale"] = TryNum(ScaleBox.Text, out var c) && c > 0 ? c : st.PreviewScale,
        };
        _ = Do(ed => ed.SetSettings(patch));
    }

    void WirePanels()
    {
        _styleTimer.Tick += (_, _) => FlushStyle();
        _settingsTimer.Tick += (_, _) => FlushSettings();

        // settings
        foreach (var box in new[] { ShortBox, GroupBox, ScaleBox }) CommitOnEnter(box, PushSettings);
        AutoBox.Click += (_, _) => PushSettings();
        DirBox.SelectionChanged += (_, _) => PushSettings();
        foreach (var s in new[] { GapSlider, ShiftSlider, WordGapSlider }) s.ValueChanged += (_, _) => PushSettings();

        // style
        FontBox.SelectionChanged += (_, _) =>
        {
            if (!_updating && FontBox.SelectedItem is FontItem f) PushStyle(new JsonObject { ["font"] = f.Path });
        };
        CommitOnEnter(SizeBox, () =>
        {
            if (TryNum(SizeBox.Text, out var size) && size > 0) PushStyle(new JsonObject { ["size"] = size });
        });
        ColorBtn.ColorPicked += hex => PushStyle(new JsonObject { ["color"] = hex });
        void Wire(Action push, ToggleButton toggle, ColorButton? color, params Slider[] sliders)
        {
            toggle.Click += (_, _) => push();
            if (color is not null) color.ColorPicked += _ => push();
            foreach (var s in sliders) s.ValueChanged += (_, _) => { if (!_updating) push(); };
        }
        Wire(() => PushStyle(new JsonObject { ["stroke"] = StrokeNow() }), StrokeOn, StrokeColor, StrokeWidth);
        Wire(() => PushStyle(new JsonObject { ["shadow"] = ShadowNow() }), ShadowOn, ShadowColor, ShadowAlpha, ShadowBlur, ShadowDist, ShadowAngle);
        Wire(() => PushStyle(new JsonObject { ["glow"] = GlowNow() }), GlowOn, GlowColor, GlowStrength, GlowRange);
        Wire(() => PushStyle(new JsonObject { ["background"] = BgNow() }), BgOn, BgColor, BgAlpha, BgRadius);
        Wire(() => PushStyle(new JsonObject { ["curve"] = CurveNow() }), CurveOn, null, CurveAngle);
        // live value labels and sub-option visibility while dragging
        foreach (var (s, label) in new[] { (StrokeWidth, StrokeWidthVal), (ShadowAlpha, ShadowAlphaVal), (ShadowBlur, ShadowBlurVal),
                                           (ShadowDist, ShadowDistVal), (ShadowAngle, ShadowAngleVal), (GlowStrength, GlowStrengthVal),
                                           (GlowRange, GlowRangeVal), (BgAlpha, BgAlphaVal), (BgRadius, BgRadiusVal), (CurveAngle, CurveAngleVal) })
            s.ValueChanged += (_, _) => label.Text = Math.Round(s.Value).ToString(Inv);
        foreach (var (toggle, opts) in new (ToggleButton, FrameworkElement)[] { (StrokeOn, StrokeOpts), (ShadowOn, ShadowOpts),
                                                                               (GlowOn, GlowOpts), (BgOn, BgOpts), (CurveOn, CurveOpts) })
            toggle.Click += (_, _) => opts.Visibility = Show(toggle.IsChecked == true);

        // selected clip
        CommitOnEnter(ClipTextBox, () =>
        {
            var ids = _s.SelectedInOrder;
            if (ids.Count == 1 && ClipTextBox.Text != _s.Clip(ids[0])?.Text)
            {
                var text = ClipTextBox.Text;
                _ = Do(ed => ed.SetText(ids[0], text));
            }
        });
        foreach (var (box, axis) in new[] { (XBox, 'x'), (YBox, 'y') })
        {
            CommitOnEnter(box, () =>
            {
                var ids = _s.SelectedInOrder;
                if (ids.Count == 0 || _s.Clip(ids[0]) is not { } first || !TryNum(box.Text, out var value)) return;
                var d = value - (axis == 'x' ? first.X : first.Y);
                if (Math.Abs(d) < 1e-9) return;
                _ = DoSkippingLocked(ids, ed => ed.NudgePos(ids, axis == 'x' ? d : 0, axis == 'y' ? d : 0));
            });
        }
    }

    /// <summary>Apply a text box when Enter is pressed or focus leaves it. Escape puts the old value back.</summary>
    void CommitOnEnter(TextBox box, Action commit)
    {
        var original = "";
        box.GotKeyboardFocus += (_, _) => { original = box.Text; box.SelectAll(); };
        box.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (box.IsKeyboardFocusWithin) return;
            box.Focus();
            e.Handled = true;
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { commit(); original = box.Text; _timeline.Focus(); e.Handled = true; }
            else if (e.Key == Key.Escape) { box.Text = original; _timeline.Focus(); e.Handled = true; }
        };
        box.LostKeyboardFocus += (_, _) => { if (box.Text != original) commit(); };
    }

    // ---------------------------------------------------------------- actions

    void Act_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string act }) _ = Act(act);
        _timeline.Focus();
    }

    async Task Act(string name)
    {
        if (_ed is null) return;
        FlushStyle();
        var ids = _s.IdsOrAll;
        var sel = _s.SelectedInOrder;
        switch (name)
        {
            case "split":
            {
                var (ok, r) = await Do(ed => ed.Split(ids));
                if (!ok || r is null) break;
                if (r.Count > 0)
                {
                    if (sel.Count > 0) _s.Select(r.Ids);
                    Toast($"Split {Plural(r.Count, "clip")} into words.", ToastKind.Ok);
                }
                else Toast("Nothing to split. Clips need more than one word and must not be locked.");
                break;
            }
            case "layer":
            {
                var (ok, n) = await Do(ed => ed.Layer(ids));
                if (ok) Toast(n > 0 ? $"Made {Plural(n, "group")}." : "No runs of short words found. Split clips into words first (S), or raise the short-word limit.",
                              n > 0 ? ToastKind.Ok : ToastKind.Info);
                break;
            }
            case "unlayer":
            {
                var (ok, n) = await Do(ed => ed.Unlayer(ids));
                if (ok) Toast(n > 0 ? $"Unlayered {Plural(n, "group")}." : "No layered groups here.", n > 0 ? ToastKind.Ok : ToastKind.Info);
                break;
            }
            case "lock":
            {
                if (sel.Count == 0) { Toast("Select the clips to lock first."); break; }
                var (ok, r) = await Do(ed => ed.Lock(sel));
                if (ok && r is not null) Toast($"{(r.Locked ? "Locked" : "Unlocked")} {Plural(r.Count, "clip")}.", ToastKind.Ok);
                break;
            }
            case "visible":
            {
                if (sel.Count == 0) { Toast("Select the clips to disable first."); break; }
                var (ok, r) = await Do(ed => ed.SetVisible(sel));
                if (ok && r is not null)
                    Toast(r.Count > 0 ? $"{(r.Visible ? "Enabled" : "Disabled")} {Plural(r.Count, "clip")}." : "Locked clips cannot be disabled.",
                          r.Count > 0 ? ToastKind.Ok : ToastKind.Info);
                break;
            }
            case "delete":
                if (sel.Count > 0) await DoSkippingLocked(sel, ed => ed.Delete(sel));
                break;
            case "copy_style":
            {
                if (sel.Count != 1) { Toast("Select one clip to copy its style."); break; }
                var (ok, _) = await Do(ed => ed.CopyStyle(sel[0]));
                if (ok) Toast("Style copied.", ToastKind.Ok);
                break;
            }
            case "paste_style":
            {
                if (sel.Count == 0) { Toast("Select the clips to paste the style onto."); break; }
                var (ok, n) = await Do(ed => ed.PasteStyle(sel));
                if (ok) Toast($"Style pasted onto {Plural(n, "clip")}.", ToastKind.Ok);
                break;
            }
            case "cut":
            {
                var at = _s.Playhead;
                var (ok, r) = await Do(ed => ed.Cut(ids, at));
                if (ok && r is not null && r.Count == 0) Toast("Nothing to cut. The playhead must be inside an unlocked clip.");
                break;
            }
            case "trim_left":
            case "trim_right":
            {
                var at = _s.Playhead;
                var (ok, n) = await Do(ed => name == "trim_left" ? ed.TrimLeft(ids, at) : ed.TrimRight(ids, at));
                if (ok && n == 0) Toast("Nothing to trim. The playhead must be inside an unlocked clip.");
                break;
            }
        }
    }

    void Cut_Click(object sender, RoutedEventArgs e) => _ = Act("cut");
    void TrimLeft_Click(object sender, RoutedEventArgs e) => _ = Act("trim_left");
    void TrimRight_Click(object sender, RoutedEventArgs e) => _ = Act("trim_right");
    void Delete_Click(object sender, RoutedEventArgs e) => _ = Act("delete");
    void ZoomIn_Click(object sender, RoutedEventArgs e) => _timeline.Zoom(1.4);
    void ZoomOut_Click(object sender, RoutedEventArgs e) => _timeline.Zoom(1 / 1.4);
    void Fit_Click(object sender, RoutedEventArgs e) => _timeline.Fit();
    void Undo_Click(object sender, RoutedEventArgs e) => _ = Do(ed => ed.Undo());
    void Redo_Click(object sender, RoutedEventArgs e) => _ = Do(ed => ed.Redo());

    async void Open_Click(object sender, RoutedEventArgs e) => await ShowPicker(canCancel: _ed is not null);

    async Task ShowPicker(bool canCancel)
    {
        var path = Dialogs.PickProject(this, canCancel);
        if (path is null) return;
        if (_s.View?.Dirty == true && Dialogs.Ask(this, "Unsaved changes", "Throw away unsaved changes?", "Throw away", "Cancel") != 0) return;
        await OpenProject(path, 0);
    }

    async void Doc_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || _s.View is not { } v || DocBox.SelectedIndex < 0 || DocBox.SelectedIndex == v.Doc) return;
        if (v.Dirty && Dialogs.Ask(this, "Unsaved changes", "Throw away unsaved changes?", "Throw away", "Cancel") != 0)
        {
            RenderHeader();
            return;
        }
        await OpenProject(v.Path, DocBox.SelectedIndex);
    }

    async void Save_Click(object sender, RoutedEventArgs e) => await Save();

    async Task<bool> Save(bool force = false, bool openOk = false)
    {
        if (_ed is null) return false;
        FlushStyle();
        // one attempt; a refusal comes back as its message so the questions below can be asked
        var (ok, outcome) = await Do(ed =>
        {
            try { return (Saved: ed.Save(force, openOk), Error: (string?)null); }
            catch (EditException x) { return (Saved: (SaveResult?)null, Error: x.Message); }
        });
        if (!ok) return false;
        if (outcome.Saved is { } r)
        {
            Toast("Saved. Your old version was backed up first (Restore brings it back). Open the project in CapCut to see the changes.", ToastKind.Ok);
            return true;
        }
        var err = outcome.Error ?? "";
        if (err.StartsWith("CAPCUT:"))
        {
            var answer = Dialogs.Ask(this, "CapCut is running",
                "If this project is open in CapCut's editor, CapCut will not show these changes and will overwrite them the next time it saves. " +
                "Go back to CapCut's home screen first.\n\nSave now?", "Save", "Cancel");
            return answer == 0 && await Save(force, true);
        }
        if (err.StartsWith("CHANGED:"))
        {
            var answer = Dialogs.Ask(this, "Project changed on disk",
                "The project files changed since you opened them here (for example, CapCut saved them).\n\n" +
                "Save anyway and replace those changes? A backup is made first.", "Save anyway", "Cancel");
            return answer == 0 && await Save(true, openOk);
        }
        Toast(err, ToastKind.Error);
        return false;
    }

    async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (_ed is not { } ed) return;
        if (Dialogs.Ask(this, "Restore backup", "Put back the files from before the last save? Unsaved changes here are lost.",
                        "Restore", "Cancel") != 0) return;
        try
        {
            var name = await Task.Run(() => Files.RestoreLatestBackup(ed.Project));
            await OpenProject(ed.Project, ed.DocIndex);
            Toast($"Restored backup {name}.", ToastKind.Ok);
        }
        catch (EditException ex) { Toast(ex.Message, ToastKind.Error); }
    }

    async void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (_ed is not { } ed) return;
        if (_s.View?.Dirty == true &&
            Dialogs.Ask(this, "Reload", "Throw away unsaved changes and read the project again?", "Reload", "Cancel") != 0) return;
        var playhead = _s.Playhead;
        await OpenProject(ed.Project, ed.DocIndex);
        _s.SetPlayhead(playhead);
    }

    // ---------------------------------------------------------------- playback

    void Play_Click(object sender, RoutedEventArgs e) => TogglePlay();

    void TogglePlay()
    {
        if (_s.View is null) return;
        _playing = !_playing;
        PlayIcon.Data = (Geometry)FindResource(_playing ? "IcPause" : "IcPlay");
        PlayBtn.ToolTip = _playing ? "Pause (Space)" : "Play (Space)";
        if (_playing)
        {
            if (_s.Playhead >= _s.Duration) _s.SetPlayhead(0);
            _lastTick = TimeSpan.Zero;
            CompositionTarget.Rendering += OnFrame;
        }
        else CompositionTarget.Rendering -= OnFrame;
    }

    void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (_lastTick == TimeSpan.Zero) { _lastTick = now; return; }
        var elapsed = (now - _lastTick).Ticks / 10;
        _lastTick = now;
        if (elapsed <= 0) return;
        var next = _s.Playhead + elapsed;
        _s.SetPlayhead(next);
        _timeline.Follow();
        if (next >= _s.Duration) TogglePlay();
    }

    void Scrub_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_updating) _s.SetPlayhead(_s.SnapFrame(e.NewValue));
    }

    void Step(int frames) => _s.SetPlayhead(_s.SnapFrame(_s.Playhead + frames * _s.Frame));
    void JumpStart_Click(object sender, RoutedEventArgs e) => _s.SetPlayhead(0);
    void JumpEnd_Click(object sender, RoutedEventArgs e) => _s.SetPlayhead(_s.Duration);
    void FrameBack_Click(object sender, RoutedEventArgs e) => Step(-1);
    void FrameFwd_Click(object sender, RoutedEventArgs e) => Step(1);

    // ---------------------------------------------------------------- keyboard

    static readonly (string Keys, string What)[] KeyList =
    [
        ("Drag clip", "move in time or to another track; all selected clips move together"),
        ("Drag clip edge", "trim"),
        ("Drag in preview", "move text on screen (Shift: one direction)"),
        ("C", "cut selected clips at the playhead"),
        ("Q / W", "trim off left / right of the playhead"),
        ("← →", "move selection one frame (Shift: five); with nothing selected, move the playhead"),
        ("Alt + arrows", "nudge text on screen"),
        (", .", "step the playhead one frame"),
        ("Home / End", "jump to start / end"),
        ("Ctrl+A", "select all"),
        ("Ctrl/Shift+click", "add to selection"),
        ("Space", "play / pause"),
        ("Ctrl+wheel", "zoom the timeline"),
        ("Shift+wheel", "scroll sideways"),
        ("Ctrl+Z / Y", "undo / redo"),
        ("Ctrl+S", "save"),
    ];

    void BuildKeysList()
    {
        for (var i = 0; i < KeyList.Length; i++)
        {
            KeysGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var key = new Border { Style = (Style)FindResource("Key"), Margin = new Thickness(0, 3, 10, 3), Child = new TextBlock { Text = KeyList[i].Keys } };
            var what = new TextBlock
            {
                Text = KeyList[i].What, Foreground = (Brush)FindResource("Text2"), FontSize = 12, TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.None, VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetRow(key, i);
            Grid.SetRow(what, i);
            Grid.SetColumn(what, 1);
            KeysGrid.Children.Add(key);
            KeysGrid.Children.Add(what);
        }
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        var ctrl = (mods & ModifierKeys.Control) != 0;
        var shift = (mods & ModifierKeys.Shift) != 0;
        var alt = (mods & ModifierKeys.Alt) != 0;
        if (ctrl && key == Key.S) { e.Handled = true; _ = Save(); return; }
        var typing = Keyboard.FocusedElement is TextBox || FontBox.IsDropDownOpen || DirBox.IsDropDownOpen || DocBox.IsDropDownOpen;
        if (typing || _s.View is null) return;
        if (key == Key.Escape && _timeline.Dragging) { _timeline.CancelDrag(); e.Handled = true; return; }
        var sel = _s.SelectedInOrder;
        e.Handled = true;
        switch (key)
        {
            case Key.C when ctrl && shift: _ = Act("copy_style"); return;
            case Key.V when ctrl && shift: _ = Act("paste_style"); return;
            case Key.Z when ctrl: _ = shift ? Do(ed => ed.Redo()) : Do(ed => ed.Undo()); return;
            case Key.Y when ctrl: _ = Do(ed => ed.Redo()); return;
            case Key.A when ctrl: _s.Select(_s.View.AllClips.Select(c => c.Id)); return;
        }
        if (ctrl) { e.Handled = false; return; }
        switch (key)
        {
            case Key.S: _ = Act("split"); return;
            case Key.G: _ = Act("layer"); return;
            case Key.U: _ = Act("unlayer"); return;
            case Key.L: _ = Act("lock"); return;
            case Key.V: _ = Act("visible"); return;
            case Key.C: _ = Act("cut"); return;
            case Key.Q: _ = Act("trim_left"); return;
            case Key.W: _ = Act("trim_right"); return;
            case Key.D or Key.Delete or Key.Back: _ = Act("delete"); return;
            case Key.Escape: _s.ClearSelection(); return;
            case Key.Space: TogglePlay(); return;
            case Key.OemPlus or Key.Add: _timeline.Zoom(1.4); return;
            case Key.OemMinus or Key.Subtract: _timeline.Zoom(1 / 1.4); return;
            case Key.Home: _s.SetPlayhead(0); return;
            case Key.End: _s.SetPlayhead(_s.Duration); return;
            case Key.OemComma: Step(-1); return;
            case Key.OemPeriod: Step(1); return;
            case Key.Left or Key.Right or Key.Up or Key.Down:
            {
                var big = shift ? 5 : 1;
                var (dx, dy) = key switch { Key.Left => (-1, 0), Key.Right => (1, 0), Key.Up => (0, 1), _ => (0, -1) };
                if (alt)
                {
                    if (sel.Count > 0) _ = DoSkippingLocked(sel, ed => ed.NudgePos(sel, dx * 0.01 * big, dy * 0.01 * big, "nudge"));
                }
                else if (dx != 0)
                {
                    if (sel.Count > 0)
                    {
                        var delta = (long)Math.Round(dx * big * _s.Frame);
                        _ = DoSkippingLocked(sel, ed => ed.MoveClips(sel, delta, 0, "shift"));
                    }
                    else Step(dx * big);
                }
                else e.Handled = false;
                return;
            }
        }
        e.Handled = false;
    }

    // ---------------------------------------------------------------- layout memory and closing

    void RestoreLayout()
    {
        if (Files.ReadWindowSetting("preview_height") is { } ph && Json.IsNum(ph))
            PreviewRow.Height = new GridLength(Math.Max(180, Json.AsNum(ph)));
        if (Files.ReadWindowSetting("side_width") is { } sw && Json.IsNum(sw))
            SideCol.Width = new GridLength(Math.Max(270, Math.Min(640, Json.AsNum(sw))));
        if (Files.ReadWindowSetting("size") is JsonArray { Count: 2 } size)
        {
            Width = Math.Max(MinWidth, Json.AsNum(size[0]));
            Height = Math.Max(MinHeight, Json.AsNum(size[1]));
        }
        if (Json.Truthy(Files.ReadWindowSetting("maximized"))) WindowState = WindowState.Maximized;
        if (Files.ReadWindowSetting("sections") is JsonObject sections)
            foreach (var ex in new[] { ActionsSection, LayeringSection, StyleSection, ClipSection, KeysSection })
                if (sections[ex.Name] is { } open) ex.IsExpanded = Json.Truthy(open);
        foreach (var ex in new[] { ActionsSection, LayeringSection, StyleSection, ClipSection, KeysSection })
        {
            ex.Expanded += (_, _) => SaveSections();
            ex.Collapsed += (_, _) => SaveSections();
        }
    }

    void SaveSections()
    {
        var o = new JsonObject();
        foreach (var ex in new[] { ActionsSection, LayeringSection, StyleSection, ClipSection, KeysSection })
            o[ex.Name] = ex.IsExpanded;
        Files.WriteWindowSetting("sections", o);
    }

    void Splitter_DragCompleted(object sender, DragCompletedEventArgs e) => SaveLayout();

    void SaveLayout()
    {
        if (_options.Screenshot is not null) return;
        Files.WriteWindowSetting("preview_height", PreviewRow.ActualHeight);
        Files.WriteWindowSetting("side_width", SideCol.ActualWidth);
        Files.WriteWindowSetting("maximized", WindowState == WindowState.Maximized);
        if (WindowState == WindowState.Normal) Files.WriteWindowSetting("size", new JsonArray(ActualWidth, ActualHeight));
    }

    async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closingConfirmed) return;
        SaveLayout();
        FlushStyle();
        if (_s.View?.Dirty != true) return;
        e.Cancel = true;
        var answer = Dialogs.Ask(this, "Unsaved changes", $"Save the changes to {_s.View.Project} before closing?",
                                 "Save", "Don't save", "Cancel");
        if (answer == 0 && !await Save()) return;
        if (answer is 0 or 1)
        {
            _closingConfirmed = true;
            Close();
        }
    }
}
