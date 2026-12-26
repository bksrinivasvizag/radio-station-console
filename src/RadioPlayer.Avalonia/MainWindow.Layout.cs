using RadioPlayer.Core.Models;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RadioPlayer.Controls;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// The three boxes of the main window. Box 1 and box 2 hold tabs; the player box holds the on-air playlist and the
/// player buttons. Boxes can be swapped (drag the handle, or the ⋯ menu), made wider or narrower (drag the gap between
/// two boxes), and tabs can be moved between box 1 and box 2 (drag a tab, or the ⋯ menu). All of it is saved in the settings.
/// The tab pages are made once in MainWindow.axaml and only moved between the boxes and the hidden parking grid
/// (a control has one parent: it is taken out of the old one before it goes into the new one).
/// </summary>
public partial class MainWindow
{
    private const string TabFormat = "RadioPlayer.LayoutTab";
    private const string BoxFormat = "RadioPlayer.LayoutBox";
    /// <summary>What a dragged tab or box carries (its id), known only to this app.</summary>
    private static readonly DataFormat<string> TabData = DataFormat.CreateStringApplicationFormat(TabFormat);
    private static readonly DataFormat<string> BoxData = DataFormat.CreateStringApplicationFormat(BoxFormat);
    private const double SideMin = 12, SideMax = 55, PlayerMin = 30;
    /// <summary>How far the pointer moves with the button down before a press becomes a drag (WPF: the system's drag distance).</summary>
    private const double LayoutDragDistance = 4;

    private sealed record TabPage(string Id, string Name, Control Panel);

    private static readonly string[] AllTabIds = { "playlist", "jingles", "scheduler", "ads", "autoprogram", "timeline", "log", "library", "favourites", "recent", "most", "youtube", "recorder" };
    /// <summary>
    /// New tabs that start hidden (the ⋯ menu of a box, or Settings › Layout, shows them): the playlist starts in the player
    /// box, the Recorder in its own window.
    /// </summary>
    private static readonly string[] HiddenAtFirst = { "playlist", "recorder", "autoprogram" };
    /// <summary>The tabs there were before the settings remembered which tabs they knew (a tab missing from both boxes was hidden on purpose).</summary>
    private static readonly string[] FirstTabIds = { "jingles", "scheduler", "timeline", "log", "library", "youtube" };
    private static readonly string[] DefaultOrder = { "box1", "player", "box2" };
    private static readonly string[] DefaultBox1 = { "jingles", "scheduler", "ads", "timeline", "log" };
    private static readonly string[] DefaultBox2 = { "library", "favourites", "recent", "most", "youtube" };

    /// <summary>Parts of the player box that the ⋯ menu can show or hide (they are ordinary show/hide options).</summary>
    private static readonly (string Group, string Label, string Text)[] PlayerParts =
    {
        ("Player", "Album art", "Album art"),
        ("Levels", "Level meters", "Level meters"),
        ("Player", "Time counters", "Time counters"),
        ("Player", "Next-hour strip", "Next-hour strip"),
        ("Player", "Sound output", "Sound output"),
        ("Player", "Pre-listen sound card", "Pre-listen sound card"),
        ("Player", "Speed", "Speed"),
        ("Player", "Sleep timer", "Sleep timer"),
    };

    private Dictionary<string, TabPage> _pages = null!;
    private Point _layoutDragStart;
    private string? _pressedTab;        // a tab was pressed; it becomes a drag once the mouse moves far enough
    private string? _pressedBox;        // a box handle was pressed
    private bool _layoutSettingsQueued;
    private SettingsWindow? _settingsWindow;

    private Border[] Boxes => new[] { Box1, PlayerBox, Box2 };

    private void InitLayout()
    {
        _pages = new[]
        {
            new TabPage("jingles", "Jingles", JinglesPanel),
            new TabPage("scheduler", "Scheduler", SchedulerPanel),
            new TabPage("ads", "Ads", AdsPanel),
            new TabPage("timeline", "Timeline", TimelinePanel),
            new TabPage("log", "Log", LogPanel),
            new TabPage("library", "Library", LibraryPanel),
            new TabPage("youtube", "YouTube", YouTubePanel),
        }.Prepend(MakePlaylistTab()).Concat(MakeCollectionTabs()).Append(MakeRecorderTab()).Append(MakeAutoTab()).ToDictionary(p => p.Id);

        foreach (var (grip, id) in new[] { (Box1Grip, "box1"), (PlayerGrip, "player"), (Box2Grip, "box2") })
        {
            grip.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
                _pressedBox = id; _pressedTab = null; _layoutDragStart = e.GetPosition(this); e.Handled = true;
            };
            grip.PointerMoved += (_, e) => LayoutDragMove(grip, e);
            grip.PointerReleased += (_, _) => _pressedBox = null;
            grip.PointerEntered += (_, _) => grip.SetResourceReference(Border.BackgroundProperty, "HoverBrush");
            grip.PointerExited += (_, _) => grip.Background = Brushes.Transparent;
        }
        foreach (var box in Boxes)
        {
            box.AddHandler(DragDrop.DragEnterEvent, Box_DragOver);
            box.AddHandler(DragDrop.DragOverEvent, Box_DragOver);
            box.AddHandler(DragDrop.DragLeaveEvent, Box_DragLeave);
            box.AddHandler(DragDrop.DropEvent, Box_Drop);
        }
        // (the gaps between the boxes are GridSplitters: drag to resize; the widths are kept when the drag ends — also when the
        // splitter itself marks the end of its drag as handled)
        foreach (var split in new[] { Split1, Split2 })
            split.AddHandler(Thumb.DragCompletedEvent, (_, _) => SaveBoxWidths(), RoutingStrategies.Bubble, handledEventsToo: true);
        _vis.Visibility.Changed += QueueLayoutSettingsRefresh;
        InitSettingsFind();

