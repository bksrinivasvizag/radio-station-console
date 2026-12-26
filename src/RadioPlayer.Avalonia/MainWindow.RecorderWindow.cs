using RadioPlayer.Core.Models;
using System.Globalization;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RadioPlayer.Controls;
using RadioPlayer.Core.Recording;
using RadioPlayer.Core.Services;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;
using Shape = Avalonia.Controls.Shapes.Shape;

namespace RadioPlayer;

/// <summary>
/// The Recorder's window, a window of its own as in BK Audio Player (see <see cref="OpenRecorder"/>), with its questions inside it;
/// the recording schedules' own small window; and the recording schedule editor.
/// </summary>
public partial class MainWindow
{
    private Window? _recWin;
    private StackPanel _rwBox = null!;
    private Ellipse _rwDot = null!;
    private TextBlock _rwTime = null!, _rwCount = null!, _rwStatus = null!, _rwMarks = null!, _rwGainText = null!, _rwSum = null!, _rwLastText = null!;
    private Border _rwCountChip = null!, _rwLast = null!;
    private LevelMeter _rwMeterL = null!, _rwMeterR = null!;
    private Button _rwGo = null!, _rwPause = null!, _rwMark = null!, _rwStopAt = null!, _rwStop = null!;
    private Icon _rwPauseIcon = null!;
    private TextBlock _rwPauseText = null!, _rwStopAtText = null!;
    private ScrubBar _rwGain = null!;
    private Grid? _rwRoot;                         // what the Recorder shows (made once): in its window, or in its tab
    private ScrollViewer _rwScroll = null!;
    private bool _rwInWindow;
    private Grid _rwLayer = null!;                 // the questions inside the window ("Stop and save?", "Stop at…")
#pragma warning disable CS0414     // (which question is open: kept as in WPF, where nothing reads it yet either)
    private string _rwLayerKind = "";
#pragma warning restore CS0414
    private string _rwSumText = "";                // (what the "From:" lines show now: made again only when it changes)
    private bool _recGainDirty;

    private const double RecBarHeight = 32;

