using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>Library (categories, mass change, import), auto mode, exit lock, show/hide and station name.</summary>
public partial class MainWindow
{
    private ProgramStore _program = null!;
    private DayLogStore _dayLogs = null!;
    private AutoProgramRunner _auto = null!;
    private ExitLock _exitLock = null!;
    private VisibilityManager _vis = null!;
    private AutoProgramWindow? _autoWindow;
    private readonly DispatcherTimer _autoTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _exitAuthorized;
    private bool _exitPromptOpen;
    private bool _filtersReady;

    private static readonly TrackKind[] FilterKinds = { TrackKind.Song, TrackKind.Jingle, TrackKind.Sweeper, TrackKind.VoiceTrack };

    private void InitProgram(SynchronizationContext ui)
    {
        _program = new ProgramStore();
        _dayLogs = new DayLogStore();
        _auto = new AutoProgramRunner(_playlist, _engine, _program, _dayLogs, _library, ui);
        _auto.ScheduleFirst = now => _runner.ComesNow(now);         // (a schedule and a clock at the same time)
        _auto.Message += m => { SetStatus(m); _log.LogSystem(m); };
        _autoTimer.Tick += (_, _) => AutoTick();
        _autoTimer.Start();

        _exitLock = new ExitLock(_settings);
        _opLock = new OperatorLock(_settings);         // (the layout asks it, so before InitLayout; wired in InitOperatorLock)
        // MAC: Windows' "session ending" (shutdown / log off) is the lifetime's ShutdownRequested. On a Mac that is also Cmd+Q and
        // the Dock's Quit, which App.OnShutdownRequested already sends through this window's Close (where the exit lock asks for the
        // code), so it is only taken here on Windows, as in WPF.
        if (!Ui.IsMac && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life)
            life.ShutdownRequested += OnSessionEnding;
        RefreshExitLockUi();

        InitLibraryFilters();
        _vis = new VisibilityManager(this, new ControlVisibility(_settings));
        UpdateAutoButton();
    }

    // =================================================================== library filters

    /// <summary>One filter per category list (Type, Language, Mood, Voice); for jingles and the other kinds one "Category" filter.</summary>
    private readonly Dictionary<int, ComboBox> _listFilters = new();
    private IReadOnlyList<CategoryList> _catLists = Array.Empty<CategoryList>();
    private CategoryTree _catTree = new(Array.Empty<Category>());

    private void InitLibraryFilters()
    {
        KindFilter.Items.Clear();
        KindFilter.DisplayMemberBinding = new Binding(nameof(ComboItem<TrackKind?>.Text));
        KindFilter.Items.Add(new ComboItem<TrackKind?>(null, "All kinds"));
        foreach (var k in FilterKinds) KindFilter.Items.Add(new ComboItem<TrackKind?>(k, LibraryDialogs.KindName(k)));
        KindFilter.SelectedIndex = 1;                       // (songs, as the mock-up of the Library shows)
        LibraryTrack.RecentMinutes = Math.Max(0, _settings.LibraryRecentMinutes);
        RecentMinutesBox.Text = LibraryTrack.RecentMinutes.ToString();
        RefreshCategoryFilter();
        _filtersReady = true;

        // the rows' looks (WPF: the LibraryGrid's RowStyle triggers): a frozen track is greyed and italic, one played recently red
        GridRowStyler.Attach(LibraryGrid, LibraryRowClasses);

        // the red rows age: look again every minute
        var redTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        redTimer.Tick += (_, _) => RefreshRedRows();
        redTimer.Start();
    }

    /// <summary>The style classes of a Library row (App.axaml: DataGridRow.frozen, DataGridRow.recent).</summary>
    private static IEnumerable<string> LibraryRowClasses(object? item)
    {
        if (item is not LibraryTrack t) yield break;
        if (!t.Enabled) yield return "frozen";
        if (t.PlayedRecently) yield return "recent";
    }