        NormalizeLayout();
        ApplyLayout();
        ShowSettingsPage("station");
    }

    // =================================================================== names and lookups

    private static string BoxName(string box) => box switch { "box1" => "Box 1", "box2" => "Box 2", _ => "the player" };
    private Border BoxElement(string box) => box switch { "box1" => Box1, "box2" => Box2, _ => PlayerBox };
    private string BoxIdOf(object? element) => ReferenceEquals(element, Box1) ? "box1" : ReferenceEquals(element, Box2) ? "box2" : "player";
    private List<string> TabsOf(string box) => box == "box1" ? _settings.Box1Tabs : _settings.Box2Tabs;
    private string? ActiveOf(string box) => box == "box1" ? _settings.Box1Active : _settings.Box2Active;
    private string? BoxOfTab(string tab) => _settings.Box1Tabs.Contains(tab) ? "box1" : _settings.Box2Tabs.Contains(tab) ? "box2" : null;

    private void SetActive(string box, string? tab)
    {
        if (box == "box1") _settings.Box1Active = tab;
        else _settings.Box2Active = tab;
    }

    private string? VisKey(string group, string label)
        => _vis.Entries.FirstOrDefault(e => e.Group == group && e.Label == label)?.Key;

    // =================================================================== applying the saved layout

    /// <summary>Repairs a layout read from an old or hand-edited settings file, so the rest of the code can trust it.</summary>
    private void NormalizeLayout()
    {
        var s = _settings;
        if (s.LayoutOrder is not { Count: 3 } || !DefaultOrder.All(s.LayoutOrder.Contains))
            s.LayoutOrder = DefaultOrder.ToList();

        var seen = new HashSet<string>();
        List<string> Clean(List<string>? list) => (list ?? new()).Where(id => _pages.ContainsKey(id) && seen.Add(id)).ToList();
        s.Box1Tabs = Clean(s.Box1Tabs);
        s.Box2Tabs = Clean(s.Box2Tabs);

        // a tab that is new in this version shows up (in box 2, after the Library; the ads beside the Scheduler); a tab the user hid stays hidden
        var known = s.KnownTabs is { Count: > 0 } ? s.KnownTabs : FirstTabIds.ToList();
        foreach (var id in AllTabIds.Where(id => !HiddenAtFirst.Contains(id) && !known.Contains(id) && !s.Box1Tabs.Contains(id) && !s.Box2Tabs.Contains(id)))
        {
            if (id == "ads" && (s.Box1Tabs.Contains("scheduler") ? s.Box1Tabs : s.Box2Tabs.Contains("scheduler") ? s.Box2Tabs : null) is { } beside)
            {
                beside.Insert(beside.IndexOf("scheduler") + 1, id);
                continue;
            }
            int at = s.Box2Tabs.IndexOf("youtube");
            if (at < 0) at = s.Box2Tabs.Count;
            s.Box2Tabs.Insert(at, id);
        }
        s.KnownTabs = AllTabIds.ToList();
        if (s.Box1Active == null || !s.Box1Tabs.Contains(s.Box1Active)) s.Box1Active = s.Box1Tabs.FirstOrDefault();
        if (s.Box2Active == null || !s.Box2Tabs.Contains(s.Box2Active)) s.Box2Active = s.Box2Tabs.FirstOrDefault();

        static double Fix(double v, double fallback) => double.IsFinite(v) ? Math.Clamp(v, SideMin, SideMax) : fallback;
        s.Box1Width = Fix(s.Box1Width, 24);
        s.Box2Width = Fix(s.Box2Width, 30);
        if (s.Box1Width + s.Box2Width > 100 - PlayerMin) s.Box2Width = Math.Max(SideMin, 100 - PlayerMin - s.Box1Width);
    }

    private void ApplyLayout()
    {
        ApplyColumns();
        bool locked = LayoutFrozen;
        foreach (var grip in new[] { Box1Grip, PlayerGrip, Box2Grip }) grip.IsVisible = !locked;
        BuildStrip("box1");
        BuildStrip("box2");
        PlacePages();
        QueueLayoutSettingsRefresh();
    }

    /// <summary>Puts each box in its column with its width. The player takes what the two tab boxes leave.</summary>
    private void ApplyColumns()
    {
        var s = _settings;
        for (int i = 0; i < 3; i++)
        {
            var id = s.LayoutOrder[i];
            var column = BoxRow.ColumnDefinitions[i * 2];
            Grid.SetColumn(BoxElement(id), i * 2);
            double width = id switch { "box1" => s.Box1Width, "box2" => s.Box2Width, _ => 100 - s.Box1Width - s.Box2Width };
            column.Width = new GridLength(width, GridUnitType.Star);
            column.MinWidth = id == "player" ? 520 : 230;
        }
        bool locked = LayoutFrozen;
        Split1.IsEnabled = Split2.IsEnabled = !locked;
        string tip = !locked ? "Drag to make the boxes wider or narrower"
                   : LayoutFrozenByOperator ? "The layout is locked by the operator lock (the padlock in the top bar)"
                   : "The layout is locked (⋯ menu, Unlock)";
        ToolTip.SetTip(Split1, tip);
        ToolTip.SetTip(Split2, tip);
        Split1Line.Opacity = Split2Line.Opacity = locked ? 0.3 : 1;
        UpdateStripColumns();
    }

    private void SaveBoxWidths()
    {
        double total = 0;
        var widths = new double[3];
        for (int i = 0; i < 3; i++) { widths[i] = BoxRow.ColumnDefinitions[i * 2].ActualWidth; total += widths[i]; }
        if (total <= 0) return;
        for (int i = 0; i < 3; i++)
        {
            double pct = Math.Round(widths[i] / total * 100, 1);
            if (_settings.LayoutOrder[i] == "box1") _settings.Box1Width = pct;
            else if (_settings.LayoutOrder[i] == "box2") _settings.Box2Width = pct;
        }
        NormalizeLayout();
        ApplyColumns();
        _settings.Save();
        QueueLayoutSettingsRefresh();
    }

    /// <summary>The tab buttons at the top of box 1 or box 2.</summary>
    private void BuildStrip(string box)
    {
        var strip = box == "box1" ? Box1Strip : Box2Strip;
        strip.Children.Clear();
        var theme = Ui.Theme("BoxTab");
        foreach (var id in TabsOf(box))
        {
            var button = new Button
            {
                Content = _pages[id].Name,
                Theme = theme,
                Tag = id == ActiveOf(box) ? "active" : "",
            };
            ToolTip.SetTip(button, LayoutFrozen
                ? "Right-click: move it left or right"
                : "Drag sideways to change the order, or into the other box to move it there. Right-click: move it left or right");
            var tab = id;
            button.Click += (_, _) => OpenTab(box, tab);
            button.ContextRequested += (_, e) => { e.Handled = true; ShowTabMenu(box, tab, button); };
            // (tunnelling, as WPF's Preview events: the button takes the press for itself)
            button.AddHandler(PointerPressedEvent, (_, e) =>
            {
                if (!e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) return;
                _pressedTab = tab; _pressedBox = null; _layoutDragStart = e.GetPosition(this);
            }, RoutingStrategies.Tunnel);
            button.AddHandler(PointerMovedEvent, (_, e) => LayoutDragMove(button, e), RoutingStrategies.Tunnel);
            button.AddHandler(PointerReleasedEvent, (_, _) => _pressedTab = null, RoutingStrategies.Tunnel);
            strip.Children.Add(button);
        }
        (box == "box1" ? Box1Empty : Box2Empty).IsVisible = TabsOf(box).Count == 0;
    }

    private void OpenTab(string box, string tab)
    {
        if (ActiveOf(box) == tab) return;
        SetActive(box, tab);
        foreach (var b in (box == "box1" ? Box1Strip : Box2Strip).Children.OfType<Button>())
            b.Tag = Equals(b.Content, _pages[tab].Name) ? "active" : "";
        PlacePages();
        _settings.Save();
    }

    /// <summary>Moves every tab page into its box (the open one visible) or back into the hidden parking grid.</summary>
    private void PlacePages()
    {
        foreach (var page in _pages.Values)
        {
            var box = BoxOfTab(page.Id);
            Panel target = box == "box1" ? Box1Content : box == "box2" ? Box2Content : Parking;
            if (!ReferenceEquals(page.Panel.Parent, target))
            {
                (page.Panel.Parent as Panel)?.Children.Remove(page.Panel);
                target.Children.Add(page.Panel);
            }
            page.Panel.IsVisible = box != null && ActiveOf(box) == page.Id;
        }
        PlacePlaylist();
    }

    // =================================================================== changes

    /// <summary>Moves a tab into a box and opens it there; a null box hides the tab.</summary>
    private void MoveTab(string tab, string? target)
    {
        foreach (var box in new[] { "box1", "box2" })
        {
            if (box == target) continue;
            var list = TabsOf(box);
            if (list.Remove(tab) && ActiveOf(box) == tab) SetActive(box, list.FirstOrDefault());
        }
        if (target != null)
        {
            if (!TabsOf(target).Contains(tab)) TabsOf(target).Add(tab);
            SetActive(target, tab);
        }
        _settings.Save();
        ApplyLayout();
        SetStatus(tab == "playlist"
            ? target == null ? "The on-air playlist is back in the player box." : $"The on-air playlist is now in {BoxName(target)}."
            : target == null ? $"The {_pages[tab].Name} tab is hidden. The ⋯ menu of a box shows it again." : $"{_pages[tab].Name} is now in {BoxName(target)}.");
    }

    private void SwapBoxes(string a, string b)
    {
        var order = _settings.LayoutOrder;
        int i = order.IndexOf(a), j = order.IndexOf(b);
        if (i < 0 || j < 0 || i == j) return;
        (order[i], order[j]) = (order[j], order[i]);
        _settings.Save();
        ApplyLayout();
    }

    private void MoveBox(string box, int delta)
    {
        int i = _settings.LayoutOrder.IndexOf(box), j = i + delta;
        if (i < 0 || j < 0 || j > 2) return;
        SwapBoxes(box, _settings.LayoutOrder[j]);
    }

    private void SetLayoutLocked(bool locked)
    {
        _settings.LayoutLocked = locked;
        _settings.Save();
        ApplyLayout();
        SetStatus(locked ? "The layout is locked: boxes and tabs cannot be dragged or resized." : "The layout is unlocked.");
    }

    private void ResetLayout()
    {
        if (!Ui.Confirm(this, "Put the boxes, tabs and widths back the way they were at first?")) return;
        _settings.LayoutOrder = DefaultOrder.ToList();
        _settings.Box1Tabs = DefaultBox1.ToList();
        _settings.Box2Tabs = DefaultBox2.ToList();
        _settings.Box1Active = DefaultBox1[0];
        _settings.Box2Active = DefaultBox2[0];
        _settings.Box1Width = 24;
        _settings.Box2Width = 30;
        _settings.TopStripSizes = new();
        _settings.TopStripHeight = DefaultStripHeight;
        _settings.StationLogoSize = LogoSize.Automatic;
        _settings.MetersPlace = _settings.VolumePlace = PlaceSide;
        _settings.Save();
        ApplyLayout();
        UpdateStripColumns();
        ShowLevelPlaces();
        SetStatus("The layout is back to the start.");
    }

    // =================================================================== dragging tabs and boxes

    private async void LayoutDragMove(Control source, PointerEventArgs e)
    {
        if (_pressedTab == null && _pressedBox == null) return;
        if (!e.GetCurrentPoint(source).Properties.IsLeftButtonPressed || LayoutFrozen) { _pressedTab = _pressedBox = null; return; }
        var d = e.GetPosition(this) - _layoutDragStart;
        if (Math.Abs(d.X) < LayoutDragDistance && Math.Abs(d.Y) < LayoutDragDistance) return;

        var data = new DataTransfer();
        data.Add(_pressedTab != null ? DataTransferItem.Create(TabData, _pressedTab) : DataTransferItem.Create(BoxData, _pressedBox!));
        _pressedTab = _pressedBox = null;
        e.Pointer.Capture(null);                 // a pressed tab button holds the mouse; let it go so it does not click afterwards
        foreach (var box in Boxes) DragDrop.SetAllowDrop(box, true);    // the boxes take drops only while a tab or a box is dragged
        try { await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Move); }
        catch { /* (a drag the system refused: nothing moves) */ }
        finally
        {
            foreach (var box in Boxes) box.ClearValue(DragDrop.AllowDropProperty);
            ShowDropHint(null, null);
        }
    }

    private void Box_DragOver(object? sender, DragEventArgs e)
    {
        var target = BoxIdOf(sender);
        string? message = null;
        Rect? line = null;
        if (e.DataTransfer.TryGetValue(TabData) is { } tab)
        {
            if (target == "player") { if (tab == "playlist") message = "Drop to put the on-air playlist back in the player box"; }
            else if (StripSlot(target, e) is { } slot)
            {
                // over the row of tabs: a place in it (left to right)
                message = TabSlotWords(tab, target, slot.Index, out _);
                if (message != null) line = slot.Line;
            }
            else if (target != BoxOfTab(tab)) message = $"Drop to move “{_pages[tab].Name}” into {BoxName(target)}";
        }
        else if (e.DataTransfer.TryGetValue(BoxData) is { } box)
        {
            if (box != target) message = $"Drop to swap {BoxName(box)} and {BoxName(target)}";
        }
        else return;        // files or songs: the control under the mouse decides

        e.DragEffects = message != null ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
        ShowDropHint(message != null ? target : null, message);
        ShowTabLine(line != null ? target : null, line ?? default);
    }

    private void Box_DragLeave(object? sender, DragEventArgs e)
    {
        if (sender is not Control element) return;
        var p = e.GetPosition(element);
        if (p.X <= 0 || p.Y <= 0 || p.X >= element.Bounds.Width || p.Y >= element.Bounds.Height) ShowDropHint(null, null);
    }

    private void Box_Drop(object? sender, DragEventArgs e)
    {
        var target = BoxIdOf(sender);
        ShowDropHint(null, null);
        if (e.DataTransfer.TryGetValue(TabData) is { } tab)
        {
            e.Handled = true;
            if (target == "player") { if (tab == "playlist" && BoxOfTab(tab) != null) MoveTab(tab, null); }
            else if (StripSlot(target, e) is { } slot)
            {
                if (TabSlotWords(tab, target, slot.Index, out int index) != null) PlaceTab(tab, target, index);
            }
            else if (target != BoxOfTab(tab)) MoveTab(tab, target);
        }
        else if (e.DataTransfer.TryGetValue(BoxData) is { } box)
        {
            e.Handled = true;
            if (box != target) SwapBoxes(box, target);
        }
    }

    private void ShowDropHint(string? box, string? message)
    {
        if (box == null) ShowTabLine(null, default);
        foreach (var (id, overlay, text) in new[] { ("box1", Box1Drop, Box1DropText), ("player", PlayerDrop, PlayerDropText), ("box2", Box2Drop, Box2DropText) })
        {
            overlay.IsVisible = id == box;
            if (id == box) text.Text = message;
        }
    }

    // =================================================================== the ⋯ menu of a box

    private void BoxMenu_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string box) return;
        // the operator lock: the player box's menu shows and hides its parts (Settings › Show / hide); the others move tabs and boxes
        if (box == "player" ? !OpOk(OperatorArea.Settings, "Show / hide and the layout are locked. Type the PIN to open them.")
                            : !OpOk(OperatorArea.Layout, "The layout is locked. Type the PIN to open it.")) return;
        var menu = new ContextMenu { Placement = PlacementMode.Bottom };

        if (box == "player")
        {
            // every button and part of the player box, by group (the same ticks as Settings › Show / hide)
            var seen = new HashSet<string>();
            string? lastGroup = null;
            foreach (var entry in _vis.Entries)
            {
                if (!(LayoutHelpers.Holds(PlayerBox, entry.Element) || LayoutHelpers.Holds(_plTab, entry.Element)) || !seen.Add(entry.Key)) continue;
                if (entry.Group != lastGroup)
                {
                    menu.Items.Add(MenuTitle($"{entry.Group.ToUpperInvariant()} · SHOWN"));
                    lastGroup = entry.Group;
                }
                var key = entry.Key;
                var item = new MenuItem { Header = entry.Label, ToggleType = MenuItemToggleType.CheckBox, IsChecked = !_vis.Visibility.IsHidden(key), StaysOpenOnClick = true };
                item.Click += (_, _) =>
                {
                    // (from what is shown now, not from the tick, which may or may not have turned already)
                    bool hide = !_vis.Visibility.IsHidden(key);
                    _vis.Visibility.SetHidden(key, hide);
                    Dispatcher.UIThread.Post(() => item.IsChecked = !_vis.Visibility.IsHidden(key));
                };
                menu.Items.Add(item);
            }
            menu.Items.Add(MenuAction("Show / hide everything…", true, () => OpenSettings("showhide")));
        }
        else
        {
            menu.Items.Add(MenuTitle($"{BoxName(box).ToUpperInvariant()} · TABS IN THIS BOX"));
            foreach (var id in AllTabIds)
            {
                var where = BoxOfTab(id);
                bool pl = id == "playlist";
                string note = where == box ? (pl ? "click to put it back in the player box" : "click to hide")
                            : where == null ? (pl ? "in the player box · move here" : "hidden · show here")
                            : $"in {BoxName(where).ToLowerInvariant()} · move here";
                var item = new MenuItem { Header = MenuText(_pages[id].Name, note), ToggleType = MenuItemToggleType.CheckBox, IsChecked = where == box };
                var tab = id;
                item.Click += (_, _) => MoveTab(tab, where == box ? null : box);
                menu.Items.Add(item);
            }
        }

        // the open tab's place in the row (also: right-click a tab, or drag it sideways)
        if (box != "player" && ActiveOf(box) is { } open && TabsOf(box) is { Count: > 1 } row && row.IndexOf(open) is var ti and >= 0)
        {
            string openName = _pages[open].Name;
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuTitle("ORDER OF THE TABS"));
            menu.Items.Add(MenuAction($"◀  Move “{openName}” left", ti > 0, () => PlaceTab(open, box, ti - 1)));
            menu.Items.Add(MenuAction($"Move “{openName}” right  ▶", ti < row.Count - 1, () => PlaceTab(open, box, ti + 1)));
        }

        int index = _settings.LayoutOrder.IndexOf(box);
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuTitle("MOVE THIS BOX"));
        menu.Items.Add(MenuAction("◀  Move left", index > 0, () => MoveBox(box, -1)));
        menu.Items.Add(MenuAction("Move right  ▶", index < 2, () => MoveBox(box, +1)));
        menu.Items.Add(new Separator());
        var lockItem = new MenuItem
        {
            Header = "Lock the layout",
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = _settings.LayoutLocked,
        };
        ToolTip.SetTip(lockItem, "No dragging or resizing, so nothing moves by accident while on air");
        lockItem.Click += (_, _) => SetLayoutLocked(!_settings.LayoutLocked);
        menu.Items.Add(lockItem);
        menu.Items.Add(MenuAction("Reset the layout…", true, ResetLayout));
        menu.Items.Add(MenuAction("Layout settings…", true, () => OpenSettings("layout")));
        menu.Open(button);
    }

    /// <summary>A small heading inside a menu: not an item, so it cannot be clicked, highlighted or reached with the arrow keys.</summary>
    private static MenuItem MenuTitle(string text)
    {
        var label = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeight.Bold };
        label.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        return new MenuItem { Header = label, IsHitTestVisible = false, Focusable = false, Padding = new Thickness(6, 8, 12, 3) };
    }

    private static MenuItem MenuAction(string text, bool enabled, Action action)
    {
        var item = new MenuItem { Header = text, IsEnabled = enabled };
        item.Click += (_, _) => action();
        return item;
    }

    private static Control MenuText(string text, string note)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock { Text = text, MinWidth = 90 });
        var muted = new TextBlock { Text = note, FontSize = 11, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        muted.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        row.Children.Add(muted);
        return row;
    }

    // =================================================================== Settings window

    private void Settings_Click(object? sender, RoutedEventArgs e) => OpenSettings(null);
    private void RemoteButton_Click(object? sender, RoutedEventArgs e) => OpenSettings("remote");

    private void OpenSettings(string? page)
    {
        if (_settingsWindow == null)
        {
            // the operator lock: the PIN first (while the window is open, the lock stays open)
            if (!OpOk(OperatorArea.Settings, page == "showhide" ? "Show / hide is locked. Type the PIN to open it."
                                                                : "Settings is locked. Type the PIN to open it.")) return;
            var win = new SettingsWindow(this, SettingsRoot, Parking);
            _settingsWindow = win;
            win.Closing += (_, _) => CommitSettingsPages();
            win.Closed += (_, _) => { if (ReferenceEquals(_settingsWindow, win)) _settingsWindow = null; ResetSettingsFind(); };
            win.AddHandler(KeyDownEvent, SettingsWindow_PreviewKeyDown, RoutingStrategies.Tunnel);
            Ui.Show(win, this);
            // (type at once to find a setting; the box gets the keys once the window is on screen)
            if (page == null)
                Dispatcher.UIThread.Post(() => { if (SettingsFind.IsEffectivelyVisible) SettingsFind.Focus(); }, DispatcherPriority.Background);
        }
        else
        {
            if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
            _settingsWindow.Activate();
        }
        if (page != null) ShowSettingsPage(page);
    }

    /// <summary>Saves what a text box in the Settings window still holds (they save when they lose focus).</summary>
    private void CommitSettingsPages()
    {
        if (_shuttingDown) return;      // the main window already saved everything
        StationName_LostFocus(this, new RoutedEventArgs());
        if ((RemotePortBox.Text ?? "").Trim() != _settings.RemotePort.ToString()) Remote_Changed(this, new RoutedEventArgs());
        Options_Click(this, new RoutedEventArgs());
        _folderSetSave?.Stop();
        SaveFolderSettings();               // (Settings › Folders: a change still being typed)
    }

    private void ShowSettingsPage(string tag)
        => SettingsNav.SelectedItem = SettingsNav.Items.OfType<ListBoxItem>().FirstOrDefault(i => Equals(i.Tag, tag)) ?? SettingsNav.Items[0];

    private void SettingsNav_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (SettingsNav.SelectedItem is not ListBoxItem { Tag: string tag }) return;
        foreach (var page in SettingsPages.Children.OfType<Control>())
            page.IsVisible = Equals(page.Tag, tag);
        if (tag == "about") FillAboutPage();
        if (tag == "updates") ShowUpdateState();
        if (tag == "categories") FillCategoriesPage();
        if (tag == "recording") RecSetFill();       // (an input plugged in since is listed)
        if (tag == "scheduler") SchedSettingsUi();
        SettingsScroll.ScrollToHome();
        SettingsFindPageShown(tag);
    }

    // =================================================================== Settings › About

    private void FillAboutPage()
    {
        var asm = System.Reflection.Assembly.GetExecutingAssembly();
        string version = asm.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "1.0.0";
        string built = "";
        try
        {
            string exe = Environment.ProcessPath ?? asm.Location;
            if (System.IO.File.Exists(exe)) built = $" · built {System.IO.File.GetLastWriteTime(exe):d MMM yyyy, HH:mm}";
        }
        catch { /* the date is only shown */ }
        AboutVersion.Text = $"Version {version}{built}";
        AboutStation.Text = string.IsNullOrWhiteSpace(_settings.StationName) ? "" : "Station: " + _settings.StationName.Trim();
        AboutStation.IsVisible = !string.IsNullOrEmpty(AboutStation.Text);
        AboutDataDir.Text = RadioPlayer.Core.Models.AppSettings.DataDir;
    }

    private void AboutDataDir_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(RadioPlayer.Core.Models.AppSettings.DataDir);
            Ui.OpenPath(RadioPlayer.Core.Models.AppSettings.DataDir);
        }
        catch (Exception ex) { SetStatus("Could not open the data folder: " + ex.Message, true); }
    }

    // =================================================================== Settings › Layout & show/hide

    /// <summary>Rebuilds the layout page later (never inside a click on one of its own controls).</summary>
    private void QueueLayoutSettingsRefresh()
    {
        if (_layoutSettingsQueued) return;
        _layoutSettingsQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _layoutSettingsQueued = false;
            BuildLayoutSettings();
            BuildShowHidePanel();
        }, DispatcherPriority.Background);
    }

    private void BuildLayoutSettings()
    {
        var p = LayoutSettingsPanel;
        p.Children.Clear();

        // --- order
        p.Children.Add(Ui.Caption("BOX ORDER, LEFT TO RIGHT", topMargin: 14));
        var order = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        for (int i = 0; i < 3; i++)
        {
            var id = _settings.LayoutOrder[i];
            var chip = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(0, 0, 8, 6), BorderThickness = new Thickness(1) };
            chip.SetResourceReference(Border.BackgroundProperty, "Panel2Brush");
            chip.SetResourceReference(Border.BorderBrushProperty, id == "player" ? "AccentBrush" : "BorderBrush");
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(ChipButton("◀", i > 0, $"Move {BoxName(id)} left", () => MoveBox(id, -1)));
            string tabs = id == "player" ? "playlist and player buttons" : TabsOf(id).Count == 0 ? "no tabs" : string.Join(", ", TabsOf(id).Select(t => _pages[t].Name));
            var name = new StackPanel { Margin = new Thickness(8, 2, 8, 2), VerticalAlignment = VerticalAlignment.Center };
            name.Children.Add(new TextBlock { Text = $"{i + 1}.  {(id == "player" ? "Player" : BoxName(id))}", FontWeight = FontWeight.SemiBold });
            name.Children.Add(Ui.Text(tabs, muted: true, size: 11));
            row.Children.Add(name);
            row.Children.Add(ChipButton("▶", i < 2, $"Move {BoxName(id)} right", () => MoveBox(id, +1)));
            chip.Child = row;
            order.Children.Add(chip);
        }
        p.Children.Add(order);
        var swap = Ui.Button("⇄  Swap the two tab boxes", (_, _) => SwapBoxes("box1", "box2"));
        swap.HorizontalAlignment = HorizontalAlignment.Left;
        p.Children.Add(swap);

        // --- the order of the tabs in each box
        p.Children.Add(Ui.Caption("TAB ORDER, LEFT TO RIGHT", topMargin: 18));
        Info.AddTo(p, "You can also drag a tab sideways in its box, or right-click a tab.");
        foreach (var box in new[] { "box1", "box2" })
        {
            var tabs = TabsOf(box);
            var line = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            line.Children.Add(new TextBlock { Text = BoxName(box), FontWeight = FontWeight.SemiBold, Width = 56, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 6) });
            if (tabs.Count == 0) line.Children.Add(Ui.Text("no tabs", muted: true, size: 12));
            for (int i = 0; i < tabs.Count; i++)
            {
                var id = tabs[i];
                int at = i;
                var chip = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(2), Margin = new Thickness(0, 0, 6, 6), BorderThickness = new Thickness(1) };
                chip.SetResourceReference(Border.BackgroundProperty, "Panel2Brush");
                chip.SetResourceReference(Border.BorderBrushProperty, id == ActiveOf(box) ? "AccentBrush" : "BorderBrush");
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(ChipButton("◀", at > 0, $"Move {_pages[id].Name} left", () => PlaceTab(id, box, at - 1)));
                row.Children.Add(new TextBlock { Text = $"{at + 1}. {_pages[id].Name}", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) });
                row.Children.Add(ChipButton("▶", at < tabs.Count - 1, $"Move {_pages[id].Name} right", () => PlaceTab(id, box, at + 1)));
                chip.Child = row;
                line.Children.Add(chip);
            }
            p.Children.Add(line);
        }

        // --- widths
        p.Children.Add(Ui.Caption("WIDTHS", topMargin: 18));
        Info.AddTo(p, "You can also drag the gaps between the boxes. The player takes the rest of the window.");
        var playerText = Ui.Text("", muted: true, size: 12);
        void ShowPlayerWidth() => playerText.Text = $"Player: {100 - _settings.Box1Width - _settings.Box2Width:0}% of the width";
        p.Children.Add(WidthRow("Box 1", "box1", ShowPlayerWidth));
        p.Children.Add(WidthRow("Box 2", "box2", ShowPlayerWidth));
        ShowPlayerWidth();
        playerText.Margin = new Thickness(0, 4, 0, 0);
        p.Children.Add(playerText);

        // --- player parts
        p.Children.Add(Ui.Caption("PARTS OF THE PLAYER BOX", topMargin: 18));
        foreach (var (group, label, text) in PlayerParts)
        {
            if (VisKey(group, label) is not { } key) continue;
            var check = new CheckBox { Content = text, IsChecked = !_vis.Visibility.IsHidden(key), Margin = new Thickness(0, 4, 0, 0) };
            check.Click += (_, _) => _vis.Visibility.SetHidden(key, check.IsChecked != true);
            p.Children.Add(check);
        }

        // --- tabs
        p.Children.Add(Ui.Caption("TABS", topMargin: 18));
        Info.AddTo(p, "Which box shows each tab. A hidden tab comes back from here or from the ⋯ menu of a box.");
        var choices = new[] { "Box 1", "Box 2", "Hidden" };
        foreach (var id in AllTabIds)
        {
            var grid = new Grid { Margin = new Thickness(0, 6, 0, 0), MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Left };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
            grid.Children.Add(new TextBlock { Text = _pages[id].Name, VerticalAlignment = VerticalAlignment.Center });
            var where = BoxOfTab(id);
            var combo = new ComboBox
            {
                ItemsSource = id == "playlist" ? new[] { "Box 1", "Box 2", "Player box" } : choices,
                SelectedIndex = where == "box1" ? 0 : where == "box2" ? 1 : 2,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            Grid.SetColumn(combo, 1);
            var tab = id;
            combo.SelectionChanged += (_, _) =>
            {
                string? to = combo.SelectedIndex switch { 0 => "box1", 1 => "box2", _ => null };
                if (to != BoxOfTab(tab)) MoveTab(tab, to);
            };
            grid.Children.Add(combo);
            p.Children.Add(grid);
        }

        // --- lock and reset
        p.Children.Add(Ui.Caption("LOCK", topMargin: 18));
        var lockCheck = new CheckBox { Content = "Lock the layout: no dragging or resizing, so nothing moves by accident", IsChecked = _settings.LayoutLocked, Margin = new Thickness(0, 6, 0, 0) };
        lockCheck.Click += (_, _) => SetLayoutLocked(lockCheck.IsChecked == true);
        p.Children.Add(lockCheck);
        var reset = Ui.Button("Reset to the default layout…", (_, _) => ResetLayout());
        reset.HorizontalAlignment = HorizontalAlignment.Left;
        reset.Margin = new Thickness(0, 10, 0, 0);
        p.Children.Add(reset);
    }

    private Control WidthRow(string label, string box, Action changed)
    {
        double Get() => box == "box1" ? _settings.Box1Width : _settings.Box2Width;
        var grid = new Grid { Margin = new Thickness(0, 8, 0, 0), MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        grid.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        var bar = new ScrubBar { Height = 16, Value = (Get() - SideMin) / (SideMax - SideMin) };
        ToolTip.SetTip(bar, $"{SideMin:0}% to {SideMax:0}%");
        bar.SetResourceReference(ScrubBar.FillProperty, "AccentBrush");
        Grid.SetColumn(bar, 1);
        var text = new TextBlock { Text = $"{Get():0}%", TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(text, 2);
        bar.ValueChanged += v =>
        {
            double w = Math.Round(SideMin + v * (SideMax - SideMin));
            double other = box == "box1" ? _settings.Box2Width : _settings.Box1Width;
            w = Math.Min(w, 100 - PlayerMin - other);
            if (box == "box1") _settings.Box1Width = w; else _settings.Box2Width = w;
            text.Text = $"{w:0}%";
            ApplyColumns();
            changed();
        };
        bar.Committed += _ => { _settings.Save(); QueueLayoutSettingsRefresh(); };
        grid.Children.Add(bar);
        grid.Children.Add(text);
        return grid;
    }

    private Button ChipButton(string text, bool enabled, string tip, Action action)
    {
        // (WPF named the Segoe UI font here so the arrows are not drawn as emoji; Avalonia uses the system's font, Segoe UI on Windows)
        var b = new Button { Content = text, Theme = Ui.Theme("IconButton"), Width = 26, Height = 26, FontSize = 11, IsEnabled = enabled };
        ToolTip.SetTip(b, tip);
        b.Click += (_, _) => action();
        return b;
    }
}

/// <summary>Small helpers of MainWindow.Layout.cs.</summary>
internal static class LayoutHelpers
{
    /// <summary>
    /// True when <paramref name="element"/> is inside <paramref name="container"/> (WPF's IsAncestorOf). The logical tree is asked
    /// too: a part that was never shown may not be in the visual tree yet.
    /// </summary>
    public static bool Holds(Control? container, Control? element)
        => container != null && element != null && (container.IsLogicalAncestorOf(element) || container.IsVisualAncestorOf(element));
}

/// <summary>
/// The Settings window. It borrows the settings pages from the main window (they live there, hidden, while this window
/// is closed), so every setting keeps working exactly as before, and gives them back when it closes.
/// </summary>
public sealed class SettingsWindow : Window
{
    public SettingsWindow(Window owner, Control pages, Panel home)
    {
        home.Children.Remove(pages);
        Content = pages;
        CornerHelp.Attach(this, WindowHelp.Settings);
        Closed += (_, _) =>
        {
            Content = null;
            (pages.Parent as Panel)?.Children.Remove(pages);         // (it stands in a grid with the ⓘ)
            if (pages.Parent == null) home.Children.Add(pages);
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        };

        // (Avalonia gives a window its owner when it is shown: MainWindow shows it with Ui.Show(win, owner), so it stays above it)
        Title = "Settings";
        Width = 1120;
        Height = 720;
        MinWidth = 820;
        MinHeight = 480;
        Ui.WindowLook(this);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        DarkTitleBar.Apply(this);
    }
}