    /// <summary>
    /// What the Recorder shows, made once. It moves between the Recorder's own window and its tab (when a box has the tab).
    /// <list type="bullet">
    /// <item>Its parts: the time, the L / R meters, Record, Pause / Resume, Marker, Stop at…, Stop and save, the recording
    /// volume, what it records from (Settings) and the file saved last.</item>
    /// <item>Its questions ("Stop and save?", "Stop at…") open inside it.</item>
    /// </list>
    /// </summary>
    private Grid RecContent()
    {
        if (_rwRoot != null) return _rwRoot;
        var box = new StackPanel { Margin = new Thickness(16, 12, 16, 14), VerticalAlignment = VerticalAlignment.Top, MaxWidth = 900 };
        _rwBox = box;

        // ---- the time, with the stop time beside it
        var top = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        _rwDot = new Ellipse { Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        _rwTime = new TextBlock { Text = "00:00:00", FontFamily = RecClockFont, FontSize = 34, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        _rwCount = new TextBlock { FontFamily = RecClockFont, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var countRow = new StackPanel { Orientation = Orientation.Horizontal };
        countRow.Children.Add(new Icon { Kind = "stop", Width = 10, Height = 10, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
        countRow.Children.Add(_rwCount);
        _rwCountChip = new Border { CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(1), Padding = new Thickness(8, 3, 9, 3), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Child = countRow, IsVisible = false };
        _rwCountChip.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        top.Children.Add(_rwDot);
        top.Children.Add(_rwTime);
        top.Children.Add(_rwCountChip);
        box.Children.Add(top);

        _rwStatus = new TextBlock { TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 10), MinHeight = 18 };
        box.Children.Add(_rwStatus);

        // ---- the level meters: −60 dB at the left, 0 dB at the right
        var meters = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        ToolTip.SetTip(meters, "How loud the sound comes in. Green and yellow are good; red at the right end is too loud (it will sound distorted) — turn the recording volume down.");
        meters.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        meters.ColumnDefinitions.Add(new ColumnDefinition());
        meters.RowDefinitions.Add(new RowDefinition());
        meters.RowDefinitions.Add(new RowDefinition());
        _rwMeterL = new LevelMeter { Height = 10, Margin = new Thickness(0, 2, 0, 4) };
        _rwMeterR = new LevelMeter { Height = 10, Margin = new Thickness(0, 4, 0, 2) };
        AddCell(meters, Muted("L"), 0, 0); AddCell(meters, _rwMeterL, 0, 1);
        AddCell(meters, Muted("R"), 1, 0); AddCell(meters, _rwMeterR, 1, 1);
        box.Children.Add(meters);

        // ---- the buttons (they wrap to a second line in a narrow window, as BK's)
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(8, 0, 0, 2) };
        _rwGo = RwButton("rec", "Record", () => RecGo(), out var goText);
        RecRedButton(_rwGo, goText);
        _rwPause = RwButton("pause", "Pause", () => _rec.Pause(!_rec.IsPaused), out _rwPauseText);
        _rwPauseIcon = (Icon)((StackPanel)_rwPause.Content!).Children[0];
        _rwMark = RwButton("marker", "Marker", () => RecMark(), out _);
        ToolTip.SetTip(_rwMark, "Place a marker at this moment of the recording (key M). Markers show at their places when the recording is opened in Adobe Audition or another editor.");
        ((Icon)((StackPanel)_rwMark.Content!).Children[0]).SetResourceReference(RadioPlayer.Controls.Icon.ForegroundProperty, "OnBrush");
        _rwStopAt = RwButton("timer", "Stop at…", RecStopAtLayer, out _rwStopAtText);
        _rwStop = RwButton("stop", "Stop and save", () => RecAskStop(inWindow: true), out _);
        foreach (var b in new[] { _rwGo, _rwPause, _rwMark, _rwStopAt, _rwStop }) buttons.Children.Add(b);
        box.Children.Add(buttons);

        _rwMarks = new TextBlock { TextAlignment = TextAlignment.Center, FontSize = 12, TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 0, 0, 6) };
        _rwMarks.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        box.Children.Add(_rwMarks);

        // ---- the recording volume, 0 – 200 % (double-click: 100 %)
        var vol = new Grid { Margin = new Thickness(0, 6, 0, 12) };
        ToolTip.SetTip(vol, "100% is the sound as it comes in; lower it when the meters reach red, raise it (up to 200%) for a quiet input. Double-click for 100%.");
        vol.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        vol.ColumnDefinitions.Add(new ColumnDefinition());
        vol.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        _rwGain = new ScrubBar { Height = 6, Margin = new Thickness(10, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Value = RecOpt.Gain / 200.0 };
        _rwGain.SetResourceReference(ScrubBar.FillProperty, "Accent2Brush");
        _rwGain.ValueChanged += v => RecSetGain((int)Math.Round(v * 200));
        _rwGain.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.ClickCount == 2 && e.GetCurrentPoint(_rwGain).Properties.IsLeftButtonPressed) { RecSetGain(100); _rwGain.Value = 0.5; e.Handled = true; }
        }, RoutingStrategies.Tunnel);
        _rwGainText = new TextBlock { FontWeight = FontWeight.SemiBold, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        AddCell(vol, Muted("Recording volume"), 0, 0); AddCell(vol, _rwGain, 0, 1); AddCell(vol, _rwGainText, 0, 2);
        box.Children.Add(vol);

        // ---- what it records from, the format and the folder (Settings › Recording)
        var sum = new DockPanel();
        var setBtn = RwButton("gear", "Settings", RecOpenSettings, out _);
        setBtn.Margin = new Thickness(8, 0, 0, 0);
        ToolTip.SetTip(setBtn, "What is recorded from, the format and the folder: Settings › Recording");
        DockPanel.SetDock(setBtn, Dock.Right);
        sum.Children.Add(setBtn);
        _rwSum = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, LineHeight = 18 };
        _rwSum.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        sum.Children.Add(_rwSum);
        box.Children.Add(Boxed(sum, "Panel2Brush"));

        // ---- the file saved last: what was saved on one line, its three buttons on the next (side by side, the same width)
        var lastRow = new StackPanel();
        _rwLastText = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        lastRow.Children.Add(_rwLastText);
        var lastBtns = new Grid();
        for (int i = 0; i < 3; i++) lastBtns.ColumnDefinitions.Add(new ColumnDefinition());
        var show = SavedBtn("Show in folder", "Show the file in its folder", () => { if (_recLastSaved != null) RecShowInFolder(_recLastSaved.File); });
        var pre = SavedBtn("Pre-listen", "Hear it on the pre-listen sound card", () => { if (_recLastSaved != null) PrelistenFile(_recLastSaved.File, Path.GetFileNameWithoutExtension(_recLastSaved.File)); });
        var add = SavedBtn("Add to playlist", "Add the recording to the end of the playlist", () => { if (_recLastSaved != null) _ = AddPaths(new[] { _recLastSaved.File }, source: "Recorder (recorded here)"); });
        show.Margin = new Thickness(0, 0, 3, 0);
        pre.Margin = new Thickness(3, 0, 3, 0);
        add.Margin = new Thickness(3, 0, 0, 0);
        AddCell(lastBtns, show, 0, 0); AddCell(lastBtns, pre, 0, 1); AddCell(lastBtns, add, 0, 2);
        lastRow.Children.Add(lastBtns);
        _rwLast = Boxed(lastRow, "OnAirRowBrush");
        _rwLast.Margin = new Thickness(0, 10, 0, 0);
        box.Children.Add(_rwLast);

        // ---- the questions show over the rest
        _rwLayer = new Grid { IsVisible = false };
        _rwScroll = new ScrollViewer { Content = box, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        var root = new Grid();
        root.Children.Add(_rwScroll);
        root.Children.Add(_rwLayer);
        box.SizeChanged += (_, _) => RecFitWindow();
        _rwLayer.SizeChanged += (_, _) => RecFitWindow();
        root.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!_rwInWindow && e.Key == Key.Escape && _rwLayer.IsVisible) { RecLayerClose(); e.Handled = true; }
        }, RoutingStrategies.Tunnel);
        _rwRoot = root;
        return root;
    }

    /// <summary>
    /// The Recorder's own window, as in BK Audio Player. It has its own taskbar button and stays when the player is minimized.
    /// <list type="bullet">
    /// <item>Its title bar has Minimize and Close.</item>
    /// <item>It is exactly as tall as what it shows; only its width can be dragged.</item>
    /// </list>
    /// Closed while recording, the recording goes on; the red time above Auto opens it again. Closed while a box has the
    /// Recorder's tab, the Recorder goes back into the tab.
    /// </summary>
    private void OpenRecorder()
    {
        if (_recWin != null)
        {
            if (_recWin.WindowState == WindowState.Minimized) _recWin.WindowState = WindowState.Normal;
            _recWin.Activate();
            return;
        }
        var root = RecContent();
        RecDetach(root);
        _rwScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;     // (the window is as tall as what it shows)

        // ---- the window: its own title bar, then the Recorder.
        // MAC: WPF's WindowChrome becomes Avalonia's extended client area without the system's chrome: no system title bar and no
        // traffic-light buttons (the bar below has Minimize and Close, and moves the window); the system's resize border, shadow and
        // corners stay. Only the width can be dragged: RecFitWindow keeps the height fixed (MinHeight = MaxHeight).
        var win = new Window
        {
            Title = "Recorder — " + _settings.DisplayName,
            Width = Math.Clamp(double.IsNaN(RecOpt.WindowWidth) ? 380 : RecOpt.WindowWidth, 340, 900),
            Height = 420,
            MinWidth = 340,
            MaxWidth = 900,
            ShowInTaskbar = true,
            CanResize = true,
            WindowStartupLocation = WindowStartupLocation.Manual,
            ExtendClientAreaToDecorationsHint = true,
            ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.NoChrome,
            ExtendClientAreaTitleBarHeightHint = RecBarHeight,
        };
        Ui.WindowLook(win);
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(RecBarHeight) });
        layout.RowDefinitions.Add(new RowDefinition());
        var bar = RecTitleBar(win);
        layout.Children.Add(bar);
        Grid.SetRow(root, 1);
        layout.Children.Add(root);
        _rwInWindow = true;
        var frame = new Border { BorderThickness = new Thickness(1), Child = layout };
        frame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        win.Content = frame;

        // its place: where it was, else at the left of the player's window (Settings opens at the right: both are seen)
        double left = RecOpt.WindowLeft, topY = RecOpt.WindowTop;
        bool onScreen = !double.IsNaN(left) && !double.IsNaN(topY)
            && Screens.All.Any(s => left > s.Bounds.X - 50 && left < s.Bounds.Right - 100 && topY > s.Bounds.Y - 10 && topY < s.Bounds.Bottom - 100);
        var origin = WindowState == WindowState.Normal ? Position : Screens.Primary?.WorkingArea.Position ?? new PixelPoint(0, 0);
        win.Position = onScreen
            ? new PixelPoint((int)left, (int)topY)
            : new PixelPoint(origin.X + (int)(40 * DesktopScaling), origin.Y + (int)(90 * DesktopScaling));

        win.Opened += (_, _) => Dispatcher.UIThread.Post(RecFitWindow, DispatcherPriority.Loaded);
        // not maximizable (a double-click on its title bar, or the system's zoom / full screen, would fill the screen with it)
        win.PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.WindowStateProperty && win.WindowState is WindowState.Maximized or WindowState.FullScreen)
                Dispatcher.UIThread.Post(() => win.WindowState = WindowState.Normal);
        };
        bool mHeld = false;                            // (a held M key repeats: one marker per press)
        win.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                if (_rwLayer.IsVisible) RecLayerClose();
                else if (!_rec.IsRecording) win.Close();
                e.Handled = true;
            }
            else if (e.Key == Key.M)
            {
                bool repeat = mHeld;
                mHeld = true;
                if (e.KeyModifiers == KeyModifiers.None && !repeat && _rec.IsRecording
                    && !_rwLayer.IsVisible && win.FocusManager?.GetFocusedElement() is not TextBox)
                {
                    RecMark();
                    e.Handled = true;
                }
            }
        }, RoutingStrategies.Tunnel);
        win.AddHandler(KeyUpEvent, (_, e) => { if (e.Key == Key.M) mHeld = false; }, RoutingStrategies.Tunnel);
        win.Closing += (_, _) => RecRememberPlace(win);
        win.Closed += (_, _) =>
        {
            _recWin = null;
            _rwInWindow = false;
            RecDetach(root);
            RecTabUi();                                // (back into its tab, when a box has it)
            if (!_rec.IsRecording && !RecTabVisible()) _rec.Close();      // (a recording goes on; with none, the input is let go)
            RecUi();
        };
        _recWin = win;
        // MAC: WPF kept this window right above the player's (a Win32 hook on the player's window and SetWindowPos). Avalonia has no
        // way to put a window in front without making it the active one, so here it is an ordinary window of its own: the
        // Recorder button above AUTO brings it forward.
        win.Show();
        DarkTitleBar.Apply(win);
        RecTabUi();
        RecUi();
        if (!_rec.IsRecording && !(_rec.IsListening && _rec.Source == RecOpt.Source)) RecOpenSource();
    }

    /// <summary>As tall as what it shows (also when the buttons wrap in a narrow window, or the saved file shows); only the width can change.</summary>
    private void RecFitWindow()
    {
        if (!_rwInWindow || _recWin is not { } win || win.WindowState != WindowState.Normal) return;
        double h = RecBarHeight + _rwBox.Bounds.Height + _rwBox.Margin.Top + _rwBox.Margin.Bottom + 2;
        if (_rwLayer.IsVisible && _rwLayer.Children.Count > 1 && _rwLayer.Children[1] is Control q)
            h = Math.Max(h, RecBarHeight + q.Bounds.Height + 30);
        h = Math.Min(h, RecWorkAreaHeight(win));
        if (Math.Abs(win.Height - h) <= 0.5 && Math.Abs(win.MinHeight - h) <= 0.5 && Math.Abs(win.MaxHeight - h) <= 0.5) return;
        win.MinHeight = 0;
        win.MaxHeight = double.PositiveInfinity;
        win.Height = h;
        win.MinHeight = h;
        win.MaxHeight = h;
    }

    /// <summary>The height of the screen's working area the window is on (WPF's SystemParameters.WorkArea.Height), in the window's units.</summary>
    private double RecWorkAreaHeight(Window? w = null)
    {
        w ??= this;
        var screen = w.Screens.ScreenFromWindow(w) ?? Screens.ScreenFromWindow(this) ?? Screens.Primary;
        return screen != null ? screen.WorkingArea.Height / Math.Max(0.1, screen.Scaling) : 800;
    }

    private static void RecDetach(Control e)
    {
        switch (e.Parent)
        {
            case Panel p: p.Children.Remove(e); break;
            case Decorator d: d.Child = null; break;
            case ContentControl c: c.Content = null; break;
        }
    }

    // =================================================================== the Recorder's tab (box 1 or box 2 can show it)

    private Grid _recTab = null!;
    private Border _recTabHolder = null!;
    private Control _recTabAway = null!;
    private bool _recTabShown;

    /// <summary>
    /// The Recorder as a tab of box 1 or box 2 (the ⋯ menu of a box, or Settings › Layout). It is the same Recorder as its
    /// window: "Open in a window" moves it into its own window, and closing that window brings it back to the tab.
    /// The sound input is open (the meters move) while the tab shows, and let go when it is hidden and nothing records.
    /// </summary>
    private TabPage MakeRecorderTab()
    {
        _recTab = new Grid { Margin = new Thickness(8) };
        _recTab.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _recTab.RowDefinitions.Add(new RowDefinition());

        var header = new DockPanel { Margin = new Thickness(2, 0, 0, 2), LastChildFill = false };
        var pop = new Button { Content = "Open in a window", Theme = Ui.Theme("SmallButton"), Margin = new Thickness(0) };
        ToolTip.SetTip(pop, "Open the Recorder in a window of its own (closing that window brings it back to this tab)");
        pop.Click += (_, _) => OpenRecorder();
        DockPanel.SetDock(pop, Dock.Right);
        header.Children.Add(pop);
        header.Children.Add(new TextBlock { Text = "RECORDER", Theme = Ui.Theme("SectionTitle"), VerticalAlignment = VerticalAlignment.Center });
        _recTab.Children.Add(header);

        _recTabHolder = new Border();
        Grid.SetRow(_recTabHolder, 1);
        _recTab.Children.Add(_recTabHolder);

        var away = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(12), IsVisible = false };
        var awayText = new TextBlock { Text = "The Recorder is open in its own window.", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        awayText.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        away.Children.Add(awayText);
        var awayButtons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
        var showWin = Ui.Button("Show the window", (_, _) => OpenRecorder());
        showWin.Margin = new Thickness(0, 0, 8, 0);
        var back = Ui.Button("Bring it back here", (_, _) => _recWin?.Close());
        ToolTip.SetTip(back, "Close the Recorder's window and show the Recorder in this tab (a recording goes on)");
        awayButtons.Children.Add(showWin);
        awayButtons.Children.Add(back);
        away.Children.Add(awayButtons);
        Grid.SetRow(away, 1);
        _recTab.Children.Add(away);
        _recTabAway = away;

        // WPF's IsVisibleChanged (which also follows the boxes and the parking place): the tab's own visibility and its place are
        // followed here, the rest by the Recorder's timer (RecTabCheck, four times a second)
        _recTab.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) RecTabCheck(); };
        _recTab.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(RecTabCheck);
        _recTab.DetachedFromVisualTree += (_, _) => RecTabCheck();
        return new TabPage("recorder", "Recorder", _recTab);
    }

    /// <summary>The Recorder's tab is on screen: shown in its box (not parked, the box not hidden), in a window.</summary>
    private bool RecTabVisible() => _recTab != null && _recTab.IsEffectivelyVisible && TopLevel.GetTopLevel(_recTab) != null;

    /// <summary>The tab came on screen or went away since the last look: <see cref="RecTabShown"/>.</summary>
    private void RecTabCheck()
    {
        if (_recTab == null || _rec is null) return;
        bool shown = RecTabVisible();
        if (shown == _recTabShown) return;
        _recTabShown = shown;
        RecTabShown();
    }

    /// <summary>The tab shows the Recorder, or (while its window is open) a note with the way back.</summary>
    private void RecTabUi()
    {
        if (_recTab == null) return;
        bool away = _recWin != null;
        _recTabAway.IsVisible = away;
        _recTabHolder.IsVisible = !away;
        if (!away && _rwRoot is { Parent: null } root)
        {
            _rwScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _recTabHolder.Child = root;
        }
    }

    private void RecTabShown()
    {
        if (_rec is null || _recWin != null) return;
        if (RecTabVisible())
        {
            RecContent();
            RecTabUi();
            RecUi();
            if (!_rec.IsRecording && !(_rec.IsListening && _rec.Source == RecOpt.Source)) RecOpenSource();
        }
        else if (!_rec.IsRecording) _rec.Close();
    }

    /// <summary>The Recorder button above Auto (and Settings › Recording's): the Recorder's tab when a box has it, else its window.</summary>
    private void RecShow()
    {
        if (_recWin == null && BoxOfTab("recorder") is { } box)
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            OpenTab(box, "recorder");
            return;
        }
        OpenRecorder();
    }

    /// <summary>The red Record button (and the red "Stop and save" of the question): BK's.</summary>
    private static void RecRedButton(Button b, TextBlock text)
    {
        b.SetResourceReference(BackgroundProperty, "RecGoBrush");
        b.SetResourceReference(BorderBrushProperty, "RecGoBrush");
        b.SetResourceReference(ForegroundProperty, "RecGoTextBrush");
        text.FontWeight = FontWeight.SemiBold;
        b.Padding = new Thickness(18, 9, 18, 9);
    }

    private static Bitmap? _recLogo;
    private static bool _recLogoTried;

    /// <summary>The app's logo for the title bar (null when it can't be read: the title alone).</summary>
    private static Bitmap? RecLogo()
    {
        if (_recLogoTried) return _recLogo;
        _recLogoTried = true;
        try
        {
            using var s = AssetLoader.Open(new Uri("avares://RadioStationConsole/Assets/logo-256.png"));
            _recLogo = new Bitmap(s);
        }
        catch { /* (no picture: the title alone) */ }
        return _recLogo;
    }

    /// <summary>Its title bar: the icon, the title, then Minimize and Close. Dragging it moves the window.</summary>
    private Grid RecTitleBar(Window win)
    {
        var bar = new Grid();
        bar.SetResourceReference(Panel.BackgroundProperty, "PanelBrush");
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new Image { Source = RecLogo(), Width = 16, Height = 16, Margin = new Thickness(10, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapInterpolationMode(icon, BitmapInterpolationMode.HighQuality);
        var title = new TextBlock { Text = win.Title, FontSize = 12, Opacity = 0.85, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var min = RecBarButton("minimize", "Minimize", () => win.WindowState = WindowState.Minimized);
        var close = RecBarButton("x", "Close (a recording goes on)", () => win.Close());
        var help = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        CornerHelp.Attach(win, WindowHelp.Recorder, help);
        AddCell(bar, icon, 0, 0); AddCell(bar, title, 0, 1); AddCell(bar, help, 0, 2); AddCell(bar, min, 0, 3); AddCell(bar, close, 0, 4);
        // (WPF: WindowChrome's caption) the bar moves the window; its buttons stay buttons
        bar.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(bar).Properties.IsLeftButtonPressed || IsInButton(e.Source)) return;
            win.BeginMoveDrag(e);
        };
        return bar;
    }

    /// <summary>Minimize / Close of the title bar (WPF: the Segoe MDL2 glyphs E921 and E8BB; here the drawn icons).</summary>
    private static Button RecBarButton(string icon, string tip, Action click)
    {
        var b = new Button
        {
            Theme = Ui.Theme("BkIcon"), Width = 46, Height = RecBarHeight,
            Content = new Icon { Kind = icon, Width = 10, Height = 10 },
        };
        ToolTip.SetTip(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    private void RecRememberPlace(Window win)
    {
        if (win.WindowState != WindowState.Normal) return;
        RecOpt.WindowLeft = win.Position.X;
        RecOpt.WindowTop = win.Position.Y;
        RecOpt.WindowWidth = win.Bounds.Width;
        try { _settings.Save(); } catch { }
    }

    /// <summary>The Recorder's Settings button: the player comes forward with Settings › Recording.</summary>
    private void RecOpenSettings()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        OpenSettings("recording");
    }

    /// <summary>The chosen input is opened, so its level shows before anything is recorded.</summary>
    private void RecOpenSource()
    {
        _recProblem = "";
        try { _rec.Listen(RecOpt.Source); }
        catch (Exception ex) { _recProblem = ex.Message; }
        RecUi();
    }

    private void RecSetGain(int percent)
    {
        RecOpt.Gain = Math.Clamp(percent, 0, 200);
        _rec.Gain = RecOpt.Gain / 100f;
        _recGainDirty = true;
        if (_rwGainText != null) _rwGainText.Text = RecOpt.Gain + "%";
        Dispatcher.UIThread.Post(() =>
        {
            if (!_recGainDirty || _rwGain is { IsScrubbing: true }) return;
            _recGainDirty = false;
            try { _settings.Save(); } catch { }
        }, DispatcherPriority.ApplicationIdle);
    }

    private void RecWinMeters(float l, float r)
    {
        if (_rwRoot == null) return;
        _rwMeterL.Push(l);
        _rwMeterR.Push(r);
    }

    /// <summary>What the window shows (called with the top bar, several times a second while it records).</summary>
    private void RecWinUi()
    {
        if (_rwRoot == null) return;
        bool on = _rec.IsRecording, paused = _rec.IsPaused, blinkOff = DateTime.Now.Millisecond >= 500;
        _rwTime.Text = RecordingNames.Clock(on ? _rec.Seconds : 0);
        _rwDot.SetResourceReference(Shape.FillProperty, !on ? "BorderBrush" : paused ? "OnBrush" : "MuteOnBrush");
        _rwDot.Opacity = on && !paused && blinkOff ? 0.3 : 1;

        var stopAt = RecStopTime();
        bool soon = stopAt is { } sa && sa - DateTime.Now <= RecStopSoon;
        _rwCountChip.IsVisible = stopAt != null;
        if (stopAt is { } at)
        {
            _rwCount.Text = soon ? RecLeft(at) : at.ToString("HH:mm");
            ToolTip.SetTip(_rwCountChip, soon ? $"Stops by itself in {RecLeft(at)} (at {at:HH:mm})" : $"Stops by itself at {at:HH:mm}{(at.Date != DateTime.Today ? " tomorrow" : "")}");
            _rwCountChip.SetResourceReference(TextElement.ForegroundProperty, soon ? "OnBrush" : "MutedBrush");
            if (soon) _rwCountChip.SetResourceReference(Border.BackgroundProperty, "OnBgBrush"); else _rwCountChip.ClearValue(Border.BackgroundProperty);
            _rwCountChip.SetResourceReference(Border.BorderBrushProperty, soon ? "OnBrush" : "BorderBrush");
            _rwCountChip.Opacity = soon && blinkOff ? 0.45 : 1;
        }

        string file = Path.GetFileName(_rec.File ?? "");
        long bytes = (long)(RecOpt.BytesPerHour() * _rec.FileSeconds / 3600);
        bool silent = RecIsSilent();
        _rwStatus.Text = on
            ? $"{(paused ? "Paused" : "Recording")} — {file}{(_rec.Part > 1 ? $" (part {_rec.Part})" : "")} · about {RecordingNames.Size(Math.Max(1024, bytes))}"
              + (stopAt is { } s2 ? $" · stops by itself at {s2:HH:mm}" : "")
              + (silent ? " · nothing has come in for a while — is the microphone on?" : "")
            : _recProblem.Length > 0 ? _recProblem
            : _recFormatNote.Length > 0 ? _recFormatNote                 // (MAC: a format that can't be written: said until the next recording)
            : _rec.IsListening ? "Ready — the meters show the sound coming in"
            : "Opening the sound input…";
        _rwStatus.SetResourceReference(TextBlock.ForegroundProperty,
            (!on && (_recProblem.Length > 0 || _recFormatNote.Length > 0)) || silent ? "WarnBrush" : "MutedBrush");

        _rwGo.IsEnabled = !on;
        _rwPause.IsEnabled = _rwMark.IsEnabled = _rwStop.IsEnabled = _rwStopAt.IsEnabled = on;
        _rwPauseIcon.Kind = paused ? "play" : "pause";
        _rwPauseText.Text = paused ? "Resume" : "Pause";
        if (paused)
        {
            // Resume flashes yellow (BK's): a paused recording records nothing
            _rwPause.SetResourceReference(BackgroundProperty, "OnBgBrush");
            _rwPause.SetResourceReference(BorderBrushProperty, "OnRingBrush");
            _rwPause.SetResourceReference(ForegroundProperty, "OnBrush");
            _rwPauseText.FontWeight = FontWeight.SemiBold;
            _rwPause.Opacity = blinkOff ? 0.55 : 1;
        }
        else
        {
            _rwPause.ClearValue(BackgroundProperty); _rwPause.ClearValue(BorderBrushProperty); _rwPause.ClearValue(ForegroundProperty);
            _rwPauseText.FontWeight = FontWeight.Normal;
            _rwPause.Opacity = 1;
        }

        _rwStopAtText.Text = stopAt is { } st ? $"Stops {st:HH:mm}" : "Stop at…";
        if (stopAt != null)
        {
            _rwStopAt.SetResourceReference(ForegroundProperty, "OnBrush");
            _rwStopAt.SetResourceReference(BackgroundProperty, "OnBgBrush");
            _rwStopAt.SetResourceReference(BorderBrushProperty, "OnRingBrush");
            _rwStopAtText.FontWeight = FontWeight.SemiBold;
        }
        else
        {
            _rwStopAt.ClearValue(ForegroundProperty); _rwStopAt.ClearValue(BackgroundProperty); _rwStopAt.ClearValue(BorderBrushProperty);
            _rwStopAtText.FontWeight = FontWeight.Normal;
        }
        ToolTip.SetTip(_rwStopAt, stopAt is { } st2
            ? $"The recording stops by itself at {st2:HH:mm}{(st2.Date != DateTime.Today ? " tomorrow" : "")} — click to change it, or to take it off"
            : "Let the recording stop by itself: after a length of time, or at a time of day");

        int marks = _rec.MarkerCount;
        string markText = on && marks > 0 && _rec.LastMarker is { } lm ? $"{marks} marker{(marks == 1 ? "" : "s")} · the last: {lm.Name} at {RecordingNames.Clock(lm.Seconds)}" : "";
        _rwMarks.Text = markText;
        _rwMarks.IsVisible = markText.Length > 0;

        _rwGainText.Text = RecOpt.Gain + "%";
        if (!_rwGain.IsScrubbing) _rwGain.Value = RecOpt.Gain / 200.0;
        string from = RecSourceWords();
        string rest = $"{RecOpt.FormatWords} · {Recorder.FolderOf(RecOpt)}"
                      + (RecOpt.SplitMinutes > 0 ? $" · a new file every {(RecOpt.SplitMinutes % 60 == 0 ? $"{RecOpt.SplitMinutes / 60} h" : $"{RecOpt.SplitMinutes} min")}" : "");
        if (from + "\n" + rest != _rwSumText)
        {
            _rwSumText = from + "\n" + rest;
            var inlines = _rwSum.Inlines ??= new InlineCollection();
            inlines.Clear();
            inlines.Add(new Run("From: "));
            var src = new Run(from) { FontWeight = FontWeight.SemiBold };
            src.SetResourceReference(TextElement.ForegroundProperty, "TextBrush");
            inlines.Add(src);
            inlines.Add(new LineBreak());
            inlines.Add(new Run(rest));
        }

        _rwLast.IsVisible = _recLastSaved != null && !on;
        if (_recLastSaved is { } r)
            _rwLastText.Text = $"Saved: {Path.GetFileName(r.File)} · {Ui2.Len(r.Seconds)} · {RecordingNames.Size(r.Size)}{(r.MarkerWords.Length > 0 ? " · " + r.MarkerWords : "")}";

        if (!on && _rwLayer.IsVisible) RecLayerClose();     // (it ended by itself while a question was open)
    }

    /// <summary>After the recording schedules changed: the Scheduler's button and the schedules window follow.</summary>
    private void RecWinRefresh()
    {
        RecSchedButtonUi();
        RecSchedListFill();
    }

    /// <summary>True when <paramref name="source"/> is (inside) a button — a check box or a toggle counts, as in WPF (ButtonBase).</summary>
    private static bool IsInButton(object? source)
    {
        for (var v = source as Visual; v != null; v = v.GetVisualParent())
            if (v is Button) return true;
        return false;
    }

    // =================================================================== the questions inside the window (BK's)

    /// <summary>A question over the window's content: the content darkened, a box in the middle.</summary>
    private void RecLayerShow(string kind, Control content, Control? focus)
    {
        if (_rwRoot == null) return;
        _rwLayer.Children.Clear();
        var scrim = new Border { Opacity = 0.78 };
        scrim.SetResourceReference(Border.BackgroundProperty, "BgBrush");
        var boxed = new Border
        {
            MaxWidth = 340, Margin = new Thickness(14), Padding = new Thickness(14), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center, Child = content,
        };
        boxed.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        boxed.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        _rwLayer.Children.Add(scrim);
        _rwLayer.Children.Add(boxed);
        _rwLayer.IsVisible = true;
        _rwLayerKind = kind;
        if (_recWin != null)
        {
            if (_recWin.WindowState == WindowState.Minimized) _recWin.WindowState = WindowState.Normal;
            _recWin.Activate();
        }
        if (focus != null) Dispatcher.UIThread.Post(() => { focus.Focus(); (focus as TextBox)?.SelectAll(); }, DispatcherPriority.Input);
    }

    private void RecLayerClose()
    {
        if (_rwRoot == null) return;
        _rwLayer.IsVisible = false;
        _rwLayer.Children.Clear();
        _rwLayerKind = "";
    }

    private static TextBlock RecLayerTitle(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, FontSize = 14, TextWrapping = TextWrapping.Wrap };

    /// <summary>"Stop and save" asks first (Settings › Recording can turn the question off); the recording goes on meanwhile.</summary>
    private void RecAskStop(bool inWindow)
    {
        if (!_rec.IsRecording) return;
        if (!RecOpt.ConfirmStop) { _ = RecFinish(); return; }
        string sub = $"{Path.GetFileName(_rec.File)} · {RecordingNames.Clock(_rec.Seconds)} recorded. It keeps recording until you choose.";
        if (!inWindow || _rwRoot == null)
        {
            int answer = Ui.Choose(this, "Stop the recording and save it?\n\n" + sub, new[] { "Stop and save", "Keep recording" }, primary: 0, defaultIndex: 1);
            if (answer == 0) _ = RecFinish();
            return;
        }
        var panel = new StackPanel();
        panel.Children.Add(RecLayerTitle("Stop the recording and save it?"));
        var note = Muted(sub);
        note.FontSize = 12;
        note.Margin = new Thickness(0, 6, 0, 0);
        panel.Children.Add(note);
        var keep = RwButton("x", "Keep recording", RecLayerClose, out _);
        var stop = RwButton("stop", "Stop and save", () => { RecLayerClose(); _ = RecFinish(); }, out var stopText);
        RecRedButton(stop, stopText);
        stop.Padding = new Thickness(14, 7, 14, 7);
        var btns = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, -8, -8) };
        btns.Children.Add(keep);
        btns.Children.Add(stop);
        panel.Children.Add(btns);
        RecLayerShow("ask", panel, keep);
    }

    /// <summary>"Stop at…": the recording stops by itself, after a length of time from now or at a time of day.</summary>
    private void RecStopAtLayer()
    {
        if (!_rec.IsRecording || _rwRoot == null) return;
        var cur = RecStopTime();
        var panel = new StackPanel();
        panel.Children.Add(RecLayerTitle("Stop the recording by itself"));

        var kindLen = new ToggleButton { Content = "After a length of time", Theme = Ui.Theme("ModeToggle"), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 10, 6, 0) };
        var kindAt = new ToggleButton { Content = "At a time of day", Theme = Ui.Theme("ModeToggle"), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 10, 0, 0) };
        var kinds = new WrapPanel();
        kinds.Children.Add(kindLen);
        kinds.Children.Add(kindAt);
        panel.Children.Add(kinds);

        var hBox = new TextBox { Width = 52, Text = "1", TextAlignment = TextAlignment.Center, FontFamily = RecClockFont, FontSize = 14, FontWeight = FontWeight.SemiBold };
        var mBox = new TextBox { Width = 52, Text = "0", TextAlignment = TextAlignment.Center, FontFamily = RecClockFont, FontSize = 14, FontWeight = FontWeight.SemiBold };
        var lenLine = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        lenLine.Children.Add(hBox); lenLine.Children.Add(Muted("  h   ")); lenLine.Children.Add(mBox); lenLine.Children.Add(Muted("  min from now"));
        var atBox = new TextBox { Width = 72, TextAlignment = TextAlignment.Center, FontFamily = RecClockFont, FontSize = 14, FontWeight = FontWeight.SemiBold };
        ToolTip.SetTip(atBox, "The time of day, for example 21:30");
        atBox.Text = (cur ?? DateTime.Now.AddHours(1).Date.AddHours(DateTime.Now.AddHours(1).Hour)).ToString("HH:mm");
        var atLine = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        atLine.Children.Add(atBox); atLine.Children.Add(Muted("  HH:MM"));
        panel.Children.Add(lenLine);
        panel.Children.Add(atLine);
        var note = Muted("");
        note.FontSize = 12;
        note.Margin = new Thickness(0, 8, 0, 0);
        panel.Children.Add(note);

        string kind = cur != null ? "at" : "len";
        DateTime? When()
        {
            if (kind == "len")
            {
                int h = int.TryParse((hBox.Text ?? "").Trim(), out var hh) ? Math.Clamp(hh, 0, 23) : 0;
                int m = int.TryParse((mBox.Text ?? "").Trim(), out var mm) ? Math.Clamp(mm, 0, 59) : 0;
                return h > 0 || m > 0 ? DateTime.Now.AddMinutes(h * 60 + m) : null;
            }
            if (ParseHm(atBox.Text) is not { } t) return null;
            var d = DateTime.Today + t;
            return d <= DateTime.Now ? d.AddDays(1) : d;        // (that time has passed today: tomorrow)
        }

        void SetIt()
        {
            if (When() is { } at) { RecLayerClose(); RecSetStopAt(at); }
        }

        var off = RwButton("undo", "Turn it off", () => { RecLayerClose(); RecSetStopAt(null); }, out _);
        off.SetResourceReference(ForegroundProperty, "ResetBrush");
        off.IsVisible = cur != null;
        var cancel = RwButton("x", "Cancel", RecLayerClose, out _);
        var set = RwButton("timer", "Set", SetIt, out var setText);
        RecRedButton(set, setText);
        set.Padding = new Thickness(14, 7, 14, 7);
        var btns = new DockPanel { Margin = new Thickness(0, 12, -8, -8), LastChildFill = false };
        DockPanel.SetDock(off, Dock.Left);
        DockPanel.SetDock(set, Dock.Right);
        DockPanel.SetDock(cancel, Dock.Right);
        btns.Children.Add(off);
        btns.Children.Add(set);
        btns.Children.Add(cancel);
        panel.Children.Add(btns);

        void Show()
        {
            kindLen.IsChecked = kind == "len";
            kindAt.IsChecked = kind == "at";
            lenLine.IsVisible = kind == "len";
            atLine.IsVisible = kind == "at";
            var at = When();
            var c = RecStopTime();
            note.Text = (at is { } a ? $"It stops and saves at {a:HH:mm}{(a.Date != DateTime.Today ? " tomorrow" : "")} — in {RecLeft(a)}."
                         : kind == "len" ? "Type how long it goes on recording from now." : "Type the time of day it stops at.")
                        + (c is { } cc ? $" Set now: {cc:HH:mm}{(_recSched?.EndAt != null && _recStopAt == null ? " (its schedule)" : "")}." : "");
            set.IsEnabled = at != null;
        }
        kindLen.Click += (_, _) => { kind = "len"; Show(); hBox.Focus(); hBox.SelectAll(); };
        kindAt.Click += (_, _) => { kind = "at"; Show(); atBox.Focus(); atBox.SelectAll(); };
        foreach (var b in new[] { hBox, mBox, atBox })
        {
            b.TextChanged += (_, _) => Show();
            b.AddHandler(KeyDownEvent, (_, e) => { if (e.Key == Key.Enter && set.IsEnabled) { e.Handled = true; SetIt(); } }, RoutingStrategies.Tunnel);
        }
        Show();
        RecLayerShow("stopat", panel, kind == "len" ? hBox : atBox);
    }

    // =================================================================== the recording schedules (their own small window)

    private Window? _recSchedWin;
    private StackPanel _rsList = null!;

    /// <summary>
    /// The recording schedules: the Recorder starts by itself at these times and stops after a number of minutes or at a time.
    /// (BK lists them in its Scheduler's window; here they open from the Scheduler tab and from Settings › Recording.)
    /// </summary>
    private void OpenRecSchedules()
    {
        if (_recSchedWin != null) { _recSchedWin.Activate(); return; }
        var root = new StackPanel { Margin = new Thickness(18, 14, 18, 16) };
        var head = new DockPanel();
        var add = Ui.Button("Add recording schedule…", (_, _) => EditRecSchedule(null), primary: true);
        ToolTip.SetTip(add, "Record at set times: the Recorder starts by itself, and stops after a number of minutes or at a time");
        DockPanel.SetDock(add, Dock.Right);
        head.Children.Add(add);
        head.Children.Add(Info.Beside(Ui.Caption("Recording schedules", topMargin: 6), "The Recorder starts and stops by itself at these times. What it records from, the format and the folder are in Settings › Recording."));
        root.Children.Add(head);
        _rsList = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        root.Children.Add(_rsList);
        var close = Ui.Button("Close", (_, _) => _recSchedWin?.Close(), minWidth: 80);
        var rack = Ui.Button("Recorders 1, 2, 3…", (_, _) => OpenRack());
        ToolTip.SetTip(rack, "Three more recorders, each with its own times, sound, format and folder. They can all record at the same time.");
        root.Children.Add(Ui.ButtonBar(rack, close));
        var win = Ui.Dialog(this, "Recording schedules", 560, 420,
                            new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root });
        CornerHelp.Attach(win, WindowHelp.RecSchedules, head);
        win.SizeToContent = SizeToContent.Height;
        win.MaxHeight = RecWorkAreaHeight() - 40;
        win.AddHandler(KeyDownEvent, (_, e) => { if (e.Key == Key.Escape) win.Close(); }, RoutingStrategies.Tunnel);
        win.Closed += (_, _) => _recSchedWin = null;
        _recSchedWin = win;
        RecSchedListFill();
        Ui.Show(win, this);
    }

    private void RecSchedListFill()
    {
        if (_recSchedWin == null) return;
        var now = DateTime.Now;
        _rsList.Children.Clear();
        if (RecOpt.Schedules.Count == 0)
            _rsList.Children.Add(Muted("None yet. With a recording schedule the Recorder starts by itself at set times — every day, on chosen days or on one date — and saves the file when its time is up."));
        foreach (var it in RecOpt.Schedules.ToList())
        {
            var next = RecordingSchedules.Next(it, now);
            string state = !it.Enabled ? "off" : _recSched?.Id == it.Id ? "recording" : next == null ? "done" : RecordingSchedules.WhenWords(next, now);
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3), Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
            ToolTip.SetTip(row, "Edit this recording schedule");
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var check = new CheckBox { IsChecked = it.Enabled, VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(check, "This recording schedule on / off");
            check.Click += (_, _) =>
            {
                if (!OpOk(OperatorArea.RecordingSchedules, "Recording schedules are locked. Type the PIN to open them.")) { check.IsChecked = it.Enabled; return; }    // (the operator lock)
                it.Enabled = check.IsChecked == true;
                RecSchedSave();
            };
            var icon = new Icon { Kind = "rec", Width = 11, Height = 11, Margin = new Thickness(4, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            icon.SetResourceReference(RadioPlayer.Controls.Icon.ForegroundProperty, "MuteOnBrush");
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = it.Name.Length > 0 ? it.Name : "Scheduled recording", FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            var sub = Muted($"Records {RecordingSchedules.TimesWords(it)} · {RecordingSchedules.DaysWords(it, now)}{(it.File == "name" ? $" · file “{it.FileName} + date and time”" : "")}");
            sub.FontSize = 11;
            text.Children.Add(sub);
            var when = new TextBlock { Text = state, FontSize = 11, Margin = new Thickness(8, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
            when.SetResourceReference(TextBlock.ForegroundProperty, state == "recording" ? "MuteOnBrush" : "MutedBrush");
            var edit = IconBtn("edit", "Edit", () => EditRecSchedule(it));
            var del = IconBtn("trash", "Delete", () =>
            {
                if (!OpOk(OperatorArea.RecordingSchedules, "Recording schedules are locked. Type the PIN to open them.")) return;
                if (!Ui.Confirm(_recSchedWin, $"Delete the recording schedule “{(it.Name.Length > 0 ? it.Name : "Scheduled recording")}”?\n\nThe recordings it made are not touched.")) return;
                RecOpt.Schedules.Remove(it);
                RecSchedSave();
            });
            AddCell(row, check, 0, 0); AddCell(row, icon, 0, 1); AddCell(row, text, 0, 2); AddCell(row, when, 0, 3);
            var tools = new StackPanel { Orientation = Orientation.Horizontal };
            tools.Children.Add(edit);
            tools.Children.Add(del);
            AddCell(row, tools, 0, 4);
            row.Opacity = it.Enabled && state != "done" ? 1 : 0.55;
            row.PointerReleased += (_, e) =>
            {
                if (e.InitialPressMouseButton == MouseButton.Left && e.Source is not CheckBox && !IsInButton(e.Source)) EditRecSchedule(it);
            };
            _rsList.Children.Add(row);
        }
    }

    /// <summary>"7:05", "07:05", "0705" or "705" as a time of day.</summary>
    private static TimeSpan? ParseHm(string? s)
    {
        s = (s ?? "").Trim().Replace('.', ':');
        if (!s.Contains(':') && s.Length is 3 or 4 && s.All(char.IsDigit)) s = s[..^2] + ":" + s[^2..];
        return TimeSpan.TryParseExact(s, new[] { @"h\:mm", @"hh\:mm" }, CultureInfo.InvariantCulture, out var t) && t < TimeSpan.FromDays(1) ? t : null;
    }

    // =================================================================== one recording schedule

    private void EditRecSchedule(RecordingSchedule? existing)
    {
        if (!OpOk(OperatorArea.RecordingSchedules, "Recording schedules are locked. Type the PIN to open them.")) return;     // (the operator lock)
        Window owner = _recSchedWin is { IsVisible: true } rs ? rs : _recWin is { IsVisible: true } w ? w : _settingsWindow is { IsVisible: true } s ? s : this;
        var it = existing == null
            ? new RecordingSchedule { Id = "", Enabled = true }
            : RecordingSchedules.Clean(existing)!;
        string today = RecordingSchedules.Ymd(DateTime.Today);
        string ui = it.Repeat == "date" && it.Date == today ? "today" : it.Repeat;
        var times = it.Times.Select(t => new RecordingTime { T = t.T, Stop = t.Stop, Minutes = t.Minutes, Until = t.Until }).ToList();
        var days = new HashSet<int>(it.Days);

        var root = new StackPanel { Margin = new Thickness(20, 16, 20, 18) };
        var nameBox = new TextBox { Text = it.Name, MaxLength = 60 };
        ToolTip.SetTip(nameBox, "For example: Murli class");
        var nameRow = Ui.Row("Name", nameBox, 90);
        root.Children.Add(nameRow);

        // file name
        root.Children.Add(Ui.Caption("File name", topMargin: 12));
        var fileAuto = new RadioButton { Content = "Automatic, with date and time", GroupName = "rsFile", Margin = new Thickness(0, 0, 16, 0), IsChecked = it.File != "name" };
        ToolTip.SetTip(fileAuto, "The usual name of a recording (Settings › Recording), with the date and the time");
        var fileOwn = new RadioButton { Content = "My own name, with date and time", GroupName = "rsFile", IsChecked = it.File == "name" };
        ToolTip.SetTip(fileOwn, "A name you type here, with the date and the time");
        var fileKinds = new StackPanel { Orientation = Orientation.Horizontal };
        fileKinds.Children.Add(fileAuto); fileKinds.Children.Add(fileOwn);
        root.Children.Add(fileKinds);
        var fileBox = new TextBox { Text = it.FileName, MaxLength = 60 };
        ToolTip.SetTip(fileBox, "For example: Murli class");
        var fileRow = Ui.Row("Starts with", fileBox, 90, bottom: 0);
        fileRow.Margin = new Thickness(0, 8, 0, 0);
        root.Children.Add(fileRow);
        var fileNote = Note("");
        root.Children.Add(fileNote);

        // times
        root.Children.Add(Ui.Caption("Times", topMargin: 12));
        var chips = new WrapPanel();
        root.Children.Add(chips);
        var startBox = new TextBox { Width = 64, Text = "07:00", TextAlignment = TextAlignment.Center };
        ToolTip.SetTip(startBox, "The time the recording starts (HH:MM)");
        var stopKind = Ui.Combo(new[] { "minutes", "time", "manual" }, "minutes", k => k switch { "minutes" => "Stop after", "time" => "Stop at", _ => "I stop it myself" });
        stopKind.Width = 140;
        stopKind.Margin = new Thickness(8, 0, 8, 0);
        var minBox = new TextBox { Width = 56, Text = "60", TextAlignment = TextAlignment.Center };
        ToolTip.SetTip(minBox, "How many minutes it records (1 to 1440)");
        var untilBox = new TextBox { Width = 64, TextAlignment = TextAlignment.Center };
        ToolTip.SetTip(untilBox, "The time the recording stops and is saved (HH:MM)");
        var minLabel = Muted(" minutes");
        var addTime = Ui.Button("Add this time");
        addTime.Margin = new Thickness(10, 0, 0, 0);
        var timeLine = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        timeLine.Children.Add(Muted("Start  "));
        foreach (var el in new Control[] { startBox, stopKind, minBox, minLabel, untilBox, addTime }) timeLine.Children.Add(el);
        root.Children.Add(timeLine);
        Info.AddTo(root, "Each time has its own stop: after a number of minutes, at a time of the clock, or not by itself. Add as many times as you need.");

        // days
        root.Children.Add(Ui.Caption("Record on", topMargin: 12));
        var repeatRow = new WrapPanel();
        var repeatButtons = new Dictionary<string, RadioButton>();
        foreach (var (k, label) in new[] { ("daily", "Every day"), ("today", "Today only"), ("date", "A date"), ("days", "Selected days") })
        {
            var rb = new RadioButton { Content = label, GroupName = "rsRepeat", Margin = new Thickness(0, 0, 16, 0), IsChecked = ui == k };
            repeatButtons[k] = rb;
            repeatRow.Children.Add(rb);
        }
        // (Avalonia tells a radio button it was checked before its group lets go of the other one: the choice is kept here)
        string sel = repeatButtons.ContainsKey(ui) ? ui : "daily";
        repeatButtons[sel].IsChecked = true;
        root.Children.Add(repeatRow);
        var datePick = new CalendarDatePicker
        {
            Width = 160, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0),
            SelectedDate = DateTime.TryParseExact(it.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dd) ? dd : DateTime.Today,
        };
        root.Children.Add(datePick);
        var dayRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var (d, label) in new[] { (1, "Mon"), (2, "Tue"), (3, "Wed"), (4, "Thu"), (5, "Fri"), (6, "Sat"), (0, "Sun") })
        {
            var tb = new ToggleButton { Content = label, IsChecked = days.Contains(d), Theme = Ui.Theme("ModeToggle"), Width = 46, Height = 30, Margin = new Thickness(0, 0, 4, 0) };
            int day = d;
            tb.Click += (_, _) => { if (tb.IsChecked == true) days.Add(day); else days.Remove(day); };
            dayRow.Children.Add(tb);
        }
        root.Children.Add(dayRow);

        var enabled = new CheckBox { Content = "This recording schedule is on", IsChecked = it.Enabled, Margin = new Thickness(0, 12, 0, 0) };
        root.Children.Add(enabled);
        Info.AddTo(root, "If a recording is already running when its time comes, that recording goes on: a marker with this schedule’s name is placed in it, and it is not stopped by the schedule. The player must be running. A time that stops by itself also starts late — if the player is started after its time, it records what is left.");
        var problem = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), IsVisible = false };
        problem.SetResourceReference(TextBlock.ForegroundProperty, "WarnBrush");
        root.Children.Add(problem);

        bool Problem(string? msg)
        {
            problem.Text = msg ?? "";
            problem.IsVisible = !string.IsNullOrEmpty(msg);
            return msg == null;
        }

        // the time in the boxes, as an entry — or the reason it can't be one
        (RecordingTime? Entry, string? Error) TimeEntry()
        {
            if (ParseHm(startBox.Text) is not { } start) return (null, "Choose the time the recording starts (HH:MM).");
            string t = $"{start.Hours:00}:{start.Minutes:00}";
            string stop = Ui.Picked<string>(stopKind) ?? "minutes";
            if (stop == "minutes")
            {
                if (!int.TryParse((minBox.Text ?? "").Trim(), out int n) || n < 1 || n > 1440) return (null, "Minutes: a number from 1 to 1440 (24 hours).");
                return (new RecordingTime { T = t, Stop = "minutes", Minutes = n }, null);
            }
            if (stop == "time")
            {
                if (ParseHm(untilBox.Text) is not { } u) return (null, "Choose the time the recording stops (HH:MM).");
                string us = $"{u.Hours:00}:{u.Minutes:00}";
                if (us == t) return (null, "The stop time is the same as the start.");
                return (new RecordingTime { T = t, Stop = "time", Until = us, Minutes = 60 }, null);
            }
            return (new RecordingTime { T = t, Stop = "manual", Minutes = 60 }, null);
        }

        void Render()
        {
            chips.Children.Clear();
            if (times.Count == 0) chips.Children.Add(Muted("No time yet — choose the start and the stop below and press “Add this time”."));
            foreach (var e in times.OrderBy(x => x.T, StringComparer.Ordinal))
            {
                var chip = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 3, 4, 3), Margin = new Thickness(0, 0, 6, 6), BorderThickness = new Thickness(1) };
                chip.SetResourceReference(Border.BackgroundProperty, "Panel2Brush");
                chip.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                sp.Children.Add(new TextBlock { Text = $"{e.T} · {RecordingSchedules.StopWords(e)}", VerticalAlignment = VerticalAlignment.Center });
                var entry = e;
                var x = IconBtn("x", "Take this time out", () => { times.Remove(entry); Render(); });
                x.Width = 22; x.Height = 22;
                sp.Children.Add(x);
                chip.Child = sp;
                chips.Children.Add(chip);
            }
            fileRow.IsVisible = fileOwn.IsChecked == true;
            var example = DateTime.Today + (ParseHm(times.FirstOrDefault()?.T ?? startBox.Text) ?? TimeSpan.FromHours(7));
            string own = RecordingNames.CleanPart(fileBox.Text ?? "", 60);
            fileNote.Text = fileOwn.IsChecked == true && own.Length == 0 ? "Type the start of the name: the date and the time follow it."
                : $"For example: “{RecordingNames.FileName(fileOwn.IsChecked == true ? own : RecOpt.Prefix, example)}.{RecOpt.Format}”"
                  + (fileOwn.IsChecked == true ? "" : " — the usual name of a recording; its start can be changed in Settings › Recording.");
            string stop = Ui.Picked<string>(stopKind) ?? "minutes";
            minBox.IsVisible = minLabel.IsVisible = stop == "minutes";
            untilBox.IsVisible = stop == "time";
            datePick.IsVisible = sel == "date";
            dayRow.IsVisible = sel == "days";
        }

        string startAdded = (startBox.Text ?? "");          // (another start in the box than this one is still to be added)
        addTime.Click += (_, _) =>
        {
            var (e, err) = TimeEntry();
            if (e == null) { Problem(err); return; }
            Problem(null);
            times.RemoveAll(x => x.T == e.T);
            times.Add(e);
            startAdded = (startBox.Text ?? "");
            Render();
        };
        stopKind.SelectionChanged += (_, _) => Render();
        startBox.TextChanged += (_, _) => Render();
        fileBox.TextChanged += (_, _) => { Problem(null); Render(); };
        fileAuto.IsCheckedChanged += (_, _) => Render();
        fileOwn.IsCheckedChanged += (_, _) =>
        {
            if (fileOwn.IsChecked != true) { Render(); return; }
            if ((fileBox.Text ?? "").Trim().Length == 0) fileBox.Text = RecordingNames.CleanPart(nameBox.Text ?? "", 60);      // (the schedule's own name, to start from)
            Render();
            fileBox.Focus();
            fileBox.SelectAll();
        };
        foreach (var kv in repeatButtons)
            kv.Value.IsCheckedChanged += (_, _) =>
            {
                if (kv.Value.IsChecked != true) return;
                sel = kv.Key;
                if (kv.Key == "days" && days.Count == 0)
                {
                    foreach (var d in Enumerable.Range(0, 7)) days.Add(d);
                    foreach (var tb in dayRow.Children.OfType<ToggleButton>()) tb.IsChecked = true;
                }
                Render();
            };

        Window? dlg = null;
        var save = Ui.Button("Save", (_, _) =>
        {
            if (times.Count == 0 || ((startBox.Text ?? "").Trim().Length > 0 && (startBox.Text ?? "") != startAdded))      // (a time chosen but not added yet: it is taken)
            {
                var (e, err) = TimeEntry();
                if (e == null) { Problem(err); return; }
                times.RemoveAll(x => x.T == e.T);
                times.Add(e);
                startAdded = (startBox.Text ?? "");
                Render();
            }
            if (fileOwn.IsChecked == true && RecordingNames.CleanPart(fileBox.Text ?? "", 60).Length == 0) { fileBox.Focus(); Problem("File name: type the name the file starts with (or choose “Automatic”)."); return; }
            if (sel == "date" && datePick.SelectedDate == null) { Problem("Choose the date."); return; }
            if (sel == "days" && days.Count == 0) { Problem("Choose at least one day."); return; }
            var clean = RecordingSchedules.Clean(new RecordingSchedule
            {
                Id = it.Id,
                Name = nameBox.Text ?? "",
                File = fileOwn.IsChecked == true ? "name" : "auto",
                FileName = fileBox.Text ?? "",
                Times = times,
                Repeat = sel == "today" ? "date" : sel,
                Date = sel == "today" ? today : sel == "date" ? RecordingSchedules.Ymd(datePick.SelectedDate!.Value) : "",
                Days = days.ToList(),
                Enabled = enabled.IsChecked == true,
            })!;
            int i = RecOpt.Schedules.FindIndex(x => x.Id == clean.Id);
            if (i >= 0) RecOpt.Schedules[i] = clean; else RecOpt.Schedules.Add(clean);
            RecSchedSave();
            SetStatus($"Recording schedule “{(clean.Name.Length > 0 ? clean.Name : "Scheduled recording")}” saved"
                      + (RecordingSchedules.Next(clean, DateTime.Now) is { } n ? $" — next: {RecordingSchedules.WhenWords(n, DateTime.Now)}" : ""));
            dlg!.Close(true);
        }, primary: true, minWidth: 90);
        var cancel = Ui.Button("Cancel", (_, _) => dlg!.Close(false), minWidth: 90);
        root.Children.Add(Ui.ButtonBar(cancel, save));

        Render();
        dlg = Ui.Dialog(owner, existing == null ? "New recording schedule" : "Edit recording schedule", 600, 700,
                        new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root });
        CornerHelp.Attach(dlg, WindowHelp.RecSchedule, nameRow);
        dlg.SizeToContent = SizeToContent.Height;
        dlg.MaxHeight = RecWorkAreaHeight() - 40;
        dlg.Tag = OpLockedTag;                  // (the operator lock stays open while it is up)
        dlg.AddHandler(KeyDownEvent, (_, e) => { if (e.Key == Key.Escape) dlg.Close(false); }, RoutingStrategies.Tunnel);
        dlg.Opened += (_, _) => Dispatcher.UIThread.Post(() => nameBox.Focus(), DispatcherPriority.Input);
        Ui.ShowDialog(dlg, owner);
    }

    // =================================================================== little builders

    private static void AddCell(Grid g, Control el, int row, int col)
    {
        Grid.SetRow(el, row);
        Grid.SetColumn(el, col);
        g.Children.Add(el);
    }

    private static TextBlock Muted(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        return t;
    }

    private static TextBlock Note(string text)
    {
        var t = Muted(text);
        t.FontSize = 12;
        t.Margin = new Thickness(0, 4, 0, 0);
        return t;
    }

    private static Border Boxed(Control child, string brush)
    {
        var b = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 10, 8), Child = child };
        b.SetResourceReference(Border.BackgroundProperty, brush);
        return b;
    }

    private static Button RwButton(string icon, string text, Action click, out TextBlock label)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new Icon { Kind = icon, Width = 15, Height = 15, VerticalAlignment = VerticalAlignment.Center });
        label = new TextBlock { Text = text, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(label);
        var b = new Button { Content = sp, Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 8) };
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>A button of the saved-file box: as wide as its share of the row (its words end in "…" in a narrow window).</summary>
    private static Button SavedBtn(string text, string tip, Action click)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis },
            Theme = Ui.Theme("SmallButton"), Padding = new Thickness(6, 5, 6, 5),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        ToolTip.SetTip(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    private static Button IconBtn(string icon, string tip, Action click)
    {
        var b = new Button { Theme = Ui.Theme("BkIcon"), Width = 28, Height = 28, Content = new Icon { Kind = icon, Width = 14, Height = 14 } };
        ToolTip.SetTip(b, tip);
        b.Click += (_, e) => { click(); e.Handled = true; };
        return b;
    }
}
