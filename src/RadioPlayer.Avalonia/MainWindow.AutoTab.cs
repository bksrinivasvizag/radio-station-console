using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using RadioPlayer.Controls;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// The Auto program as a tab of box 1 or box 2 (the ⋯ menu of a box, or Settings › Layout). Its window stays as it is, and the
/// Auto program button opens that window: while it is open the tab says so, and when it closes the tab shows the Auto program again.
/// The operator lock covers the tab until the PIN is typed.
/// </summary>
public partial class MainWindow
{
    private AutoProgramView? _autoView;             // the one in the tab; made when the tab is opened the first time
    private int _autoPage;
    private Grid _autoTab = null!;
    private Border _autoTabHolder = null!;
    private StackPanel _autoTabCorner = null!, _autoTabNote = null!;
    private TextBlock _autoTabWords = null!;
    private Button _autoTabFirst = null!, _autoTabBack = null!;
    private bool _autoTabLocked, _autoTabShown;

    private TabPage MakeAutoTab()
    {
        _autoTab = new Grid { Margin = new Thickness(4, 2, 4, 0) };
        _autoTabHolder = new Border();
        // work in the tab keeps the operator lock open; a tab that only stands there does not
        void Used(object? sender, RoutedEventArgs e) => _opLock.KeepOpen(DateTime.Now);
        _autoTabHolder.AddHandler(InputElement.PointerPressedEvent, Used, RoutingStrategies.Tunnel, true);
        _autoTabHolder.AddHandler(InputElement.PointerWheelChangedEvent, Used, RoutingStrategies.Tunnel, true);
        _autoTabHolder.AddHandler(InputElement.KeyDownEvent, Used, RoutingStrategies.Tunnel, true);
        _autoTab.Children.Add(_autoTabHolder);

        var icon = new Controls.Icon { Kind = "reveal", Width = 15, Height = 15, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(Controls.Icon.ForegroundProperty, "MutedBrush");
        var pop = new Button { Content = icon, Theme = Ui.Theme("BkIcon"), Width = 26, Height = 26, Focusable = false };
        ToolTip.SetTip(pop, "Open it in its big window (closing that window brings it back to this tab)");
        pop.Click += (_, _) => AutoTabToWindow();
        _autoTabCorner = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 2, 0) };
        _autoTabCorner.Children.Add(pop);
        _autoTabCorner.Children.Add(CornerHelp.For("Auto program", WindowHelp.AutoProgram));
        _autoTab.Children.Add(_autoTabCorner);

        _autoTabNote = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(12) };
        _autoTabWords = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        _autoTabWords.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        _autoTabNote.Children.Add(_autoTabWords);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
        _autoTabFirst = Ui.Button("", (_, _) =>
        {
            if (_autoWindow != null) AutoProgram_Click(this, new RoutedEventArgs());
            else if (OpOk(OperatorArea.AutoProgram, "Auto program is locked. Type the PIN to open it.")) AutoTabUi();
        });
        _autoTabBack = Ui.Button("Bring it back here", (_, _) => _autoWindow?.Close());
        ToolTip.SetTip(_autoTabBack, "Close its window and show the Auto program in this tab");
        buttons.Children.Add(_autoTabFirst);
        buttons.Children.Add(_autoTabBack);
        _autoTabNote.Children.Add(buttons);
        _autoTab.Children.Add(_autoTabNote);

        // WPF's IsVisibleChanged (which also follows the boxes and the parking place): the tab's own visibility and its place
        _autoTab.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) AutoTabCheck(); };
        _autoTab.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(AutoTabCheck);
        _autoTab.DetachedFromVisualTree += (_, _) => AutoTabCheck();
        return new TabPage("autoprogram", "Auto program", _autoTab);
    }

    /// <summary>The Auto program's tab is on screen: shown in its box (not parked), in a window.</summary>
    private bool AutoTabVisible() => _autoTab != null && _autoTab.IsEffectivelyVisible && TopLevel.GetTopLevel(_autoTab) != null;

    /// <summary>The tab came on screen (it opens at once, then it is filled) or went away since the last look.</summary>
    private void AutoTabCheck()
    {
        bool shown = AutoTabVisible();
        if (shown == _autoTabShown) return;
        _autoTabShown = shown;
        if (shown) Dispatcher.UIThread.Post(() => { AutoTabUi(); _autoView?.ShownAgain(); }, DispatcherPriority.Background);
        else _autoView?.SaveNow();
    }

    /// <summary>The tab shows the Auto program; or that it is open in its window; or, while the operator lock is closed, the way to the PIN.</summary>
    private void AutoTabUi()
    {
        bool away = _autoWindow != null;
        _autoTabLocked = _opLock.Blocks(OperatorArea.AutoProgram, DateTime.Now);
        bool note = away || _autoTabLocked;
        _autoTabNote.IsVisible = note;
        _autoTabHolder.IsVisible = _autoTabCorner.IsVisible = !note;
        _autoTabWords.Text = away ? "The Auto program is open in its own window." : "Auto program is locked.";
        _autoTabFirst.Content = away ? "Show the window" : "Unlock…";
        _autoTabBack.IsVisible = away && !_autoTabLocked;
        if (note || _autoView != null || !AutoTabVisible() || _shuttingDown) return;
        _autoView = MakeAutoView(inTab: true);
        _autoView.Page = _autoPage;
        _autoTabHolder.Child = _autoView;
    }

    /// <summary>From the tab into the window, on the same page.</summary>
    private void AutoTabToWindow()
    {
        int page = _autoView?.Page ?? 0;
        AutoProgram_Click(this, new RoutedEventArgs());
        if (_autoWindow != null) _autoWindow.Page = page;
    }

    /// <summary>The window opens: what is in the tab is saved and let go.</summary>
    private void AutoTabDrop()
    {
        if (_autoView is not { } view) return;
        view.SaveNow();
        _autoPage = view.Page;
        _vis.Visibility.Changed -= view.ShowHideChanged;
        _autoTabHolder.Child = null;
        _autoView = null;
    }

    /// <summary>Midnight passed, or AUTO made a day log: the tab follows.</summary>
    private void AutoTabFollow()
    {
        if (AutoTabVisible() && !_autoTabLocked) _autoView?.Follow();
    }

    /// <summary>The operator lock closed or opened: the tab is covered, or shown again.</summary>
    private void AutoTabLock()
    {
        if (_opLock.Blocks(OperatorArea.AutoProgram, DateTime.Now) != _autoTabLocked) AutoTabUi();
    }

    /// <summary>A question or a list that the tab opened is on screen (the lock stays open for it).</summary>
    private bool AutoTabAsks => _autoView != null && AutoTabVisible() && OpenWindows.Any(w => w.IsDialog);
}