    /// <summary>
    /// WPF's <c>LibraryGrid.Items.Refresh()</c>: the rows read their track again (a LibraryTrack does not say when it changes), and
    /// get their red / frozen look again. The list, its selection and where it is scrolled to stay.
    /// </summary>
    private void RefreshLibraryRowsShown()
    {
        foreach (var row in LibraryGrid.GetVisualDescendants().OfType<DataGridRow>().ToList())
        {
            if (row.DataContext is not { } item) continue;
            row.DataContext = null;
            row.DataContext = item;
        }
        GridRowStyler.Refresh(LibraryGrid);
    }

    private TrackKind? FilterKind => (KindFilter.SelectedItem as ComboItem<TrackKind?>)?.Value;

    /// <summary>The Library's column of a category list: its header's Tag is "list1" … "list4" (WPF: LibColList1 … LibColList4).</summary>
    private DataGridColumn? LibListColumn(int list)
        => LibraryGrid.Columns.FirstOrDefault(c => c.Header is TextBlock { Tag: string tag } && tag == "list" + list);

    private IEnumerable<(DataGridColumn Col, int List)> LibListColumns()
    {
        for (int l = 1; l <= CategoryList.Count; l++)
            if (LibListColumn(l) is { } col) yield return (col, l);
    }

    /// <summary>
    /// The list filters, the list columns' names and "Colour rows by" follow the lists and the chosen kind.
    /// Keeps the current choices when they still exist.
    /// </summary>
    private void RefreshCategoryFilter()
    {
        try
        {
            _catLists = _library.GetCategoryLists();
            _catTree = _library.GetCategoryTree();
        }
        catch { return; }
        var kind = FilterKind;
        bool songs = kind is null or TrackKind.Song;
        var keep = _listFilters.ToDictionary(kv => kv.Key, kv => (kv.Value.SelectedItem as ComboItem<int?>)?.Value);

        bool was = _filtersReady;
        _filtersReady = false;
        ListFiltersHost.Children.Clear();
        _listFilters.Clear();
        foreach (int list in songs ? Enumerable.Range(1, CategoryList.Count) : new[] { 1 })
        {
            var values = _catTree.Rows.Where(r => r.Category.Kind == (kind ?? TrackKind.Song) && r.Category.List == list).ToList();
            string name = songs ? CategoryUi.ListName(_catLists, list) : "Category";
            var box = new ComboBox { MinWidth = 80, MaxWidth = 260, DisplayMemberBinding = new Binding(nameof(ComboItem<int?>.Text)) };
            ToolTip.SetTip(box, $"Only the tracks with this {name.ToLowerInvariant()}");
            box.Items.Add(new ComboItem<int?>(null, "Any"));
            box.Items.Add(new ComboItem<int?>(0, "(none)"));
            foreach (var v in values) box.Items.Add(new ComboItem<int?>(v.Category.Id, v.Path));
            int? old = keep.TryGetValue(list, out var o) ? o : null;
            box.SelectedItem = box.Items.OfType<ComboItem<int?>>().FirstOrDefault(i => i.Value == old) ?? box.Items[0];
            box.SelectionChanged += LibraryFilter_Changed;
            var cell = new StackPanel { Margin = new Thickness(0, 0, 8, 4) };
            var label = new TextBlock { Text = name, Theme = Ui.Theme("NavSub") };
            cell.Children.Add(label);
            cell.Children.Add(box);
            ListFiltersHost.Children.Add(cell);
            _listFilters[list] = box;
        }

        // the list columns are named after the lists
        foreach (var (col, list) in LibListColumns())
            if (col.Header is TextBlock tb) tb.Text = CategoryUi.ListName(_catLists, list);
        _vis?.RelabelGrid("library");

        // colour rows by
        int colorBy = _settings.LibraryColorBy;
        ColorByFilter.Items.Clear();
        ColorByFilter.DisplayMemberBinding = new Binding(nameof(ComboItem<int>.Text));
        ColorByFilter.Items.Add(new ComboItem<int>(0, "Nothing"));
        for (int l = 1; l <= CategoryList.Count; l++) ColorByFilter.Items.Add(new ComboItem<int>(l, CategoryUi.ListName(_catLists, l)));
        ColorByFilter.SelectedItem = ColorByFilter.Items.OfType<ComboItem<int>>().FirstOrDefault(i => i.Value == colorBy) ?? ColorByFilter.Items[0];

        // the right-click setters
        foreach (var (item, list) in new[] { (LibSetList1, 1), (LibSetList2, 2), (LibSetList3, 3), (LibSetList4, 4) })
            item.Header = $"Set {CategoryUi.ListName(_catLists, list)}…";
        _filtersReady = was;
    }

