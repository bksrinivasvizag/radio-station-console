using RadioPlayer.Controls;
using System.Globalization;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// The Jazler-style programming: clocks (hourly templates), the weekly grid that says which clock runs in which hour,
/// the compiled day logs, and the scheduler's separation rules. It is shown in its own window (<see cref="AutoProgramWindow"/>)
/// or in a tab of box 1 or box 2. What a small box needs (parts one above the other, a ⋯ menu for the buttons used less) is only
/// for the tab: the window always looks the same.
/// </summary>
public sealed partial class AutoProgramView : UserControl
{
    private static readonly TrackKind[] Kinds = { TrackKind.Song, TrackKind.Jingle, TrackKind.Sweeper, TrackKind.VoiceTrack };
    private static readonly string[] Palette = { "#3A6EA5", "#2F8F6B", "#A5673A", "#8A4FA3", "#A33A5C", "#6B8F2F", "#3A9AA5", "#A59A3A" };
    private static readonly string[] DayNames = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };

    private readonly Window _owner;
    /// <summary>The window it is in now (its own, or the player's): its questions open above that one.</summary>
    private Window Win => TopLevel.GetTopLevel(this) as Window ?? _owner;
    private readonly LibraryService _lib;
    private readonly ProgramStore _store;
    private readonly DayLogStore _logs;
    private readonly AutoProgramRunner _runner;
    private readonly PlaylistController _playlist;

    private ProgramData Data => _store.Data;
    private List<Category> _cats = new();
    private CategoryTree _tree = new(Array.Empty<Category>());
    private DatabaseTab? _database;
    private TabItem _databaseTab = null!;
    private TabControl _tabs = null!;
    private IReadOnlyList<CategoryList> _lists = Array.Empty<CategoryList>();

    private readonly TextBlock _status = Ui.Text("", muted: true, size: 12);
    private readonly Border _statusBar;

    /// <param name="owner">The player's window.</param>
    /// <param name="inTab">For a tab of a box; false: for its own window.</param>
    public AutoProgramView(Window owner, LibraryService lib, ProgramStore store, DayLogStore logs, AutoProgramRunner runner, PlaylistController playlist, bool inTab)
    {
        _owner = owner;
        _lib = lib;
        _store = store;
        _logs = logs;
        _runner = runner;
        _playlist = playlist;
        _inTab = inTab;
        RefreshCats();
        MigrateClocks();

        var tabs = _tabs = new TabControl();
        // (the names of its pages go on in a second row by themselves, and leave room for the two buttons in the corner)
        if (inTab) tabs.TemplateApplied += (_, e) => { if (e.NameScope.Find<ItemsPresenter>("PART_ItemsPresenter") is { } names) names.Margin = new Thickness(0, 0, 64, 0); };
        else tabs.Margin = new Thickness(10, 10, 10, 0);
        tabs.Items.Add(new TabItem { Header = "Day log", Content = BuildDayTab() });
        _database = new DatabaseTab(() => Win, lib, Say, inTab) { UsedInClocks = ids => Data.Uses(ids), FoldersHidden = () => Hidden(OptDbFolders) };
        _database.ToPlaylist = lines => _playlist.AddAsync(lines, -1, "Database");
        _databaseTab = new TabItem { Header = "Database", Content = _database.View };
        tabs.Items.Add(_databaseTab);
        tabs.Items.Add(new TabItem { Header = "Clocks", Content = BuildClocksTab() });
        tabs.Items.Add(new TabItem { Header = "Category rules", Content = BuildRulesTab() });
        tabs.Items.Add(new TabItem { Header = "Week", Content = BuildWeekTab() });
        tabs.Items.Add(new TabItem { Header = "Settings", Content = BuildSettingsTab() });

        var root = new DockPanel();
        _statusBar = new Border { Padding = new Thickness(16, 6, 16, 8), BorderThickness = new Thickness(0, 1, 0, 0), Child = _status };
        _statusBar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(_statusBar, Dock.Bottom);
        root.Children.Add(_statusBar);
        root.Children.Add(tabs);
        Content = root;
        if (!inTab)
        {
            SizeChanged += (_, e) => FitWeek(e.NewSize.Width);
            return;
        }
        foreach (var t in tabs.Items.OfType<TabItem>()) t.Padding = new Thickness(8, 6, 8, 6);
        _statusBar.Padding = new Thickness(8, 4, 8, 4);
        ShowStatusBar();
        SizeChanged += (_, e) => Arrange(e.NewSize.Width);
    }

    // ===================================================================== a tab of a box: less room than a window

    /// <summary>Below this width two parts that stand side by side go one above the other, and the buttons used less go into a ⋯ menu.</summary>
    private const double NarrowBelow = 760;
    private readonly bool _inTab;
    private bool _narrow;

    /// <summary>Its page (Day log, Database…), so that the tab and the window can go on where the other one was.</summary>
    public int Page { get => _tabs.SelectedIndex; set { if (value >= 0 && value < _tabs.Items.Count && (value != 1 || !Hidden(OptDatabase))) _tabs.SelectedIndex = value; } }

    /// <summary>In a tab the line of words at the bottom takes room only while it says something.</summary>
    private void ShowStatusBar()
    {
        if (_inTab) _statusBar.IsVisible = !string.IsNullOrEmpty(_status.Text);
    }

    private double LabelWidth => _narrow ? 74 : 110;

    private void Arrange(double width)
    {
        bool narrow = width < NarrowBelow;
        if (narrow != _narrow)
        {
            _narrow = narrow;
            foreach (var b in _dayMore) b.IsVisible = !(narrow);
            _dayMenu.IsVisible = narrow;
            _clockParts.Stack(narrow);
            _clockList.MinHeight = narrow ? 50 : 200;
            foreach (var row in _clockRows) row.ColumnDefinitions[0].Width = new GridLength(LabelWidth);
            _fillRow.ColumnDefinitions[0].Width = new GridLength(narrow ? 0 : 110);
            _database!.Stack(narrow);
            StackWeekLists(narrow);
            BuildLineEditor();
        }
        double label = narrow ? Math.Clamp(width - 140, 80, 260) : 260;
        foreach (var (row, hint) in _settingRows)
        {
            row.ColumnDefinitions[0].Width = new GridLength(label);
            hint.Margin = new Thickness(narrow ? 0 : 260, 0, 0, 10);
        }
        _database!.SearchUnder(width < 480);
        FitWeek(width);
    }

    /// <summary>The hours of the week are as wide as the place allows.</summary>
    private void FitWeek(double width)
    {
        double hour = Math.Clamp(Math.Floor((width - (_inTab ? 72 : 92)) / 24), _inTab ? 12 : 30, _inTab ? 38 : 46);
        if (hour != _hourWidth) { _hourWidth = hour; SizeWeek(); }
    }

    /// <summary>It comes on screen again, midnight passed, or AUTO made a log: a log of today follows the day, and a log that was made again is read again.</summary>
    public void Follow()
    {
        if (!_createButton.IsEnabled || _dateBox.IsKeyboardFocusWithin) return;            // (a log is being made, or a date is being typed)
        var today = DateTime.Today;
        bool follow = _today != today && SelectedDate == _today;
        _today = today;
        if (follow) _dateBox.Text = today.ToString("yyyy-MM-dd");
        if (follow || _logs.Written(SelectedDate) != _logWritten) LoadDay();
    }

    /// <summary>It comes on screen again: songs that came into the library meanwhile are in the Database tab.</summary>
    public void ShownAgain()
    {
        Follow();
        _database?.Follow();
    }

    /// <summary>Keeps what is still being typed (the player closes, or another tab comes over it).</summary>
    public void SaveNow()
    {
        if (IsKeyboardFocusWithin) TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();        // (a field saves when it is left)
        _saveTimer.Stop();
        _store.Save();
    }

    // ===================================================================== helpers

    private void RefreshCats()
    {
        _tree = _lib.GetCategoryTree();
        _cats = _tree.Rows.Select(r => r.Category).ToList();
        _lists = _lib.GetCategoryLists();
    }

    /// <summary>The database or Settings › Categories changed a list or a value: the clock lines and rules show the new names.</summary>
    public void CategoriesChanged()
    {
        RefreshCats();
        if (_clockList != null) LoadClockIntoEditor(keepLine: true);
        RefreshRulesTab();
        _database?.Refresh();
    }

    // ---- what the database tab needs from the main window

    /// <summary>The songs of the Database tab (its columns can be chosen with a right-click on its header).</summary>
    public DataGrid DatabaseGrid => _database!.Grid;

    /// <param name="folders">The library folders.</param>
    /// <param name="read">Looks for new files in a folder, and adds it to the library folders when it is in none.</param>
    /// <param name="changed">Tells the main window that the categories changed (it calls <see cref="CategoriesChanged"/>).</param>
    public void Connect(Func<IReadOnlyList<string>> folders, Func<string, IProgress<string>, Task<int>> read, Action changed)
    {
        _folders = folders;
        _database!.LibraryFolders = folders;
        _database.ReadFolder = read;
        _database.Changed = changed;
        if (_clockList != null) RefreshSlots(_slotList.SelectedIndex);
    }

    private Func<IReadOnlyList<string>> _folders = () => Array.Empty<string>();

    /// <param name="category">The category to show (0: all of them).</param>
    public void OpenDatabase(TrackKind kind = TrackKind.Song, int list = 1, int category = 0)
    {
        _database!.Go(kind, list);
        if (category != 0) _database.Refresh(category.ToString());
        _tabs.SelectedItem = _databaseTab;
    }

    private string CatName(int id) => id == 0 ? "any category" : _tree.PathOf(id) is { Length: > 0 } n ? n : $"#{id}";

    private static string KindName(TrackKind k) => LibraryDialogs.KindName(k);

    private static string KindOne(TrackKind k) => k switch
    {
        TrackKind.Song => "Song",
        TrackKind.Jingle => "Jingle",
        TrackKind.Sweeper => "Sweeper",
        _ => "Voice track"
    };

    /// <summary>Short label for a week cell: initials of the words ("Morning Show" → "MS", "Clock 2" → "C2"), or the first letters of a single word.</summary>
    private static string Short(string name)
    {
        var words = name.Split(new[] { ' ', '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return "";
        if (words.Length == 1) return new string(words[0].Take(3).ToArray());
        return new string(words.Select(w => char.ToUpperInvariant(w[0])).Take(3).ToArray());
    }

    private static IBrush Hex(string hex)
    {
        try { return Brush.Parse(hex); }
        catch { return Brushes.Gray; }
    }

    private static TextBox Num(string text, double width = 60) => new() { Text = text, Width = width, HorizontalAlignment = HorizontalAlignment.Left };

    private void Say(string text, bool error = false)
    {
        _status.Text = text;
        _status.SetResourceReference(TextBlock.ForegroundProperty, error ? "DangerBrush" : "MutedBrush");
        ShowStatusBar();
    }

    private static T InCell<T>(Grid g, T el, int col, int row = 0) where T : Control
    {
        Grid.SetColumn(el, col);
        Grid.SetRow(el, row);
        g.Children.Add(el);
        return el;
    }

    // ===================================================================== tab 1: day log

    private sealed record Row(string Time, string Artist, string Title, string Category, string Clock, string Length, string Flag);

    private DayLog? _log;
    private DateTime? _logWritten;                  // when the file of the shown log was written
    private DateTime _today = DateTime.Today;
    private Button[] _dayMore = Array.Empty<Button>();
    private Button _dayMenu = null!;
    private TextBox _dateBox = null!;
    private TextBlock _dayInfo = null!;
    private DataGrid _entryGrid = null!;
    /// <summary>The list of the day log (its columns can be chosen with a right-click on its header).</summary>
    public DataGrid DayLogGrid => _entryGrid;
    private ListBox _creationList = null!;
    private ListBox _problemList = null!;
    private TabItem _problemTab = null!;
    private Button _createButton = null!;
    private Button _createNowButton = null!;

    private DateTime SelectedDate
        => DateTime.TryParseExact((_dateBox.Text ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.Date : DateTime.Today;

    private Control BuildDayTab()
    {
        _dateBox = new TextBox { Text = DateTime.Today.ToString("yyyy-MM-dd"), Width = 110 };
        _dateBox.LostFocus += (_, _) => LoadDay();
        _dateBox.AddHandler(InputElement.KeyDownEvent, (_, e) => { if (e.Key == Key.Enter) LoadDay(); }, RoutingStrategies.Tunnel);
        void Shift(int days) { _dateBox.Text = SelectedDate.AddDays(days).ToString("yyyy-MM-dd"); LoadDay(); }

        _createButton = Ui.Button("Create day", async (_, _) => await CreateDayAsync(0), primary: true);
        ToolTip.SetTip(_createButton, "Make the whole day's log from the weekly clocks");
        _createNowButton = Ui.Button("Re-create from this hour", async (_, _) => await CreateDayAsync(DateTime.Now.Hour));
        ToolTip.SetTip(_createNowButton, "Keep what is already scheduled before the current hour and make the rest again");

        var top = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        top.Children.Add(Ui.Button("◀", (_, _) => Shift(-1)));
        top.Children.Add(_dateBox);
        top.Children.Add(new Border { Width = 6 });
        top.Children.Add(Ui.Button("▶", (_, _) => Shift(1)));
        top.Children.Add(Ui.Button("Today", (_, _) => { _dateBox.Text = DateTime.Today.ToString("yyyy-MM-dd"); LoadDay(); }));
        top.Children.Add(new Border { Width = 14 });
        top.Children.Add(_createButton);
        _dayMore = new[]
        {
            _createNowButton,
            Ui.Button("Load into playlist…", (_, _) => LoadIntoPlaylist()),
            Ui.Button("Delete log", (_, _) => DeleteLog()),
            Ui.Button("Clean up old logs…", (_, _) => CleanUp())
        };
        foreach (var b in _dayMore) top.Children.Add(b);
        _dayMenu = CategoryUi.MoreButton(() => _dayMore);
        _dayMenu.IsVisible = false;             // (shown in a narrow box, instead of those four)
        if (_inTab) top.Children.Add(_dayMenu);
        if (_inTab) foreach (var b in top.Children.OfType<Control>()) b.Margin = new Thickness(0, 0, b is Button ? 6 : 0, 4);       // (in a box they go on in a second row)

        _dayInfo = Ui.Text("", muted: true, size: 12);
        _dayInfo.Margin = new Thickness(2, 0, 0, 6);

        _entryGrid = new DataGrid { IsReadOnly = true, AutoGenerateColumns = false, SelectionMode = DataGridSelectionMode.Extended };
        // (least: in a box these columns stay readable, and the list scrolls sideways)
        void Col(string header, string path, double width, double least = 0)
            => _entryGrid.Columns.Add(new DataGridTextColumn
            {
                Header = header,
                Binding = new Binding(path, BindingMode.OneWay),
                MinWidth = _inTab && least > 0 ? least : 20,
                Width = least > 0 ? new DataGridLength(width, DataGridLengthUnitType.Star) : new DataGridLength(width)
            });
        Col("Time", nameof(Row.Time), 78);
        Col("Artist", nameof(Row.Artist), 1.1, 90);
        Col("Title", nameof(Row.Title), 1.6, 130);
        Col("Category", nameof(Row.Category), 0.9, 90);
        Col("Clock", nameof(Row.Clock), 0.8, 70);
        Col("Length", nameof(Row.Length), 72);
        Col("Note", nameof(Row.Flag), 70);

        // MAC: Consolas is a Windows font; Menlo is the Mac's fixed-width font
        _creationList = new ListBox { FontFamily = new FontFamily("Menlo, Consolas, monospace"), FontSize = 12 };
        _problemList = new ListBox { FontFamily = new FontFamily("Menlo, Consolas, monospace"), FontSize = 12 };
        _problemTab = new TabItem { Header = "Problems", Content = _problemList };
        var logs = new TabControl();
        logs.Items.Add(new TabItem { Header = "Creation log", Content = _creationList });
        logs.Items.Add(_problemTab);

        var grid = new Grid { Margin = new Thickness(8) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.4, GridUnitType.Star), MinHeight = 90 });
        InCell(grid, top, 0, 0);
        InCell(grid, _dayInfo, 0, 1);
        InCell(grid, _entryGrid, 0, 2);
        InCell(grid, logs, 0, 4);

        LoadDay();
        return grid;
    }

    private void LoadDay()
    {
        var date = SelectedDate;
        _dateBox.Text = date.ToString("yyyy-MM-dd");
        _log = _logs.Load(date);
        ShowLog();
    }

    private void ShowLog()
    {
        _logWritten = _logs.Written(SelectedDate);
        if (_log == null)
        {
            _entryGrid.ItemsSource = null;
            _creationList.ItemsSource = null;
            _problemList.ItemsSource = null;
            _problemTab.Header = "Problems";
            _dayInfo.Text = $"{SelectedDate:dddd d MMMM yyyy}: there is no log yet. Press Create day.";
            return;
        }
        _entryGrid.ItemsSource = _log.Entries.Select(e => new Row(
            e.PlannedStart.ToString("HH:mm:ss"), e.Artist, e.Title, e.Category, e.ClockName,
            TimeSpan.FromSeconds(e.DurationSeconds).ToString(@"m\:ss"), e.Note)).ToList();
        _creationList.ItemsSource = _log.Creation;
        _problemList.ItemsSource = _log.Problems;
        _problemTab.Header = _log.Problems.Count == 0 ? "Problems" : $"Problems ({_log.Problems.Count})";
        string span = _log.Entries.Count == 0 ? " (no clock on this day: the Week page gives it one)" : $" in {_log.TimesWords()}";
        int relaxed = _log.Entries.Count(e => e.Relaxed);
        _dayInfo.Text = $"{_log.Date:dddd d MMMM yyyy}: {_log.Entries.Count} tracks{span}. " +
                        (relaxed > 0 ? $"{relaxed} of them break a separation rule (see Problems). " : "") +
                        $"Created {_log.CreatedAt:d MMM HH:mm}.";
    }

    private async Task CreateDayAsync(int fromHour)
    {
        var date = SelectedDate;
        if (fromHour == 0 && _logs.Exists(date) && !Ui.Confirm(Win, "A log for this day exists. Replace it with a new one?")) return;
        if (fromHour > 0 && date != DateTime.Today) { Ui.Info(Win, "Re-creating from this hour only makes sense for today."); return; }
        if (Data.Clocks.Count == 0) { Ui.Info(Win, "Make a clock first (Clocks tab) and give it hours in the Week tab."); return; }

        _createButton.IsEnabled = _createNowButton.IsEnabled = false;
        Say("Creating the log… this can take a few seconds for a big library.");
        try
        {
            _log = await _runner.CreateLogAsync(date, fromHour);
            // if auto mode is following this very day, make it pick the new log up
            if (_runner.Enabled && _runner.Log?.Date == date) _runner.Reload(DateTime.Now);
            ShowLog();
            Say($"Log created: {_log.Entries.Count} tracks, {_log.Problems.Count} problem(s) to look at.", _log.Problems.Count > 0);
        }
        catch (Exception ex) { Say("Could not create the log: " + ex.Message, true); }
        finally { _createButton.IsEnabled = _createNowButton.IsEnabled = true; }
    }

    private void DeleteLog()
    {
        if (_log == null) return;
        if (!Ui.Confirm(Win, $"Delete the log for {_log.Date:d MMMM yyyy}?")) return;
        _logs.Delete(_log.Date);
        _log = null;
        ShowLog();
        Say("Log deleted.");
    }

    private void CleanUp()
    {
        var days = PromptWindow.Ask(Win, "Clean up old logs", "Delete day logs older than how many days?", "30");
        if (!int.TryParse(days, out int n) || n < 1) return;
        int removed = _logs.CleanUp(DateTime.Today.AddDays(-n));
        Say($"{removed} old log(s) removed.");
        LoadDay();
    }

    private void LoadIntoPlaylist()
    {
        if (_log == null || _log.Entries.Count == 0) { Ui.Info(Win, "There is no log to load."); return; }
        var entries = _log.Entries.Where(e => _log.Date != DateTime.Today || e.PlannedEnd > DateTime.Now).ToList();
        int r = Ui.Choose(Win, $"Put {entries.Count} track(s) of this log into the playlist?",
            new[] { "Replace the playlist", "Add to the end", "Cancel" });
        if (r < 0 || r == 2) return;
        if (r == 0) _playlist.Clear();
        string mode = $"Day log {_log.Date:d MMM}";
        foreach (var e in entries.Where(e => File.Exists(e.Path)))
            _playlist.AddTracks(new[] { new TrackInfo
            {
                Path = e.Path, Title = e.Title, Artist = e.Artist, Duration = TimeSpan.FromSeconds(e.DurationSeconds)
            } }, AutoProgramRunner.SourceOf(e, mode));
        Say($"{entries.Count} track(s) are in the playlist.");
    }

    // ===================================================================== tab 2: clocks

    // Settings › Show / hide (group "Auto program"): parts of the line editor and the rules
    public const string OptCount = "Clock line: how many tracks match";
    public const string OptSummary = "Clock line: the sentence that sums it up";
    public const string OptBackup = "Clock line: If none fits and Backup";
    public const string OptRuleOptions = "Category rules: the options under each rule";
    public const string OptFolder = "Clock line: choose by folder";
    public const string OptDatabase = "The Database tab";
    public const string OptDbFolders = "Database: the folders that fill a category";
    public static readonly string[] ShowHideOptions = { OptDatabase, OptDbFolders, OptFolder, OptCount, OptSummary, OptBackup, OptRuleOptions };
    /// <summary>True when the part with this label is hidden in Settings › Show / hide.</summary>
    public Func<string, bool> Hidden { get; set; } = _ => false;

    /// <summary>A choice changed in Settings › Show / hide: draw the line editor and the rules again.</summary>
    public void ShowHideChanged()
    {
        if (_clockList == null) return;
        BuildLineEditor();
        RefreshRulesTab();
        bool hide = Hidden(OptDatabase);
        if (hide && _tabs.SelectedItem == _databaseTab) _tabs.SelectedIndex = 0;
        _databaseTab.IsVisible = !(hide);
        _database?.Refresh();
    }

    private ListBox _clockList = null!;
    private TextBox _clockName = null!;
    private TextBox _clockColor = null!;
    private CheckBox _fillHour = null!;
    private ListBox _slotList = null!;
    private TextBlock _validation = null!;
    private bool _loadingClock;
    private bool _syncingList;   // true while an item's text is being replaced, so the selection change is ignored
    private StackPanel _clockEditor = null!;
    private TwoParts _clockParts = null!;
    private Grid[] _clockRows = Array.Empty<Grid>();
    private Grid _fillRow = null!;
    private Border _lineCard = null!;
    private TextBlock? _countText;
    private TextBlock? _summaryText;
    private readonly DispatcherTimer _countTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private int _countVersion;

    private Clock? CurrentClock => _clockList.SelectedItem is ComboItem<Clock> ci ? ci.Value : null;
    private ClockSlot? CurrentSlot => CurrentClock is { } c && _slotList.SelectedIndex >= 0 && _slotList.SelectedIndex < c.Slots.Count ? c.Slots[_slotList.SelectedIndex] : null;

    private string ListName(int list) => CategoryUi.ListName(_lists, list);
    private static int ListOf(Category c) => c.Kind == TrackKind.Song ? c.List : 1;

    /// <summary>"Type: Talk / class" (songs), or the name alone (other kinds).</summary>
    private string CatLabel(int id)
    {
        var c = _cats.FirstOrDefault(x => x.Id == id);
        if (c == null) return id == 0 ? "" : $"#{id}";
        return c.Kind == TrackKind.Song ? $"{ListName(c.List)}: {CatName(id)}" : CatName(id);
    }

    private string FolderName(string folder) => LibraryFolderTree.ShortName(folder, _folders());

    /// <summary>A folder that is in none of the library folders is read into the library, so that the line can play its files.</summary>
    private async void ReadNew(IEnumerable<string> folders)
    {
        foreach (var f in folders)
            if (!_folders().Any(r => CategoryMatch.IsIn(r, System.IO.Path.Combine(f, "x"))) && System.IO.Directory.Exists(f) && !await _database!.Read(f)) return;
    }

    private static string JoinOr(IEnumerable<string> parts)
    {
        var l = parts.ToList();
        return l.Count <= 1 ? string.Concat(l) : string.Join(", ", l.Take(l.Count - 1)) + " or " + l[^1];
    }

    private static string JoinAnd(IEnumerable<string> parts)
    {
        var l = parts.ToList();
        return l.Count <= 1 ? string.Concat(l) : string.Join(", ", l.Take(l.Count - 1)) + " and " + l[^1];
    }

    private static IEnumerable<int> ListNumbers(TrackKind kind) => kind == TrackKind.Song ? Enumerable.Range(1, CategoryList.Count) : new[] { 1 };

    /// <summary>"Type is Song or Festival", "Voice is not No voice": one part per list that asks for something.</summary>
    private List<string> MatchParts(TrackKind kind, CategoryMatch? m)
    {
        var parts = new List<string>();
        if (m == null) return parts;
        foreach (int list in ListNumbers(kind))
        {
            var lm = m.Lists.FirstOrDefault(l => l.List == list);
            if (lm == null || lm.Mode == MatchMode.Any || lm.Ids.Count == 0) continue;
            string name = kind == TrackKind.Song ? ListName(list) : "Category";
            string vals = JoinOr(lm.Ids.Select(CatName));
            parts.Add(lm.Mode == MatchMode.OneOf ? $"{name} is {vals}" : $"{name} is not {vals}");
        }
        if (m.FolderMode != MatchMode.Any && m.Folders.Count > 0)
            parts.Add((m.FolderMode == MatchMode.OneOf ? "folder is " : "folder is not ") + JoinOr(m.Folders.Select(FolderName)));
        return parts;
    }

    /// <summary>"Plays a song whose Type is Song or Festival, Language is Telugu and Voice is not No voice."</summary>
    private string MatchSentence(TrackKind kind, CategoryMatch? m, string verb = "Plays")
    {
        var parts = MatchParts(kind, m);
        string a = KindOne(kind).ToLowerInvariant();
        return parts.Count == 0 ? $"{verb} any {a}." : $"{verb} a {a} whose {JoinAnd(parts)}.";
    }

    private string BackupText(ClockSlot s)
    {
        string a = KindOne(s.Kind).ToLowerInvariant();
        if (s.BackupMatch != null)
        {
            var parts = MatchParts(s.Kind, s.BackupMatch);
            return parts.Count == 0 ? $"Any {a}" : $"A {a} whose {JoinAnd(parts)}";
        }
        return s.BackupCategoryId != 0 ? $"A {a} from {CatLabel(s.BackupCategoryId)}" : "None";
    }

    private string DescribeSlot(ClockSlot s)
    {
        string a = KindOne(s.Kind).ToLowerInvariant();
        string text = s.Type switch
        {
            SlotType.Matching => MatchParts(s.Kind, s.Match) is { Count: > 0 } parts ? $"{KindOne(s.Kind)}: {string.Join(" · ", parts)}" : $"Any {a}",
            SlotType.FromCategory => $"{KindOne(s.Kind)} from {CatName(s.CategoryId)}",
            SlotType.FromArtist => $"{KindOne(s.Kind)} by {(string.IsNullOrWhiteSpace(s.Artist) ? "(no artist)" : s.Artist)}",
            SlotType.AnyTrack => $"Any {a}",
            SlotType.SpecificTrack => $"File: {(s.Path.Length == 0 ? "(none)" : System.IO.Path.GetFileName(s.Path))}",
            _ => $"Playlist: {(s.Path.Length == 0 ? "(none)" : System.IO.Path.GetFileName(s.Path))}"
        };
        if (s.BackupMatch != null || s.BackupCategoryId != 0) text += $"   (backup: {BackupText(s)})";
        return text;
    }

    private static string PlayText(SlotType t, TrackKind k)
    {
        string a = KindOne(k).ToLowerInvariant();
        return t switch
        {
            SlotType.Matching => $"A {a} from the database or a folder",
            SlotType.AnyTrack => $"Any {a}",
            SlotType.FromArtist => $"A {a} by an artist",
            SlotType.SpecificTrack => "One chosen track",
            _ => "A playlist"
        };
    }

    /// <summary>
    /// Older clocks: lines "from a category" become lines that match the lists, a backup category becomes a backup match,
    /// and rules kept inside a clock move to the Category rules tab (for that clock).
    /// </summary>
    private void MigrateClocks()
    {
        bool changed = Data.MoveClockRules();
        foreach (var s in Data.Clocks.SelectMany(c => c.Slots))
        {
            if (s.Type == SlotType.FromCategory && (s.CategoryId == 0 || _cats.Any(c => c.Id == s.CategoryId)))
            {
                ToMatching(s);
                changed = true;
            }
            if (s.BackupCategoryId != 0 && s.BackupMatch == null && _cats.FirstOrDefault(c => c.Id == s.BackupCategoryId) is { } cat)
            {
                s.BackupMatch = CategoryMatch.Of(ListOf(cat), cat.Id);
                s.BackupCategoryId = 0;
                changed = true;
            }
        }
        if (changed) _store.Save();
    }

    private void ToMatching(ClockSlot s)
    {
        var cat = _cats.FirstOrDefault(c => c.Id == s.CategoryId);
        s.Match = CategoryMatch.Of(cat == null ? 1 : ListOf(cat), cat?.Id ?? 0);
        s.Type = SlotType.Matching;
        s.CategoryId = 0;
    }

    private Control BuildClocksTab()
    {
        _clockList = new ListBox { MinHeight = 200, DisplayMemberBinding = new Binding(nameof(ComboItem<Clock>.Text)) };
        _clockList.SelectionChanged += (_, _) => LoadClockIntoEditor();

        var add = Ui.Button("New", (_, _) =>
        {
            var c = new Clock { Name = $"Clock {Data.Clocks.Count + 1}", Color = Palette[Data.Clocks.Count % Palette.Length] };
            Data.Clocks.Add(c);
            Save();
            RefreshClockList(c);
            RefreshRulesTab();
        }, primary: true);
        var dup = Ui.Button("Duplicate", (_, _) =>
        {
            if (CurrentClock is not { } c) return;
            var copy = c.Duplicate();
            Data.Clocks.Add(copy);
            foreach (var r in Data.Rules.Where(r => r.ClockId == c.Id).ToList())
                Data.Rules.Add(new ClockRule
                {
                    Type = r.Type, CategoryId = r.CategoryId, OtherCategoryId = r.OtherCategoryId, Count = r.Count,
                    JingleCancels = r.JingleCancels, Unbreakable = r.Unbreakable, ClockId = copy.Id
                });
            Save();
            RefreshClockList(copy);
            RefreshRulesTab();
        });
        var del = Ui.Button("Delete", (_, _) =>
        {
            if (CurrentClock is not { } c) return;
            int own = Data.Rules.Count(r => r.ClockId == c.Id);
            int programs = Data.Schedule.Programs.Count(x => x.ClockId == c.Id);
            if (!Ui.Confirm(Win, $"Delete the clock \"{c.Name}\"?\nHours that use it become empty in the week." +
                                  (programs > 0 ? $"\nIts {programs} program{(programs == 1 ? "" : "s")} in the Week tab {(programs == 1 ? "is" : "are")} deleted too." : "") +
                                  (own > 0 ? $"\nIts {own} category rule{(own == 1 ? "" : "s")} for this clock only {(own == 1 ? "is" : "are")} deleted too." : ""))) return;
            Data.Clocks.Remove(c);
            Data.Rules.RemoveAll(r => r.ClockId == c.Id);
            Data.Schedule.RemoveClock(c.Id);
            Save();
            RefreshClockList(null);
            RebuildWeek();
            RefreshRulesTab();
        });
        var left = new DockPanel { Margin = new Thickness(0, 0, 0, 0) };
        var leftButtons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        leftButtons.Children.Add(add);
        leftButtons.Children.Add(dup);
        leftButtons.Children.Add(del);
        DockPanel.SetDock(leftButtons, Dock.Bottom);
        left.Children.Add(leftButtons);
        left.Children.Add(_clockList);

        // ---- editor
        // (Avalonia raises TextChanged a moment after the text changed, also after the editor filled it in while _loadingClock was
        // set: only a text that differs from the clock's is taken)
        _clockName = new TextBox();
        _clockName.TextChanged += (_, _) =>
        {
            if (!_loadingClock && CurrentClock is { } c && c.Name != (_clockName.Text ?? "")) { c.Name = _clockName.Text ?? ""; SaveSoon(); RefreshClockList(c, keepEditor: true); }
        };
        _clockName.LostFocus += (_, _) => { RefreshRulesTab(); if (_ovClock != null) { RefreshPrograms(); RefreshOverrides(); } };   // (the new name in "Applies to", the programs and the dates)
        _clockColor = new TextBox { Width = 90, HorizontalAlignment = HorizontalAlignment.Left };
        _clockColor.TextChanged += (_, _) =>
        {
            if (!_loadingClock && CurrentClock is { } c && c.Color != (_clockColor.Text ?? "").Trim()) { c.Color = (_clockColor.Text ?? "").Trim(); SaveSoon(); RebuildWeek(); }
        };
        const string fill = "Repeat the lines until the time is full";
        _fillHour = new CheckBox { Content = _inTab ? CategoryUi.Text(fill) : fill, VerticalAlignment = VerticalAlignment.Center };
        _fillHour.Click += (_, _) => { if (!_loadingClock && CurrentClock is { } c) { c.FillHour = _fillHour.IsChecked == true; Save(); ShowValidation(); } };

        _slotList = new ListBox { MinHeight = 120, MaxHeight = 190 };
        _slotList.SelectionChanged += (_, _) => { if (!_syncingList) BuildLineEditor(); };
        var slotButtons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        slotButtons.Children.Add(Ui.Button("Add line", (_, _) => AddSlot(), primary: true));
        var copyLine = Ui.Button("Duplicate line", (_, _) => CopySlot());
        ToolTip.SetTip(copyLine, "Copies the chosen line with all its options and puts the copy under it. Press it again for one more.");
        slotButtons.Children.Add(copyLine);
        slotButtons.Children.Add(Ui.Button("Remove", (_, _) => RemoveSlot()));
        slotButtons.Children.Add(Ui.Button("↑", (_, _) => MoveSlot(-1)));
        slotButtons.Children.Add(Ui.Button("↓", (_, _) => MoveSlot(1)));
        if (_inTab) foreach (var b in slotButtons.Children.OfType<Button>().Concat(leftButtons.Children.OfType<Button>())) b.Margin = new Thickness(0, 0, 6, 4);

        _lineCard = CategoryUi.Card(new StackPanel(), new Thickness(0, 10, 0, 0));
        _lineCard.IsVisible = false;

        _validation = Ui.Text("", size: 12);
        _validation.SetResourceReference(TextBlock.ForegroundProperty, "WarnBrush");

        _clockEditor = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
        var nameRow = Ui.Row("Name", _clockName, 110);
        _clockEditor.Children.Add(nameRow);
        var colorBox = new StackPanel { Orientation = Orientation.Horizontal };
        colorBox.Children.Add(_clockColor);
        colorBox.Children.Add(_inTab ? new Info { Text = "The colour in the week grid, e.g. #3A6EA5" } : Ui.Text("   colour in the week grid, e.g. #3A6EA5", muted: true, size: 12));
        var colorRow = Ui.Row("Colour", colorBox, 110);
        _clockEditor.Children.Add(colorRow);
        _clockRows = new[] { nameRow, colorRow };
        _clockEditor.Children.Add(_fillRow = Ui.Row("", _fillHour, 110));
        _clockEditor.Children.Add(Ui.Caption("Lines, played in this order", 6));
        _clockEditor.Children.Add(_slotList);
        _clockEditor.Children.Add(slotButtons);
        _clockEditor.Children.Add(_lineCard);
        _clockEditor.Children.Add(Ui.Caption("Rules"));
        Info.AddTo(_clockEditor, "The category rules that keep the music varied (for every clock or one clock) are in the Category rules tab.");
        _clockEditor.Children.Add(Ui.Caption("Check"));
        _clockEditor.Children.Add(_validation);

        _countTimer.Tick += (_, _) => { _countTimer.Stop(); CountNow(); };

        var scroll = new ScrollViewer { Content = _clockEditor, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _clockParts = new TwoParts(left, scroll, firstWidth: 250, leastFirst: 160, leastSecond: 320, share: 0.3) { Margin = new Thickness(8) };

        RefreshClockList(Data.Clocks.FirstOrDefault());
        return _clockParts;
    }

    // ---------------------------------------------------------------- the line editor

    private void BuildLineEditor()
    {
        var s = CurrentSlot;
        _countText = null;
        _summaryText = null;
        _lineCard.IsVisible = s != null;
        if (s == null) return;
        bool lost = s.Type == SlotType.FromCategory && s.CategoryId != 0 && _cats.All(c => c.Id != s.CategoryId);
        if (s.Type == SlotType.FromCategory) ToMatching(s);

        var p = new StackPanel();
        if (lost)
        {
            var w = CategoryUi.Warn("This line played a category that was deleted. Choose below what it plays now.");
            w.Margin = new Thickness(0, 0, 0, 8);
            p.Children.Add(w);
        }
        var clock = CurrentClock;
        p.Children.Add(CategoryUi.Text($"Line {_slotList.SelectedIndex + 1}" + (clock != null ? $" · {clock.Name}" : ""), bold: true));
        p.Children.Add(new Border { Height = 8 });

        var kind = Ui.Combo(Kinds, s.Kind, KindName);
        var types = new[] { SlotType.Matching, SlotType.AnyTrack, SlotType.FromArtist, SlotType.SpecificTrack, SlotType.Playlist };
        var play = Ui.Combo(types, s.Type, t => PlayText(t, s.Kind));
        kind.SelectionChanged += (_, _) =>
        {
            var k = Ui.Picked<TrackKind>(kind);
            if (k == s.Kind) return;
            s.Kind = k;
            s.Match = s.Match is { } old ? new CategoryMatch { FolderMode = old.FolderMode, Folders = old.Folders } : null;      // (categories belong to one kind)
            s.BackupMatch = null;
            s.BackupCategoryId = 0;
            // (drawn again once the combo box has closed its list: it is taken out of the window by the new drawing)
            Dispatcher.UIThread.Post(() => LineChanged(rebuild: true));
        };
        play.SelectionChanged += (_, _) =>
        {
            s.Type = Ui.Picked<SlotType>(play);
            Dispatcher.UIThread.Post(() => LineChanged(rebuild: true));
        };
        p.Children.Add(Ui.Row("Kind", kind, LabelWidth, 6));
        p.Children.Add(Ui.Row("Play", play, LabelWidth, 10));

        switch (s.Type)
        {
            case SlotType.Matching:
            {
                p.Children.Add(Info.Beside(Ui.Caption("Choose from", 4), "Press Choose… and tick what may play here: categories of the database, with their subcategories, or folders. " +
                    "A category counts with everything under it. When you choose in more than one row, a track must fit all of them."));
                p.Children.Add(MatchEditor(s.Kind, s.Match ??= new CategoryMatch(), () => LineChanged(rebuild: false)));
                var box = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 4, 0, 8) };
                box.SetResourceReference(Border.BackgroundProperty, "Panel2Brush");
                var inner = new StackPanel();
                if (!Hidden(OptSummary))
                {
                    _summaryText = CategoryUi.Text(MatchSentence(s.Kind, s.Match));
                    inner.Children.Add(_summaryText);
                }
                if (!Hidden(OptCount))
                {
                    _countText = CategoryUi.Text("", muted: true, size: 12);
                    if (_summaryText != null) _countText.Margin = new Thickness(0, 4, 0, 0);
                    inner.Children.Add(_countText);
                }
                box.Child = inner;
                if (inner.Children.Count > 0) p.Children.Add(box);
                break;
            }
            case SlotType.FromArtist:
            {
                var artist = new TextBox { Text = s.Artist };
                // (also raised a moment after the box was filled in: only a new name counts)
                artist.TextChanged += (_, _) => { if ((artist.Text ?? "").Trim() == s.Artist) return; s.Artist = (artist.Text ?? "").Trim(); LineChanged(rebuild: false); };
                p.Children.Add(Ui.Row("Artist", artist, LabelWidth, 6));
                if (!Hidden(OptCount))
                {
                    _countText = CategoryUi.Text("", muted: true, size: 12);
                    _countText.Margin = new Thickness(LabelWidth, 0, 0, 8);
                    p.Children.Add(_countText);
                }
                break;
            }
            case SlotType.AnyTrack:
                if (!Hidden(OptCount))
                {
                    _countText = CategoryUi.Text("", muted: true, size: 12);
                    _countText.Margin = new Thickness(LabelWidth, 0, 0, 8);
                    p.Children.Add(_countText);
                }
                break;
            default:
            {
                var path = new TextBox { Text = s.Path };
                path.TextChanged += (_, _) => { if ((path.Text ?? "").Trim() == s.Path) return; s.Path = (path.Text ?? "").Trim(); LineChanged(rebuild: false); };
                var browse = Ui.Button("Browse…", (_, _) =>
                {
                    var file = s.Type == SlotType.Playlist
                        ? Ui.OpenFile(Win, null, ("Playlists", new[] { "m3u", "m3u8" }), ("All files", new[] { "*" }))
                        : Ui.OpenFile(Win, null, ("Audio", new[] { "mp3", "wav", "flac", "ogg", "m4a", "aac", "wma" }), ("All files", new[] { "*" }));
                    if (file != null) path.Text = file;
                });
                browse.Margin = new Thickness(6, 0, 0, 0);
                var row = new DockPanel();
                DockPanel.SetDock(browse, Dock.Right);
                row.Children.Add(browse);
                row.Children.Add(path);
                p.Children.Add(Ui.Row(s.Type == SlotType.Playlist ? "Playlist" : "File", row, LabelWidth, 6));
                break;
            }
        }

        if (s.Type is (SlotType.Matching or SlotType.AnyTrack or SlotType.FromArtist) && !Hidden(OptBackup))
        {
            var none = Ui.Combo(new[] { WhenNoneFits.RelaxThenBackup, WhenNoneFits.BackupThenRelax, WhenNoneFits.NeverRelax }, s.WhenNoneFits, w => w switch
            {
                WhenNoneFits.RelaxThenBackup => "Relax the rules step by step, then the backup",
                WhenNoneFits.BackupThenRelax => "Use the backup first, then relax the rules",
                _ => "Use the backup, never relax (else the line stays empty)"
            });
            none.SelectionChanged += (_, _) => { s.WhenNoneFits = Ui.Picked<WhenNoneFits>(none); LineChanged(rebuild: false); };
            p.Children.Add(Ui.Row("If none fits", none, LabelWidth, 6));

            var backupText = CategoryUi.Text(BackupText(s));
            var change = CategoryUi.Small("Change…", (_, _) =>
            {
                if (EditBackup(s.Kind, s.BackupMatch) is { } m)
                {
                    s.BackupMatch = m;
                    s.BackupCategoryId = 0;
                    LineChanged(rebuild: true);
                }
            }, "Choose what plays when nothing matches");
            var clear = CategoryUi.Small("No backup", (_, _) =>
            {
                s.BackupMatch = null;
                s.BackupCategoryId = 0;
                LineChanged(rebuild: true);
            });
            clear.IsEnabled = s.BackupMatch != null || s.BackupCategoryId != 0;
            var backupRow = new DockPanel();
            var btns = new StackPanel { Orientation = Orientation.Horizontal, Margin = _narrow ? new Thickness(0, 5, 0, 0) : new Thickness(8, 0, 0, 0) };
            btns.Children.Add(change);
            btns.Children.Add(clear);
            DockPanel.SetDock(btns, _narrow ? Dock.Bottom : Dock.Right);
            backupRow.Children.Add(btns);
            backupRow.Children.Add(backupText);
            p.Children.Add(Ui.Row("Backup", backupRow, LabelWidth, 0));
        }

        _lineCard.Child = p;
        QueueCount();
    }

    /// <summary>
    /// One row per category list and one for the folder: Any / One of / Not (the choice turns yellow), what is chosen as chips, and
    /// Choose…, which opens the tree. Song lists without values (Language, Mood…) are left out, except the first.
    /// </summary>
    private Control MatchEditor(TrackKind kind, CategoryMatch match, Action changed, Window? over = null)
    {
        var panel = new StackPanel();
        bool under = _narrow && over == null;           // (no room beside Any / One of / Not: what is chosen stands under it)
        void Row(string name, MatchMode now, Action<MatchMode> set, IEnumerable<(string Text, string? Color, string Tip, Action Remove)> chosen, Action choose, string tip)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var label = CategoryUi.Text(name, muted: true, wrap: false);
            label.Width = under ? 68 : 104;
            if (under) label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.VerticalAlignment = VerticalAlignment.Top;
            label.Margin = new Thickness(0, 4, 0, 0);
            DockPanel.SetDock(label, Dock.Left);
            row.Children.Add(label);

            var seg = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 10, 0) };
            foreach (var (mode, text) in new[] { (MatchMode.Any, "Any"), (MatchMode.OneOf, "One of"), (MatchMode.Not, "Not") })
            {
                var t = CategoryUi.OnToggle(text, now == mode, mode switch
                {
                    MatchMode.Any => $"The {name.ToLowerInvariant()} does not matter",
                    MatchMode.OneOf => "Only from what is chosen here",
                    _ => "Never from what is chosen here"
                });
                t.Click += (_, _) => { set(mode); Build(); changed(); };
                seg.Children.Add(t);
            }
            DockPanel.SetDock(seg, Dock.Left);
            row.Children.Add(seg);

            var chips = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, under ? 6 : 0, 0, 0) };
            if (now != MatchMode.Any)
                foreach (var (text, color, chipTip, remove) in chosen)
                    chips.Children.Add(CategoryUi.Chip(text, color, () => { remove(); Build(); changed(); }, chipTip));
            var pick = CategoryUi.Small("Choose…", (_, _) => choose(), tip);
            pick.Margin = new Thickness(0, 0, 6, 6);
            chips.Children.Add(pick);
            if (!under) { row.Children.Add(chips); panel.Children.Add(row); return; }
            row.LastChildFill = false;
            row.Margin = new Thickness(0);
            panel.Children.Add(row);
            panel.Children.Add(chips);
        }
        void Build()
        {
            panel.Children.Clear();
            foreach (int list in ListNumbers(kind))
            {
                var values = _cats.Where(c => c.Kind == kind && ListOf(c) == list).ToList();
                if (values.Count == 0 && list != 1) continue;             // (nothing to choose, and nothing chosen)
                var lm = match.For(list);
                lm.Ids.RemoveAll(id => values.All(v => v.Id != id));      // (a value deleted since)
                string name = kind == TrackKind.Song ? ListName(list) : "Category";
                Row(name, lm.Mode, m => lm.Mode = m,
                    lm.Ids.ToList().Select(id => (CatName(id), _tree.Get(id)?.Color, CatName(id), (Action)(() => lm.Ids.Remove(id)))),
                    () =>
                    {
                        var ids = LibraryChooser.Categories(over ?? Win, _lib, kind, list, name, lm.Mode == MatchMode.Any ? Array.Empty<int>() : lm.Ids, () => { over?.Close(); OpenDatabase(kind, list); });
                        if (ids == null) return;
                        lm.Ids = ids;
                        if (ids.Count == 0) lm.Mode = MatchMode.Any;
                        else if (lm.Mode == MatchMode.Any) lm.Mode = MatchMode.OneOf;
                        Build();
                        changed();
                    }, "Choose categories and subcategories of the database");
            }
            if (!Hidden(OptFolder) || (match.FolderMode != MatchMode.Any && match.Folders.Count > 0))
                Row("Folder", match.FolderMode, m => match.FolderMode = m,
                    match.Folders.ToList().Select(f => (FolderName(f), (string?)"", f, (Action)(() => match.Folders.Remove(f)))),
                    () =>
                    {
                        var folders = LibraryChooser.Folders(over ?? Win, _lib, _folders(), match.FolderMode == MatchMode.Any ? Array.Empty<string>() : match.Folders);
                        if (folders == null) return;
                        match.Folders = folders;
                        if (folders.Count == 0) match.FolderMode = MatchMode.Any;
                        else if (match.FolderMode == MatchMode.Any) match.FolderMode = MatchMode.OneOf;
                        Build();
                        changed();
                        ReadNew(folders);
                    }, "Choose folders and subfolders of the library");
        }
        Build();
        return panel;
    }

    /// <summary>The backup of a line: what plays when nothing matches. Null = cancelled.</summary>
    private CategoryMatch? EditBackup(TrackKind kind, CategoryMatch? current)
    {
        var m = current?.Copy() ?? new CategoryMatch();
        var root = new StackPanel { Margin = new Thickness(18) };
        var sentence = CategoryUi.Text(MatchSentence(kind, m));
        var editorHost = new ContentControl { Focusable = false };
        root.Children.Add(editorHost);
        var box = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 6, 0, 0), Child = sentence };
        box.SetResourceReference(Border.BackgroundProperty, "Panel2Brush");
        root.Children.Add(box);
        Info.AddTo(root, "When nothing matches the line, a track like this plays instead. Leave every row on Any for any track of the kind.");
        var ok = Ui.Button("OK", null, primary: true, minWidth: 80);
        ok.IsDefault = true;
        var cancel = Ui.Button("Cancel", null, minWidth: 80);
        cancel.IsCancel = true;
        root.Children.Add(Ui.ButtonBar(cancel, ok));
        var win = Ui.Dialog(Win, "Backup for this line", 640, 360, root);
        editorHost.Content = MatchEditor(kind, m, () => sentence.Text = MatchSentence(kind, m), win);
        CornerHelp.Attach(win, WindowHelp.AutoBackup);
        win.SizeToContent = SizeToContent.Height;
        ok.Click += (_, _) => win.Close(true);
        cancel.Click += (_, _) => win.Close(false);
        return Ui.ShowDialog(win, Win) == true ? m : null;
    }

    /// <summary>The line changed: keep it, and show the new words in the list, the sentence, the check and the counts.</summary>
    private void LineChanged(bool rebuild)
    {
        if (CurrentSlot is not { } s) return;
        int i = _slotList.SelectedIndex;
        _syncingList = true;
        _slotList.Items[i] = $"{i + 1}.  {DescribeSlot(s)}";
        _slotList.SelectedIndex = i;
        _syncingList = false;
        SaveSoon();
        ShowValidation();
        if (rebuild) BuildLineEditor();
        else
        {
            if (_summaryText != null && s.Type == SlotType.Matching) _summaryText.Text = MatchSentence(s.Kind, s.Match);
            QueueCount();
        }
    }

    private void QueueCount()
    {
        if (_countText == null) return;
        _countVersion++;                            // (a count still running is for the old line)
        _countText.Text = "Counting…";
        _countText.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        _countTimer.Stop();
        _countTimer.Start();
    }

    /// <summary>"412 songs match · 96 can play at 07:00 (the others are resting or blocked)", counted in the background.</summary>
    private void CountNow()
    {
        if (_countText is not { } target || CurrentSlot is not { } s || CurrentClock is not { } clock) return;
        int version = ++_countVersion;
        var kind = s.Kind;
        var match = s.Type == SlotType.Matching ? s.Match?.Copy() : null;
        string? artist = s.Type == SlotType.FromArtist ? s.Artist : null;
        if (s.Type == SlotType.FromArtist && string.IsNullOrWhiteSpace(artist)) { target.Text = "Type the artist's name."; return; }
        var next = Data.NextRun(clock, DateTime.Now);
        var at = next ?? DateTime.Now;
        var sched = new AutoScheduler(_lib, Data);
        Task.Run(() => sched.CountCandidates(kind, match, at, 0, artist)).ContinueWith(t =>
        {
            if (version != _countVersion || !ReferenceEquals(target, _countText)) return;
            if (t.IsFaulted) { target.Text = "Could not count: " + t.Exception?.InnerException?.Message; return; }
            var (m, f) = t.Result;
            string what = KindName(kind).ToLowerInvariant();
            string when = next == null ? "now (the clock has no time in the week)"
                        : next.Value.Date == DateTime.Today ? $"at {at:HH:mm}" : $"on {at:ddd} at {at:HH:mm}";
            target.Text = m == 0
                ? $"No {what} match. (AUTO picks only enabled tracks that AUTO may pick.)"
                : $"{m:N0} {(m == 1 ? KindOne(kind).ToLowerInvariant() : what)} match · {f:N0} can play {when}" + (f < m ? " (the others are resting or blocked)" : "");
            target.SetResourceReference(TextBlock.ForegroundProperty, m == 0 || f == 0 ? "WarnBrush" : "MutedBrush");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void RefreshSlots(int select = -1)
    {
        _syncingList = true;
        _slotList.Items.Clear();
        if (CurrentClock is { } c)
            for (int i = 0; i < c.Slots.Count; i++) _slotList.Items.Add($"{i + 1}.  {DescribeSlot(c.Slots[i])}");
        if (select >= 0 && select < _slotList.Items.Count) _slotList.SelectedIndex = select;
        _syncingList = false;
        BuildLineEditor();
        ShowValidation();
    }

    private void AddSlot()
    {
        if (CurrentClock is not { } c) return;
        var template = CurrentSlot;
        c.Slots.Add(new ClockSlot { Type = SlotType.Matching, Kind = template?.Kind ?? TrackKind.Song, Match = new CategoryMatch(), WhenNoneFits = WhenNoneFits.RelaxThenBackup });
        Save();
        RefreshSlots(c.Slots.Count - 1);
    }

    /// <summary>The chosen line once more, with all its options, right under it (the copy is chosen then).</summary>
    private void CopySlot()
    {
        if (CurrentClock is not { } c || CurrentSlot is not { } s) return;
        int i = _slotList.SelectedIndex;
        c.Slots.Insert(i + 1, s.Duplicate());
        Save();
        RefreshSlots(i + 1);
    }

    private void RemoveSlot()
    {
        if (CurrentClock is not { } c || CurrentSlot is not { } s) return;
        int i = _slotList.SelectedIndex;
        c.Slots.Remove(s);
        Save();
        RefreshSlots(Math.Min(i, c.Slots.Count - 1));
    }

    private void MoveSlot(int delta)
    {
        if (CurrentClock is not { } c || CurrentSlot is not { } s) return;
        int i = _slotList.SelectedIndex, j = i + delta;
        if (j < 0 || j >= c.Slots.Count) return;
        c.Slots.RemoveAt(i);
        c.Slots.Insert(j, s);
        Save();
        RefreshSlots(j);
    }

    private void ShowValidation()
    {
        if (CurrentClock is not { } c) { _validation.Text = ""; return; }
        var problems = Data.Validate(c, CatLabel, id => _cats.Any(x => x.Id == id));
        _validation.Text = problems.Count == 0 ? "No problems found." : string.Join("\n", problems.Select(p => "• " + p));
        _validation.SetResourceReference(TextBlock.ForegroundProperty, problems.Count == 0 ? "MutedBrush" : "WarnBrush");
    }

    private void RefreshClockList(Clock? select, bool keepEditor = false)
    {
        RefreshCats();
        bool was = _loadingClock;
        _loadingClock = true;
        _clockList.Items.Clear();
        foreach (var c in Data.Clocks) _clockList.Items.Add(new ComboItem<Clock>(c, c.Name));
        _clockList.SelectedItem = _clockList.Items.Cast<ComboItem<Clock>>().FirstOrDefault(i => ReferenceEquals(i.Value, select));
        _loadingClock = was;
        if (!keepEditor) LoadClockIntoEditor();
        RebuildWeek();
    }

    private void LoadClockIntoEditor(bool keepLine = false)
    {
        int line = _slotList.SelectedIndex;
        if (_loadingClock) return;
        var c = CurrentClock;
        _clockEditor.IsEnabled = c != null;
        _loadingClock = true;
        _clockName.Text = c?.Name ?? "";
        _clockColor.Text = c?.Color ?? "";
        _fillHour.IsChecked = c?.FillHour ?? false;
        _loadingClock = false;
        RefreshSlots(c is { Slots.Count: > 0 } ? (keepLine ? Math.Clamp(line, 0, c.Slots.Count - 1) : 0) : -1);
    }

    // ===================================================================== tab: category rules

    private StackPanel? _rulesPanel;

    private Control BuildRulesTab()
    {
        var root = new StackPanel { Margin = new Thickness(14), MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
        root.Children.Add(Info.Beside(Ui.Caption("Category rules", 0), "Rules keep the music varied. A rule can use any of the four lists, and cover every clock or just one."));
        _rulesPanel = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        root.Children.Add(_rulesPanel);

        var add = CategoryUi.Small("+ Add a rule", (_, _) => { });
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Margin = new Thickness(0, 4, 0, 0);
        add.Click += (_, _) =>
        {
            var menu = new ContextMenu();
            var max = new MenuItem { Header = "Never more than … in a row" };
            max.Click += (_, _) => { Data.Rules.Add(new ClockRule { Type = RuleType.MaxSameInARow, Count = 2 }); Save(); RefreshRulesTab(); };
            var after = new MenuItem { Header = "Never … right after …" };
            after.Click += (_, _) => { Data.Rules.Add(new ClockRule { Type = RuleType.NeverAfter }); Save(); RefreshRulesTab(); };
            menu.Items.Add(max);
            menu.Items.Add(after);
            menu.Open(add);
        };
        root.Children.Add(add);

        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 14, 0, 0) };
        note.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        note.Inlines = new InlineCollection
        {
            new Run("When no track fits, AUTO relaxes the rules step by step and notes it in the creation log. An "),
            new Run("unbreakable") { FontWeight = FontWeight.SemiBold },
            new Run(" rule is never relaxed: the line's backup plays instead (or nothing, if no backup fits).")
        };
        root.Children.Add(note);

        RefreshRulesTab();
        return new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private void RefreshRulesTab()
    {
        if (_rulesPanel == null) return;
        _rulesPanel.Children.Clear();
        if (Data.Rules.Count == 0)
            _rulesPanel.Children.Add(CategoryUi.Text("No rules yet. Press + Add a rule.", muted: true, size: 12));
        foreach (var r in Data.Rules.ToList()) _rulesPanel.Children.Add(RuleCard(r));
    }

    private ComboBox RuleCategoryCombo(int selected, string zero)
    {
        var box = CategoryUi.Long(new ComboBox { MinWidth = 190, DisplayMemberBinding = new Binding(nameof(ComboItem<int>.Text)) });
        box.Items.Add(new ComboItem<int>(0, zero));
        foreach (var c in _cats.Where(c => c.Kind == TrackKind.Song))          // (in tree order)
            box.Items.Add(new ComboItem<int>(c.Id, $"{ListName(c.List)}: {CatName(c.Id)}"));
        box.SelectedItem = box.Items.Cast<ComboItem<int>>().FirstOrDefault(i => i.Value == selected) ?? box.Items[0];
        return box;
    }

    private Control RuleCard(ClockRule r)
    {
        var p = new StackPanel();
        var warn = CategoryUi.Warn("");
        void Check()
        {
            string w = "";
            if (r.Type == RuleType.NeverAfter && (r.CategoryId == 0 || r.OtherCategoryId == 0)) w = "Choose both values.";
            else if (r.Type == RuleType.NeverAfter && r.CategoryId == r.OtherCategoryId) w = "The two values are the same: that is “never more than 1 in a row”.";
            else if ((r.CategoryId != 0 && _cats.All(c => c.Id != r.CategoryId)) || (r.OtherCategoryId != 0 && _cats.All(c => c.Id != r.OtherCategoryId)))
                w = "A value of this rule was deleted.";
            warn.Text = w;
            warn.IsVisible = w.Length > 0;
        }

        var top = new DockPanel();
        var remove = CategoryUi.Small("✕", (_, _) => { Data.Rules.Remove(r); Save(); RefreshRulesTab(); ShowValidation(); }, "Delete this rule");
        remove.Margin = new Thickness(8, 0, 0, 0);
        remove.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(remove, Dock.Right);
        top.Children.Add(remove);
        var sentence = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        TextBlock Word(string t) { var w = CategoryUi.Text(t, wrap: false); w.Margin = new Thickness(0, 0, 0, 4); return w; }
        if (r.Type == RuleType.MaxSameInARow)
        {
            sentence.Children.Add(Word("Never more than"));
            var count = new TextBox { Text = r.Count.ToString(), Width = 44, Margin = new Thickness(6, 0, 0, 4), TextAlignment = TextAlignment.Center };
            count.TextChanged += (_, _) => { if (int.TryParse(count.Text, out int n) && n >= 1 && n <= 50 && n != r.Count) { r.Count = n; SaveSoon(); } };
            sentence.Children.Add(count);
            var cat = RuleCategoryCombo(r.CategoryId, $"of any one {ListName(1)}");
            cat.Margin = new Thickness(6, 0, 6, 4);
            cat.SelectionChanged += (_, _) => { r.CategoryId = (cat.SelectedItem as ComboItem<int>)?.Value ?? 0; Save(); Check(); ShowValidation(); };
            sentence.Children.Add(cat);
            sentence.Children.Add(Word("in a row"));
        }
        else
        {
            sentence.Children.Add(Word("Never"));
            var cat = RuleCategoryCombo(r.CategoryId, "(choose)");
            cat.Margin = new Thickness(6, 0, 6, 4);
            cat.SelectionChanged += (_, _) => { r.CategoryId = (cat.SelectedItem as ComboItem<int>)?.Value ?? 0; Save(); Check(); ShowValidation(); };
            sentence.Children.Add(cat);
            sentence.Children.Add(Word("right after"));
            var other = RuleCategoryCombo(r.OtherCategoryId, "(choose)");
            other.Margin = new Thickness(6, 0, 0, 4);
            other.SelectionChanged += (_, _) => { r.OtherCategoryId = (other.SelectedItem as ComboItem<int>)?.Value ?? 0; Save(); Check(); ShowValidation(); };
            sentence.Children.Add(other);
        }
        top.Children.Add(sentence);
        p.Children.Add(top);

        var opts = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var jingle = new CheckBox
        {
            Content = "A jingle in between cancels it", IsChecked = r.JingleCancels, Margin = new Thickness(0, 0, 18, 4), VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(jingle, "Ticked: a jingle, sweeper or voice track between two songs starts the count again");
        jingle.Click += (_, _) => { r.JingleCancels = jingle.IsChecked == true; Save(); };
        var hard = new CheckBox
        {
            Content = "Unbreakable", IsChecked = r.Unbreakable, Margin = new Thickness(0, 0, 18, 4), VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(hard, "Never relaxed: when no track can keep it, the line's backup plays instead");
        hard.Click += (_, _) => { r.Unbreakable = hard.IsChecked == true; Save(); };
        var applies = new ComboBox { MinWidth = 150, DisplayMemberBinding = new Binding(nameof(ComboItem<Guid?>.Text)), Margin = new Thickness(6, 0, 0, 4) };
        applies.Items.Add(new ComboItem<Guid?>(null, "All clocks"));
        foreach (var c in Data.Clocks) applies.Items.Add(new ComboItem<Guid?>(c.Id, c.Name));
        applies.SelectedItem = applies.Items.Cast<ComboItem<Guid?>>().FirstOrDefault(i => i.Value == r.ClockId) ?? applies.Items[0];
        applies.SelectionChanged += (_, _) => { r.ClockId = (applies.SelectedItem as ComboItem<Guid?>)?.Value; Save(); ShowValidation(); };
        var appliesLabel = CategoryUi.Text("Applies to", muted: true, wrap: false);
        appliesLabel.Margin = new Thickness(0, 0, 0, 4);
        opts.Children.Add(jingle);
        opts.Children.Add(hard);
        opts.Children.Add(appliesLabel);
        opts.Children.Add(applies);
        if (!Hidden(OptRuleOptions)) p.Children.Add(opts);
        p.Children.Add(warn);
        Check();
        return CategoryUi.Card(p, new Thickness(0, 0, 0, 10));
    }

    // ===================================================================== tab 4: settings

    private readonly List<(Grid Line, TextBlock Hint)> _settingRows = new();

    private Control BuildSettingsTab()
    {
        var s = Data.Settings;
        var panel = new StackPanel { Margin = new Thickness(14), MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left };

        void Field(string caption, string hint, string value, Action<string> apply, bool decimalValue = false)
        {
            var box = Num(value, 70);
            box.LostFocus += (_, _) =>
            {
                apply(box.Text ?? "");
                Save();
                Say("Saved.");
            };
            var row = new StackPanel();
            var line = Ui.Row(caption, box, 260, 2);
            row.Children.Add(line);
            var h = Ui.Text(hint, muted: true, size: 11);
            h.Margin = new Thickness(260, 0, 0, 10);
            row.Children.Add(h);
            panel.Children.Add(row);
            _settingRows.Add((line, h));
        }
        static int I(string t, int d, int min = 0, int max = 100000) => int.TryParse(t, out var v) ? Math.Clamp(v, min, max) : d;
        static double D(string t, double d) => double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, 0, 10) : d;

        panel.Children.Add(Ui.Caption("Choosing tracks", 0));
        Field("Selection randomness", "0 = always the track that rested longest. 5 = pick any of the 5 most rested.", s.SelectionRandomness.ToString(), t => s.SelectionRandomness = I(t, s.SelectionRandomness, 0, 500));
        Field("Same artist apart (minutes)", "Songs by one artist are kept at least this far apart.", s.ArtistSeparationMinutes.ToString(), t => s.ArtistSeparationMinutes = I(t, s.ArtistSeparationMinutes, 0, 1440));
        Field("Linked artists apart (minutes)", "For artists you linked in a track's editor.", s.LinkedArtistSeparationMinutes.ToString(), t => s.LinkedArtistSeparationMinutes = I(t, s.LinkedArtistSeparationMinutes, 0, 1440));
        Field("Next-day separation (days)", "A song played at 14:10 today is not placed near 14:10 on the following days. 0 = off.", s.NextDaySeparationDays.ToString(), t => s.NextDaySeparationDays = I(t, s.NextDaySeparationDays, 0, 14));
        Field("Next-day window (± minutes)", "How close to the same time counts as \"the same time\".", s.NextDayWindowMinutes.ToString(), t => s.NextDayWindowMinutes = I(t, s.NextDayWindowMinutes, 1, 720));
        Field("Automatic rest (fraction)", "Tracks without their own least-repetition rest for this fraction of their category's total length.", s.AutoSeparationFactor.ToString(CultureInfo.InvariantCulture), t => s.AutoSeparationFactor = D(t, s.AutoSeparationFactor));

        panel.Children.Add(Ui.Caption("Auto mode on air"));
        Field("Keep this much queued (minutes)", "Auto mode tops the playlist up to this many minutes ahead.", s.TopUpMinutes.ToString(), t => s.TopUpMinutes = I(t, s.TopUpMinutes, 1, 240));
        Field("Gap action: skip when behind (minutes)", "If the playlist runs this far behind the log (for example after a pause), old tracks are skipped to catch up.", s.GapActionMinutes.ToString(), t => s.GapActionMinutes = I(t, s.GapActionMinutes, 1, 240));

        panel.Children.Add(Ui.Caption("Library"));
        var reshuffle = Ui.Button("Reshuffle the library order", (_, _) =>
        {
            _lib.ReshuffleAll();
            Say("Done: tracks with the same rest time are now picked in a new random order.");
        });
        reshuffle.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(reshuffle);
        panel.Children.Add(Ui.Text("Changes apply to logs created from now on. Existing logs stay as they are until you create them again.", muted: true, size: 12));
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    // ===================================================================== saving

    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private bool _saveHooked;

    public void Save() => _store.Save();

    /// <summary>Typing in a field saves a moment after the last keystroke instead of on every key.</summary>
    private void SaveSoon()
    {
        if (!_saveHooked)
        {
            _saveHooked = true;
            _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); _store.Save(); };
        }
        _saveTimer.Stop();
        _saveTimer.Start();
    }
}