    private LibraryQuery BuildQuery()
    {
        var lists = new Dictionary<int, int>();
        foreach (var (list, box) in _listFilters)
            if ((box.SelectedItem as ComboItem<int?>)?.Value is { } id) lists[list] = id;
        return new LibraryQuery
        {
            Text = SearchBox.Text ?? "",
            Kind = FilterKind,
            Lists = lists.Count > 0 ? lists : null,
            OnlyBookmarked = BookmarkFilter.IsChecked == true || ScopeColl == "fav",
            IncludeDisabled = true,
            ExcludeFolders = _settings.LibraryUntickedFolders,
            InFolder = ScopeFolder.Length > 0 ? ScopeFolder : null,
            Limit = 3000
        };
    }

    /// <summary>The play history's own lists (Recently played, Most played) apply the same filters in memory.</summary>
    private static bool PassesListFilters(LibraryTrack t, LibraryQuery q, CategoryTree cats)
    {
        if (q.Lists == null) return true;
        foreach (var (list, id) in q.Lists)
        {
            if (id > 0 && !cats.WithAbove(t.CategoryIds).Contains(id)) return false;          // (a subcategory counts for the one above it)
            if (id == 0 && t.CategoryIds.Any(c => cats.Get(c)?.List == list)) return false;
        }
        return true;
    }

    /// <summary>The kind or a list filter changed (SelectionChanged).</summary>
    // MAC: Avalonia's XAML wants a handler whose argument type is exactly the event's, so WPF's one handler is two overloads
    private void LibraryFilter_Changed(object? sender, SelectionChangedEventArgs e) => LibraryFilter_Changed(sender, (RoutedEventArgs)e);

    /// <summary>The kind, a list filter (SelectionChanged) or "Bookmarked" (Click) changed.</summary>
    private void LibraryFilter_Changed(object? sender, RoutedEventArgs e)
    {
        if (!_filtersReady) return;
        if (ReferenceEquals(sender, KindFilter)) RefreshCategoryFilter();
        RunSearch();
    }

    private void ColorBy_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (!_filtersReady || ColorByFilter.SelectedItem is not ComboItem<int> ci) return;
        if (_settings.LibraryColorBy == ci.Value) return;
        _settings.LibraryColorBy = ci.Value;
        _settings.Save();
        if (LibraryGrid.ItemsSource is IEnumerable<LibraryTrack> rows) { ColorRows(rows); RefreshLibraryRowsShown(); }
    }

    /// <summary>Each row's dot takes the colour of its value in the "Colour rows by" list.</summary>
    private void ColorRows(IEnumerable<LibraryTrack> rows)
    {
        int list = _settings.LibraryColorBy;
        foreach (var t in rows)
            t.RowColor = list == 0 ? "" : t.Tags.FirstOrDefault(g => (t.Kind == TrackKind.Song ? g.List : 1) == list)?.Color ?? "";
    }

    private string _libraryFound = "", _libraryAverage = "";

    /// <summary>What the count above the list and the ⓘ beside it say: the average length, what red means, a hidden list column.</summary>
    private void ShowLibraryHints(LibraryQuery q, int shown, bool fromHistory)
    {
        try
        {
            int count;
            double seconds;
            if (fromHistory || shown < q.Limit)
            {
                var rows = LibraryGrid.ItemsSource as IEnumerable<LibraryTrack> ?? Array.Empty<LibraryTrack>();
                count = shown;
                seconds = rows.Sum(t => t.Duration.TotalSeconds);
            }
            else (count, seconds) = _library.Summary(q);
            var avg = TimeSpan.FromSeconds(count == 0 ? 0 : seconds / count);
            _libraryFound = count > shown && count < _library.Count() ? $"{shown:N0} of {count:N0} shown" : $"{shown:N0} shown";
            _libraryAverage = count == 0 ? "" : $" · average {(avg.TotalHours >= 1 ? avg.ToString(@"h\:mm\:ss") : avg.ToString(@"m\:ss"))}";
        }
        catch { (_libraryFound, _libraryAverage) = ($"{shown:N0} shown", ""); }

        int mins = LibraryTrack.RecentMinutes;
        string red = mins <= 0 ? "" : $"A song in red was played in the last {(mins >= 120 && mins % 60 == 0 ? $"{mins / 60} hours" : $"{mins} minutes")}.";

        var hidden = LibListColumns()
            .Where(x => _vis != null && _vis.ColumnHidden("library", x.Col)).Select(x => CategoryUi.ListName(_catLists, x.List)).ToList();
        string columns = hidden.Count == 0 ? ""
            : $"Hidden column{(hidden.Count == 1 ? "" : "s")}: {string.Join(", ", hidden)}. Right-click the list's header to show {(hidden.Count == 1 ? "it" : "them")}.";
        string set = $"To set {string.Join(", ", Enumerable.Range(1, CategoryList.Count).Select(l => CategoryUi.ListName(_catLists, l)))}: right-click a song.";
        LibraryHelp.Text = string.Join("\n\n", new[] { red, columns, set }.Where(t => t.Length > 0));
    }

    /// <summary>The red rows: a song that started now turns red, one that played long enough ago turns back.</summary>
    private readonly HashSet<string> _redShown = new(StringComparer.OrdinalIgnoreCase);

    private void RefreshRedRows(string? justPlayed = null)
    {
        if (LibraryGrid.ItemsSource is not IEnumerable<LibraryTrack> rows) return;
        bool changed = false;
        foreach (var t in rows)
        {
            if (justPlayed != null && string.Equals(t.Path, justPlayed, StringComparison.OrdinalIgnoreCase))
            {
                t.LastPlayed = DateTime.Now;
                t.PlayCount++;
                changed = true;
            }
            bool red = t.PlayedRecently;
            if (red != _redShown.Contains(t.Path))
            {
                if (red) _redShown.Add(t.Path); else _redShown.Remove(t.Path);
                changed = true;
            }
            // "N min ago" counts up, so a row played in the last hour is shown again
            if (t.LastPlayed is { } lp && DateTime.Now - lp < TimeSpan.FromMinutes(61)) changed = true;
        }
        // "Today" becomes "Yesterday" at midnight
        if (_agoDay != DateTime.Today) { _agoDay = DateTime.Today; changed = true; }
        if (changed) RefreshLibraryRowsShown();
    }

    private DateTime _agoDay = DateTime.Today;

    private void NoteRedRows(IEnumerable<LibraryTrack> rows)
    {
        _redShown.Clear();
        foreach (var t in rows) if (t.PlayedRecently) _redShown.Add(t.Path);
    }

    private void RecentMinutes_LostFocus(object? sender, RoutedEventArgs e)
    {
        if (!int.TryParse((RecentMinutesBox.Text ?? "").Trim(), out int m) || m < 0 || m > 24 * 60)
        {
            RecentMinutesBox.Text = _settings.LibraryRecentMinutes.ToString();
            return;
        }
        if (m == _settings.LibraryRecentMinutes) return;
        _settings.LibraryRecentMinutes = m;
        LibraryTrack.RecentMinutes = m;
        _settings.Save();
        RunSearch();
    }

    /// <summary>Settings › Categories › "Show its tracks": the Library shows the tracks that have the value.</summary>
    private void ShowCategoryInLibrary(Category c)
    {
        _filtersReady = false;
        KindFilter.SelectedItem = KindFilter.Items.OfType<ComboItem<TrackKind?>>().FirstOrDefault(i => i.Value == c.Kind) ?? KindFilter.Items[0];
        _filtersReady = true;
        RefreshCategoryFilter();
        _filtersReady = false;
        foreach (var (list, box) in _listFilters)
        {
            int target = c.Kind == TrackKind.Song ? c.List : 1;
            box.SelectedItem = box.Items.OfType<ComboItem<int?>>().FirstOrDefault(i => list == target ? i.Value == c.Id : i.Value == null);
        }
        BookmarkFilter.IsChecked = false;
        SearchBox.Text = "";
        _filtersReady = true;
        if (_settings.LibraryScope.Length > 0) SetLibraryScope("");
        RunSearch();
        if (BoxOfTab("library") is { } box2) OpenTab(box2, "library");
        Activate();
        SetStatus($"The Library shows the tracks with “{c.Name}”.");
    }

    // =================================================================== library actions

    private List<LibraryTrack> SelectedTracks() => LibraryGrid.SelectedItems.OfType<LibraryTrack>().ToList();

    private void LibraryEdit_Click(object? sender, RoutedEventArgs e)
    {
        var sel = SelectedTracks();
        if (sel.Count == 0) { SetStatus("Select a track in the library first."); return; }
        if (sel.Count > 1) { LibraryMassChange_Click(sender, e); return; }
        if (LibraryDialogs.EditTrack(this, _library, sel[0])) { RunSearch(); SetStatus($"Saved \"{sel[0].DisplayName}\"."); }
    }

    private void LibraryMassChange_Click(object? sender, RoutedEventArgs e)
    {
        var sel = SelectedTracks();
        if (sel.Count == 0) { SetStatus("Select the tracks to change first.", true); return; }
        var kinds = sel.Select(t => t.Kind).Distinct().ToList();
        var patch = LibraryDialogs.MassChange(this, _library, sel.Count, kinds.Count == 1 ? kinds[0] : null);
        if (patch == null) return;
        int n = _library.MassUpdate(sel.Select(t => t.Path), patch);
        RunSearch();
        SetStatus($"Changed {n} track(s).");
    }

    /// <summary>The Library list's right-click menu is opening (WPF: ContextMenuOpening): it follows the selection.</summary>
    private void LibraryMenu_Opening(object? sender, ContextRequestedEventArgs e)
    {
        var sel = SelectedTracks();
        bool songs = sel.Count > 0 && sel.All(t => t.Kind == TrackKind.Song);
        foreach (var item in new[] { LibSetList1, LibSetList2, LibSetList3, LibSetList4 })
            item.IsVisible = songs;
        LibAutoPickItem.ToggleType = MenuItemToggleType.CheckBox;
        LibAutoPickItem.IsChecked = sel.Count > 0 && sel.All(t => t.AutoPick);
        LibAutoPickItem.Header = sel.Count > 1 ? "AUTO may pick them" : "AUTO may pick it";
    }

    private void LibrarySetList_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string tag } || !int.TryParse(tag, out int list)) return;
        var sel = SelectedTracks().Where(t => t.Kind == TrackKind.Song).ToList();
        if (sel.Count == 0) { SetStatus("Select songs first.", true); return; }
        var patch = LibraryDialogs.SetList(this, _library, list, sel.Count);
        if (patch == null) return;
        int n = _library.MassUpdate(sel.Select(t => t.Path), patch);
        RunSearch();
        SetStatus($"{CategoryUi.ListName(_catLists, list)} set for {n} song(s).");
    }

    private void LibraryAutoPick_Click(object? sender, RoutedEventArgs e)
    {
        var sel = SelectedTracks();
        if (sel.Count == 0) return;
        bool on = sel.Any(t => !t.AutoPick);
        _library.MassUpdate(sel.Select(t => t.Path), new TrackPatch { AutoPick = on });
        RunSearch();
        SetStatus(on ? $"AUTO may pick {sel.Count} track(s) again." : $"{sel.Count} track(s) kept out of AUTO and the clocks; they stay playable by hand.");
    }

    private void LibraryBookmark_Click(object? sender, RoutedEventArgs e)
    {
        var sel = SelectedTracks();
        if (sel.Count == 0) return;
        _library.MassUpdate(sel.Select(t => t.Path), new TrackPatch { Bookmarked = sel.Any(t => !t.Bookmarked) });
        RunSearch();
    }

    private void LibraryToggleEnabled_Click(object? sender, RoutedEventArgs e)
    {
        var sel = SelectedTracks();
        if (sel.Count == 0) return;
        bool enable = sel.Any(t => !t.Enabled);
        _library.MassUpdate(sel.Select(t => t.Path), new TrackPatch { Enabled = enable });
        RunSearch();
        SetStatus($"{sel.Count} track(s) {(enable ? "enabled" : "frozen: greyed, and AUTO will not pick them")}.");
    }

    /// <summary>"Show in folder": the file shown selected in Explorer (in Finder on a Mac).</summary>
    private void LibraryReveal_Click(object? sender, RoutedEventArgs e)
    {
        if (SelectedTracks().FirstOrDefault() is { } t && File.Exists(t.Path))
        {
            try { Ui.RevealInFinder(t.Path); }
            catch (Exception ex) { SetStatus("Could not show the file: " + ex.Message, true); }
        }
    }

    private void LibraryRemove_Click(object? sender, RoutedEventArgs e)
    {
        var sel = SelectedTracks();
        if (sel.Count == 0) return;
        if (!Ui.Confirm(this, $"Remove {sel.Count} track(s) from the library?\nThe files stay on disk (a rescan adds them again).")) return;
        _library.Delete(sel.Select(t => t.Path));
        RunSearch();
        SetStatus($"Removed {sel.Count} track(s) from the library.");
    }

    private async void LibraryImport_Click(object? sender, RoutedEventArgs e)
    {
        var req = LibraryDialogs.Import(this, _library, _settings.LibraryFolders.FirstOrDefault());
        if (req == null) { CategoriesChanged(); return; }       // (values added in the wizard stay)

        var added = Path.TrimEndingDirectorySeparator(req.Folder);
        if (!_settings.LibraryFolders.Contains(added, StringComparer.OrdinalIgnoreCase))
        {
            _settings.LibraryFolders.Add(added);
            FolderList.ItemsSource = _settings.LibraryFolders.ToList();
            _settings.Save();
        }
        var progress = new Progress<string>(f => LibraryStatus.Text = "Importing… " + Path.GetFileName(f));
        try
        {
            SetStatus("Importing the folder…");
            int changed = await _library.ScanAsync(new[] { req.Folder }, req.Options, progress);
            SetStatus($"Import finished: {changed} track(s) added, updated or removed.");
            CategoriesChanged();
            RefreshFolderChecks();
        }
        catch (Exception ex) { SetStatus("Import failed: " + ex.Message, true); }
    }

    private void LibraryCategories_Click(object? sender, RoutedEventArgs e) => OpenSettings("categories");

    // =================================================================== auto mode

    private void AutoTick()
    {
        try { _auto.Tick(DateTime.Now); }
        catch (Exception ex) { SetStatus("Auto mode error: " + ex.Message, true); }
        ShowAutoStatus();
    }

    /// <summary>What auto mode is doing, in the AUTO button's tip (the On-air card's top line says where the song on air came from).</summary>
    private void ShowAutoStatus()
        => ToolTip.SetTip(AutoButton, _auto.Enabled ? _auto.Status + "\nPress to switch auto mode off."
                                                    : "Auto mode: the player follows the day log made from your clocks");

    private void UpdateAutoButton()
    {
        if (_auto.Enabled) AutoButton.Theme = Ui.Theme("PrimaryButton");
        else AutoButton.ClearValue(ThemeProperty);
        AutoButton.Content = _auto.Enabled ? "AUTO ON" : "AUTO";
    }

    private void Auto_Click(object? sender, RoutedEventArgs e)
    {
        if (_auto.Enabled)
        {
            _auto.Disable();
            UpdateAutoButton();
            ShowAutoStatus();
            return;
        }

        if (!_dayLogs.Exists(DateTime.Today) && _program.Data.Clocks.Count == 0)
        {
            Ui.Info(this, "There is nothing to play yet: no clocks have been made.\nOpen Auto program, make a clock, give it hours in the Week tab, then switch AUTO on.");
            AutoProgram_Click(sender, e);
            return;
        }

        bool clear = false;
        if (_playlist.Items.Any(i => !i.IsPlayed && !i.IsCurrent))
        {
            int r = Ui.Choose(this,
                "Auto mode plays the day log.\n\nSome tracks are still waiting in the playlist. Remove them so that only the log plays, or keep them and let them play first?",
                new[] { "Remove them", "Keep them", "Cancel" });
            if (r < 0 || r == 2) return;
            clear = r == 0;
        }
        _auto.Enable(DateTime.Now, clear);
        UpdateAutoButton();
    }

    /// <summary>
    /// A folder that fills a category of the database: its new files are read into the library (they go into the category by themselves).
    /// A folder outside the library folders becomes one, so that later scans find its new files too.
    /// </summary>
    private async Task<int> ReadDatabaseFolder(string folder, IProgress<string> progress)
    {
        folder = Path.TrimEndingDirectorySeparator(folder);
        if (!LibraryRoots.Any(r => CategoryMatch.IsIn(r, Path.Combine(folder, "x"))))
        {
            FolderList.ItemsSource = LibraryRoots.Append(folder).ToList();
            Options_Click(this, new RoutedEventArgs());
        }
        int changed = await _library.ScanAsync(new[] { folder }, progress);
        if (changed > 0) CategoriesChanged();
        RefreshFolderChecks();
        return changed;
    }

    private void AutoProgram_Click(object? sender, RoutedEventArgs e)
    {
        if (_autoWindow is { IsVisible: true }) { _autoWindow.Activate(); return; }
        if (!OpOk(OperatorArea.AutoProgram, "Auto program is locked. Type the PIN to open it.")) return;     // (the operator lock)
        AutoTabDrop();                          // (one place at a time: its tab says where it is, and shows it again when the window closes)
        var view = MakeAutoView(inTab: false);
        _autoWindow = new AutoProgramWindow(this, view);
        _autoWindow.Closed += (_, _) => { _vis.Visibility.Changed -= view.ShowHideChanged; _autoWindow = null; RefreshCategoryFilter(); RefreshAutoToday(); AutoTabUi(); };
        Ui.Show(_autoWindow, this);             // (WPF: Owner = this, then Show)
        AutoTabUi();
    }

    /// <summary>The Auto program, joined to the library and to Settings › Show / hide: for its window, or for the tab of a box.</summary>
    private AutoProgramView MakeAutoView(bool inTab)
    {
        var view = new AutoProgramView(this, _library, _program, _dayLogs, _auto, _playlist, inTab);
        _vis.AddGrid(view.DayLogGrid, "autolog", "Columns — Auto program day log");
        _vis.AddGrid(view.DatabaseGrid, "autodatabase", "Columns — Auto program database");
        view.Connect(() => LibraryRoots.ToList(), ReadDatabaseFolder, () => CategoriesChanged());
        var keys = AutoProgramView.ShowHideOptions.ToDictionary(o => o, o => _vis.AddExtra("Auto program", o));
        view.Hidden = o => keys.TryGetValue(o, out var k) && _vis.Visibility.IsHidden(k);
        view.ShowHideChanged();                 // (it was built before it knew the choices)
        _vis.Visibility.Changed += view.ShowHideChanged;
        return view;
    }

    /// <summary>Pressing Stop is a decision by the operator: switch auto mode off so it does not start the next track by itself.</summary>
    private void SwitchAutoOffForStop()
    {
        if (!_auto.Enabled) return;
        _auto.Disable();
        UpdateAutoButton();
        ShowAutoStatus();
        SetStatus("Auto mode switched off because playback was stopped.");
    }

    // =================================================================== exit lock

    private void AskToExit()
    {
        if (_exitPromptOpen) return;
        _exitPromptOpen = true;
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                bool ok = CodeDialog.Verify(this, _exitLock, $"Close {AppSettings.AppName}",
                    "The player is locked. Type the exit code to close it.", "Close the player", m => _log.LogSystem(m));
                if (ok)
                {
                    _exitAuthorized = true;
                    Close();
                }
                else _log.LogSystem("Closing was cancelled at the exit code");
            }
            finally
            {
                _exitPromptOpen = false;
                if (!_windowClosed) InstallNowDropped();
            }
        });
    }

    /// <summary>Windows is shutting down or logging off (WPF: Application.SessionEnding): refused while the exit lock is on, if chosen.</summary>
    private void OnSessionEnding(object? sender, ShutdownRequestedEventArgs e)
    {
        if (!_exitLock.IsEnabled || _exitAuthorized || !_settings.ExitLockBlocksShutdown) return;
        e.Cancel = true;
        _log.LogSystem("Windows shutdown / log off was refused: the exit lock is on");
    }

    private void RefreshExitLockUi()
    {
        bool on = _exitLock.IsEnabled;
        // MAC: a Mac closes a program with the red button, Cmd+Q or the Dock, and stops it with Force Quit (no Task Manager)
        ExitLockStatus.Text = on
            ? (Ui.IsMac
                ? "The exit lock is ON: closing the player (the close button, ⌘Q, the Dock) asks for the code. " +
                  "If the code is lost, the player can only be stopped with Force Quit (⌥⌘⎋)."
                : "The exit lock is ON: closing the player (X button, Alt+F4, taskbar) asks for the code. " +
                  "If the code is lost, the player can only be stopped from Task Manager.")
            : "The exit lock is off. Turn it on and the player cannot be closed without a code.";
        ExitSetButton.Content = on ? "Change exit code…" : "Set exit code…";
        ExitOffButton.IsEnabled = on;
        ExitBlockShutdownCheck.IsEnabled = on;
    }

    private void ExitSet_Click(object? sender, RoutedEventArgs e)
    {
        if (_exitLock.IsEnabled &&
            !CodeDialog.Verify(this, _exitLock, "Change the exit code", "Type the current exit code first.", "Continue", m => _log.LogSystem(m)))
            return;

        var code = CodeDialog.AskNew(this, _exitLock.IsEnabled ? "Change the exit code" : "Set the exit code",
            "From now on the player can only be closed by typing this code.");
        if (code == null) return;

        _exitLock.SetCode(code);
        _settings.Save();
        RefreshExitLockUi();
        _log.LogSystem("Exit code was set or changed");
        SetStatus("The exit lock is on.");
    }

    private void ExitOff_Click(object? sender, RoutedEventArgs e)
    {
        if (!_exitLock.IsEnabled) return;
        if (!CodeDialog.Verify(this, _exitLock, "Turn off the exit lock", "Type the exit code to turn the lock off.", "Turn off", m => _log.LogSystem(m)))
            return;
        _exitLock.Clear();
        _settings.Save();
        RefreshExitLockUi();
        _log.LogSystem("Exit lock was turned off");
        SetStatus("The exit lock is off.");
    }

    // =================================================================== show / hide, station name

    private void ShowHide_Click(object? sender, RoutedEventArgs e) => _vis.ShowOptions();

    private void StationName_LostFocus(object? sender, RoutedEventArgs e)
    {
        var name = (StationNameBox.Text ?? "").Trim();
        if (name == _settings.StationName) return;
        _settings.StationName = name;
        _settings.Save();
        RefreshStationBrand();
        Title = _engine.Current != null && _playlist.CurrentItem != null
            ? $"{_playlist.CurrentItem.Info.DisplayName} — {_settings.DisplayName}"
            : _settings.DisplayName;
        SetStatus($"Station name set: {_settings.DisplayName}");
    }
}
