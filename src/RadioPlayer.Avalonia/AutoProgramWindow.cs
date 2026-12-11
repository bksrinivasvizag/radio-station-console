using System.Globalization;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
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
/// The Jazler-style programming window: clocks (hourly templates), the weekly grid that says which clock runs in which hour,
/// the compiled day logs, and the scheduler's separation rules.
/// </summary>
public sealed class AutoProgramWindow : Window
{
    private static readonly TrackKind[] Kinds = { TrackKind.Song, TrackKind.Jingle, TrackKind.Sweeper, TrackKind.VoiceTrack };
    private static readonly string[] Palette = { "#3A6EA5", "#2F8F6B", "#A5673A", "#8A4FA3", "#A33A5C", "#6B8F2F", "#3A9AA5", "#A59A3A" };
    private static readonly string[] DayNames = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };

    private readonly Window _owner;
    private readonly LibraryService _lib;
    private readonly ProgramStore _store;
    private readonly DayLogStore _logs;
    private readonly AutoProgramRunner _runner;
    private readonly PlaylistController _playlist;

    private ProgramData Data => _store.Data;
    private List<Category> _cats = new();
    private IReadOnlyList<CategoryList> _lists = Array.Empty<CategoryList>();

    private readonly TextBlock _status = Ui.Text("", muted: true, size: 12);

    public AutoProgramWindow(Window owner, LibraryService lib, ProgramStore store, DayLogStore logs, AutoProgramRunner runner, PlaylistController playlist)
    {
        _owner = owner;
        _lib = lib;
        _store = store;
        _logs = logs;
        _runner = runner;
        _playlist = playlist;
        RefreshCats();
        MigrateClocks();

        var tabs = new TabControl { Margin = new Thickness(10, 10, 10, 0) };
        tabs.Items.Add(new TabItem { Header = "Day log", Content = BuildDayTab() });
        tabs.Items.Add(new TabItem { Header = "Clocks", Content = BuildClocksTab() });
        tabs.Items.Add(new TabItem { Header = "Category rules", Content = BuildRulesTab() });
        tabs.Items.Add(new TabItem { Header = "Week", Content = BuildWeekTab() });
        tabs.Items.Add(new TabItem { Header = "Settings", Content = BuildSettingsTab() });

        var root = new DockPanel();
        var bar = new Border { Padding = new Thickness(16, 6, 16, 8), BorderThickness = new Thickness(0, 1, 0, 0), Child = _status };
        bar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        root.Children.Add(tabs);

        Title = "Auto program: clocks, week and day logs";
        Content = root;
        Width = 1180;
        Height = 760;
        MinWidth = 980;
        MinHeight = 560;
        Ui.WindowLook(this);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        DarkTitleBar.Apply(this);
        Closing += (_, _) => _store.Save();
    }

    /// <summary>
    /// WPF gave the window its owner in the constructor; Avalonia gives it when the window is shown: this shows it above the
    /// window that made it (as <c>Show(owner)</c>).
    /// </summary>
    public new void Show()
    {
        if (_owner.IsVisible && !ReferenceEquals(_owner, this)) base.Show(_owner);
        else base.Show();
    }

    // ===================================================================== helpers

    private void RefreshCats()
    {
        _cats = _lib.GetCategories().ToList();
        _lists = _lib.GetCategoryLists();
    }

    /// <summary>Settings › Categories changed a list or a value: the clock lines and rules show the new names.</summary>
    public void CategoriesChanged()
    {
        RefreshCats();
        if (_clockList != null) LoadClockIntoEditor(keepLine: true);
        RefreshRulesTab();
    }

    private string CatName(int id) => id == 0 ? "any category" : _cats.FirstOrDefault(c => c.Id == id)?.Name ?? $"#{id}";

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
    }

    private static Grid TwoColumns(double left, double gap = 12)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(left) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        return g;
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
        top.Children.Add(_createNowButton);
        top.Children.Add(Ui.Button("Load into playlist…", (_, _) => LoadIntoPlaylist()));
        top.Children.Add(Ui.Button("Delete log", (_, _) => DeleteLog()));
        top.Children.Add(Ui.Button("Clean up old logs…", (_, _) => CleanUp()));

        _dayInfo = Ui.Text("", muted: true, size: 12);
        _dayInfo.Margin = new Thickness(2, 0, 0, 6);

        _entryGrid = new DataGrid { IsReadOnly = true, AutoGenerateColumns = false, SelectionMode = DataGridSelectionMode.Extended };
        void Col(string header, string path, double width, bool star = false)
            => _entryGrid.Columns.Add(new DataGridTextColumn
            {
                Header = header,
                Binding = new Binding(path),
                Width = star ? new DataGridLength(width, DataGridLengthUnitType.Star) : new DataGridLength(width)
            });
        Col("Time", nameof(Row.Time), 78);
        Col("Artist", nameof(Row.Artist), 1.1, true);
        Col("Title", nameof(Row.Title), 1.6, true);
        Col("Category", nameof(Row.Category), 0.9, true);
        Col("Clock", nameof(Row.Clock), 0.8, true);
        Col("Length", nameof(Row.Length), 62);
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
            TimeSpan.FromSeconds(e.DurationSeconds).ToString(@"m\:ss"), e.Relaxed ? "relaxed" : "")).ToList();
        _creationList.ItemsSource = _log.Creation;
        _problemList.ItemsSource = _log.Problems;
        _problemTab.Header = _log.Problems.Count == 0 ? "Problems" : $"Problems ({_log.Problems.Count})";
        string span = "";
        if (_log.Entries.Count > 0)
        {
            var end = _log.Entries[^1].PlannedEnd - _log.Date;     // how far into the day the last track ends
            span = $", ends at {(int)end.TotalHours:00}:{end.Minutes:00}:{end.Seconds:00}";
        }
        int relaxed = _log.Entries.Count(e => e.Relaxed);
        _dayInfo.Text = $"{_log.Date:dddd d MMMM yyyy}: {_log.Entries.Count} tracks{span}. " +
                        (relaxed > 0 ? $"{relaxed} of them break a separation rule (see Problems). " : "") +
                        $"Created {_log.CreatedAt:d MMM HH:mm}.";
    }

    private async Task CreateDayAsync(int fromHour)
    {
        var date = SelectedDate;
        if (fromHour == 0 && _logs.Exists(date) && !Ui.Confirm(this, "A log for this day exists. Replace it with a new one?")) return;
        if (fromHour > 0 && date != DateTime.Today) { Ui.Info(this, "Re-creating from this hour only makes sense for today."); return; }
        if (Data.Clocks.Count == 0) { Ui.Info(this, "Make a clock first (Clocks tab) and give it hours in the Week tab."); return; }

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
        if (!Ui.Confirm(this, $"Delete the log for {_log.Date:d MMMM yyyy}?")) return;
        _logs.Delete(_log.Date);
        _log = null;
        ShowLog();
        Say("Log deleted.");
    }

    private void CleanUp()
    {
        var days = PromptWindow.Ask(this, "Clean up old logs", "Delete day logs older than how many days?", "30");
        if (!int.TryParse(days, out int n) || n < 1) return;
        int removed = _logs.CleanUp(DateTime.Today.AddDays(-n));
        Say($"{removed} old log(s) removed.");
        LoadDay();
    }

    private void LoadIntoPlaylist()
    {
        if (_log == null || _log.Entries.Count == 0) { Ui.Info(this, "There is no log to load."); return; }
        var entries = _log.Entries.Where(e => _log.Date != DateTime.Today || e.PlannedEnd > DateTime.Now).ToList();
        int r = Ui.Choose(this, $"Put {entries.Count} track(s) of this log into the playlist?",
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
    public static readonly string[] ShowHideOptions = { OptCount, OptSummary, OptBackup, OptRuleOptions };
    /// <summary>True when the part with this label is hidden in Settings › Show / hide.</summary>
    public Func<string, bool> Hidden { get; set; } = _ => false;

    /// <summary>A choice changed in Settings › Show / hide: draw the line editor and the rules again.</summary>
    public void ShowHideChanged()
    {
        if (_clockList == null) return;
        BuildLineEditor();
        RefreshRulesTab();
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
        return c.Kind == TrackKind.Song ? $"{ListName(c.List)}: {c.Name}" : c.Name;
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
            SlotType.Matching => $"A {a} matching the lists below",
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
            if (!Ui.Confirm(this, $"Delete the clock \"{c.Name}\"?\nHours that use it become empty in the week." +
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
        _clockName.LostFocus += (_, _) => { RefreshRulesTab(); if (_ovClock != null) RefreshOverrides(); };   // (the new name in "Applies to" and the overrides)
        _clockColor = new TextBox { Width = 90, HorizontalAlignment = HorizontalAlignment.Left };
        _clockColor.TextChanged += (_, _) =>
        {
            if (!_loadingClock && CurrentClock is { } c && c.Color != (_clockColor.Text ?? "").Trim()) { c.Color = (_clockColor.Text ?? "").Trim(); SaveSoon(); RebuildWeek(); }
        };
        _fillHour = new CheckBox { Content = "Repeat the lines until the hour is full", VerticalAlignment = VerticalAlignment.Center };
        _fillHour.Click += (_, _) => { if (!_loadingClock && CurrentClock is { } c) { c.FillHour = _fillHour.IsChecked == true; Save(); ShowValidation(); } };

        _slotList = new ListBox { MinHeight = 120, MaxHeight = 190 };
        _slotList.SelectionChanged += (_, _) => { if (!_syncingList) BuildLineEditor(); };
        var slotButtons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        slotButtons.Children.Add(Ui.Button("Add line", (_, _) => AddSlot(), primary: true));
        slotButtons.Children.Add(Ui.Button("Remove", (_, _) => RemoveSlot()));
        slotButtons.Children.Add(Ui.Button("↑", (_, _) => MoveSlot(-1)));
        slotButtons.Children.Add(Ui.Button("↓", (_, _) => MoveSlot(1)));

        _lineCard = CategoryUi.Card(new StackPanel(), new Thickness(0, 10, 0, 0));
        _lineCard.IsVisible = false;

        _validation = Ui.Text("", size: 12);
        _validation.SetResourceReference(TextBlock.ForegroundProperty, "WarnBrush");

        _clockEditor = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
        _clockEditor.Children.Add(Ui.Row("Name", _clockName, 110));
        var colorRow = new StackPanel { Orientation = Orientation.Horizontal };
        colorRow.Children.Add(_clockColor);
        colorRow.Children.Add(Ui.Text("   colour in the week grid, e.g. #3A6EA5", muted: true, size: 12));
        _clockEditor.Children.Add(Ui.Row("Colour", colorRow, 110));
        _clockEditor.Children.Add(Ui.Row("", _fillHour, 110));
        _clockEditor.Children.Add(Ui.Caption("Lines, played in this order", 6));
        _clockEditor.Children.Add(_slotList);
        _clockEditor.Children.Add(slotButtons);
        _clockEditor.Children.Add(_lineCard);
        _clockEditor.Children.Add(Ui.Caption("Rules"));
        _clockEditor.Children.Add(CategoryUi.Help("The category rules that keep the music varied (for every clock or one clock) are in the Category rules tab.", 0));
        _clockEditor.Children.Add(Ui.Caption("Check"));
        _clockEditor.Children.Add(_validation);

        _countTimer.Tick += (_, _) => { _countTimer.Stop(); CountNow(); };

        var scroll = new ScrollViewer { Content = _clockEditor, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var grid = TwoColumns(250);
        grid.Margin = new Thickness(8);
        InCell(grid, left, 0);
        InCell(grid, scroll, 2);

        RefreshClockList(Data.Clocks.FirstOrDefault());
        return grid;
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
            s.Match = null;                 // (categories belong to one kind)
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
        p.Children.Add(Ui.Row("Kind", kind, 110, 6));
        p.Children.Add(Ui.Row("Play", play, 110, 10));

        switch (s.Type)
        {
            case SlotType.Matching:
            {
                p.Children.Add(Ui.Caption("Match", 4));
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
                p.Children.Add(Ui.Row("Artist", artist, 110, 6));
                if (!Hidden(OptCount))
                {
                    _countText = CategoryUi.Text("", muted: true, size: 12);
                    _countText.Margin = new Thickness(110, 0, 0, 8);
                    p.Children.Add(_countText);
                }
                break;
            }
            case SlotType.AnyTrack:
                if (!Hidden(OptCount))
                {
                    _countText = CategoryUi.Text("", muted: true, size: 12);
                    _countText.Margin = new Thickness(110, 0, 0, 8);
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
                        ? Ui.OpenFile(this, null, ("Playlists", new[] { "m3u", "m3u8" }), ("All files", new[] { "*" }))
                        : Ui.OpenFile(this, null, ("Audio", new[] { "mp3", "wav", "flac", "ogg", "m4a", "aac", "wma" }), ("All files", new[] { "*" }));
                    if (file != null) path.Text = file;
                });
                browse.Margin = new Thickness(6, 0, 0, 0);
                var row = new DockPanel();
                DockPanel.SetDock(browse, Dock.Right);
                row.Children.Add(browse);
                row.Children.Add(path);
                p.Children.Add(Ui.Row(s.Type == SlotType.Playlist ? "Playlist" : "File", row, 110, 6));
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
            p.Children.Add(Ui.Row("If none fits", none, 110, 6));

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
            var btns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0) };
            btns.Children.Add(change);
            btns.Children.Add(clear);
            DockPanel.SetDock(btns, Dock.Right);
            backupRow.Children.Add(btns);
            backupRow.Children.Add(backupText);
            p.Children.Add(Ui.Row("Backup", backupRow, 110, 0));
        }

        _lineCard.Child = p;
        QueueCount();
    }

    /// <summary>One row per list: Any / One of / Not (the choice turns yellow), the values as chips, and + to add one.</summary>
    private Control MatchEditor(TrackKind kind, CategoryMatch match, Action changed)
    {
        var panel = new StackPanel();
        void Build()
        {
            panel.Children.Clear();
            foreach (int list in ListNumbers(kind))
            {
                var lm = match.For(list);
                var values = _cats.Where(c => c.Kind == kind && ListOf(c) == list).ToList();
                lm.Ids.RemoveAll(id => values.All(v => v.Id != id));      // (a value deleted since)
                string name = kind == TrackKind.Song ? ListName(list) : "Category";

                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                var label = CategoryUi.Text(name, muted: true, wrap: false);
                label.Width = 104;
                label.VerticalAlignment = VerticalAlignment.Top;
                label.Margin = new Thickness(0, 4, 0, 0);
                DockPanel.SetDock(label, Dock.Left);
                row.Children.Add(label);

                var seg = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 10, 0) };
                foreach (var (mode, text) in new[] { (MatchMode.Any, "Any"), (MatchMode.OneOf, "One of"), (MatchMode.Not, "Not") })
                {
                    var t = CategoryUi.OnToggle(text, lm.Mode == mode, mode switch
                    {
                        MatchMode.Any => $"Any {name.ToLowerInvariant()}, or none",
                        MatchMode.OneOf => "The track has one of the values",
                        _ => "The track has none of the values"
                    });
                    var m = mode;
                    t.Click += (_, _) => { lm.Mode = m; Build(); changed(); };
                    seg.Children.Add(t);
                }
                DockPanel.SetDock(seg, Dock.Left);
                row.Children.Add(seg);

                var chips = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
                if (values.Count == 0)
                    chips.Children.Add(CategoryUi.Text("no values yet (Settings › Categories)", muted: true, size: 12));
                else if (lm.Mode == MatchMode.Any)
                    chips.Children.Add(CategoryUi.Text($"any {name.ToLowerInvariant()}", muted: true, size: 12));
                else
                {
                    foreach (var id in lm.Ids.ToList())
                        if (values.FirstOrDefault(v => v.Id == id) is { } v)
                            chips.Children.Add(CategoryUi.Chip(v.Name, v.Color, () => { lm.Ids.Remove(id); Build(); changed(); }));
                    var rest = values.Where(v => !lm.Ids.Contains(v.Id)).ToList();
                    if (rest.Count > 0)
                    {
                        var plus = new Button { Content = "+", Padding = new Thickness(9, 1, 9, 1), Margin = new Thickness(0, 0, 6, 6) };
                        if (Ui.Theme("SmallButton") is { } small) plus.Theme = small;
                        ToolTip.SetTip(plus, "Add a value");
                        plus.Click += (_, _) =>
                        {
                            var menu = new ContextMenu();
                            foreach (var v in rest)
                            {
                                var head = new StackPanel { Orientation = Orientation.Horizontal };
                                head.Children.Add(CategoryUi.Dot(v.Color));
                                head.Children.Add(new TextBlock { Text = v.Name });
                                var item = new MenuItem { Header = head };
                                item.Click += (_, _) => { lm.Ids.Add(v.Id); Build(); changed(); };
                                menu.Items.Add(item);
                            }
                            menu.Open(plus);
                        };
                        chips.Children.Add(plus);
                    }
                    if (lm.Ids.Count == 0)
                        chips.Children.Add(CategoryUi.Text("choose a value with +", muted: true, size: 12));
                }
                row.Children.Add(chips);
                panel.Children.Add(row);
            }
        }
        Build();
        return panel;
    }

    /// <summary>The backup of a line: what plays when nothing matches. Null = cancelled.</summary>
    private CategoryMatch? EditBackup(TrackKind kind, CategoryMatch? current)
    {
        var m = current?.Copy() ?? new CategoryMatch();
        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(CategoryUi.Help("When nothing matches the line, a track like this plays instead. Leave every list on Any for any track of the kind.", 0));
        root.Children.Add(new Border { Height = 10 });
        var sentence = CategoryUi.Text(MatchSentence(kind, m));
        root.Children.Add(MatchEditor(kind, m, () => sentence.Text = MatchSentence(kind, m)));
        var box = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 6, 0, 0), Child = sentence };
        box.SetResourceReference(Border.BackgroundProperty, "Panel2Brush");
        root.Children.Add(box);
        var ok = Ui.Button("OK", null, primary: true, minWidth: 80);
        ok.IsDefault = true;
        var cancel = Ui.Button("Cancel", null, minWidth: 80);
        cancel.IsCancel = true;
        root.Children.Add(Ui.ButtonBar(cancel, ok));
        var win = Ui.Dialog(this, "Backup for this line", 640, 360, root);
        win.SizeToContent = SizeToContent.Height;
        ok.Click += (_, _) => win.Close(true);
        cancel.Click += (_, _) => win.Close(false);
        return Ui.ShowDialog(win, this) == true ? m : null;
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

    /// <summary>When the clock next runs (now, when it runs this hour); null when it is in no hour of the coming week.</summary>
    private DateTime? NextRun(Clock clock)
    {
        var now = DateTime.Now;
        for (int h = 0; h < 7 * 24; h++)
        {
            var t = now.Date.AddHours(now.Hour + h);
            if (Data.ClockFor(t.Date, t.Hour)?.Id == clock.Id) return h == 0 ? now : t;
        }
        return null;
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
        var next = NextRun(clock);
        var at = next ?? DateTime.Now;
        var sched = new AutoScheduler(_lib, Data);
        Task.Run(() => sched.CountCandidates(kind, match, at, 0, artist)).ContinueWith(t =>
        {
            if (version != _countVersion || !ReferenceEquals(target, _countText)) return;
            if (t.IsFaulted) { target.Text = "Could not count: " + t.Exception?.InnerException?.Message; return; }
            var (m, f) = t.Result;
            string what = KindName(kind).ToLowerInvariant();
            string when = next == null ? "now (the clock is in no hour of the week)"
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
        root.Children.Add(CategoryUi.Help("Rules keep the music varied. A rule can use any of the four lists, and cover every clock or just one.", 0));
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
        var box = new ComboBox { MinWidth = 190, DisplayMemberBinding = new Binding(nameof(ComboItem<int>.Text)) };
        box.Items.Add(new ComboItem<int>(0, zero));
        foreach (var c in _cats.Where(c => c.Kind == TrackKind.Song).OrderBy(c => c.List).ThenBy(c => c.Order).ThenBy(c => c.Name))
            box.Items.Add(new ComboItem<int>(c.Id, $"{ListName(c.List)}: {c.Name}"));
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

    // ===================================================================== tab 3: week

    private StackPanel _palettePanel = null!;
    private Grid _weekGrid = null!;
    private Guid? _brush;
    private bool _painting;
    /// <summary>The hour cells of the week grid as drawn now (the pointer position finds the cell under it while painting).</summary>
    private readonly List<(Border Cell, int Day, int Hour)> _weekCells = new();
    private Border? _lastPainted;
    private ListBox _overrideList = null!;
    private TextBox _ovDate = null!, _ovFrom = null!, _ovTo = null!;
    private ComboBox _ovClock = null!;

    private Control BuildWeekTab()
    {
        _palettePanel = new StackPanel { Orientation = Orientation.Horizontal };
        // (a see-through background: the 1-pixel gaps between the cells belong to the grid, so the pointer does not leave it there)
        _weekGrid = new Grid { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), Background = Brushes.Transparent };
        // painting by click and drag: the grid holds the pointer while the button is down and finds the cell under it
        // (Avalonia does not tell the other cells the pointer came in while the grid holds it)
        _weekGrid.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(_weekGrid).Properties.IsLeftButtonPressed) return;
            if (CellAt(e.GetPosition(_weekGrid)) is not { } hit) return;
            e.Pointer.Capture(_weekGrid);
            _painting = true;
            _lastPainted = hit.Cell;
            PaintCell(hit.Cell, hit.Day, hit.Hour);
            e.Handled = true;
        };
        _weekGrid.PointerMoved += (_, e) =>
        {
            if (!_painting || !e.GetCurrentPoint(_weekGrid).Properties.IsLeftButtonPressed) return;
            if (CellAt(e.GetPosition(_weekGrid)) is not { } hit || ReferenceEquals(hit.Cell, _lastPainted)) return;
            _lastPainted = hit.Cell;
            PaintCell(hit.Cell, hit.Day, hit.Hour);
        };
        _weekGrid.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            EndPaint();
            if (ReferenceEquals(e.Pointer.Captured, _weekGrid)) e.Pointer.Capture(null);
        }, RoutingStrategies.Tunnel);
        _weekGrid.PointerCaptureLost += (_, _) => { if (_painting) EndPaint(); };
        _weekGrid.PointerExited += (_, e) => { if (!e.GetCurrentPoint(_weekGrid).Properties.IsLeftButtonPressed) EndPaint(); };

        _overrideList = new ListBox { MinHeight = 70, MaxHeight = 120 };
        _ovDate = new TextBox { Text = DateTime.Today.ToString("yyyy-MM-dd"), Width = 104 };
        _ovFrom = Num("0", 58);
        _ovTo = Num("24", 58);
        _ovClock = new ComboBox { MinWidth = 160, DisplayMemberBinding = new Binding(nameof(ComboItem<Guid?>.Text)) };
        var addOv = Ui.Button("Add override", (_, _) => AddOverride(), primary: true);
        var delOv = Ui.Button("Remove", (_, _) =>
        {
            int i = _overrideList.SelectedIndex;
            if (i < 0 || i >= Data.Schedule.Overrides.Count) return;
            Data.Schedule.Overrides.RemoveAt(i);
            Save();
            RefreshOverrides();
        });
        var ovRow = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        ovRow.Children.Add(Ui.Text("date ", muted: true));
        ovRow.Children.Add(_ovDate);
        ovRow.Children.Add(Ui.Text("   hours ", muted: true));
        ovRow.Children.Add(_ovFrom);
        ovRow.Children.Add(Ui.Text(" to ", muted: true));
        ovRow.Children.Add(_ovTo);
        ovRow.Children.Add(Ui.Text("   use ", muted: true));
        ovRow.Children.Add(_ovClock);
        ovRow.Children.Add(new Border { Width = 8 });
        ovRow.Children.Add(addOv);
        ovRow.Children.Add(delOv);

        var panel = new StackPanel { Margin = new Thickness(10) };
        panel.Children.Add(Ui.Text("Pick a clock below, then click or drag over the hours to give them that clock. Click an hour number or a day name to paint a whole column or row.", muted: true, size: 12));
        panel.Children.Add(new Border { Height = 8 });
        panel.Children.Add(_palettePanel);
        panel.Children.Add(_weekGrid);
        panel.Children.Add(Ui.Caption("Specific dates (these win over the weekly grid)", 16));
        panel.Children.Add(_overrideList);
        panel.Children.Add(ovRow);

        RebuildWeek();
        RefreshOverrides();
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    /// <summary>The hour cell at a point of the week grid (its margin counts as part of it), or null.</summary>
    private (Border Cell, int Day, int Hour)? CellAt(Point p)
    {
        foreach (var c in _weekCells)
            if (c.Cell.Bounds.Inflate(c.Cell.Margin).Contains(p)) return c;
        return null;
    }

    private void RebuildWeek()
    {
        if (_palettePanel == null || _weekGrid == null) return;
        if (_brush != null && Data.FindClock(_brush) == null) _brush = null;

        // palette: one button per clock plus an eraser
        _palettePanel.Children.Clear();
        Button Brush(string text, Guid? id, string? color)
        {
            var b = new Button { Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 6, 0), Content = text, Tag = id };
            // the eraser follows the colour theme; clocks use their own colour with white text
            if (color == null)
            {
                b.SetResourceReference(Button.BackgroundProperty, "Panel2Brush");
                b.SetResourceReference(Button.ForegroundProperty, "TextBrush");
            }
            else
            {
                b.Background = Hex(color);
                b.Foreground = Brushes.White;
            }
            b.BorderThickness = new Thickness(_brush == id ? 3 : 1);
            b.SetResourceReference(Button.BorderBrushProperty, _brush == id ? "TextBrush" : "BorderBrush");
            b.Click += (_, _) => { _brush = id; RebuildWeek(); };
            return b;
        }
        _palettePanel.Children.Add(Brush("Empty", null, null));
        foreach (var c in Data.Clocks) _palettePanel.Children.Add(Brush(c.Name, c.Id, c.Color));

        // grid: hours across, days down
        _lastPainted = null;
        _weekCells.Clear();
        _weekGrid.Children.Clear();
        _weekGrid.RowDefinitions.Clear();
        _weekGrid.ColumnDefinitions.Clear();
        _weekGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        for (int h = 0; h < 24; h++) _weekGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        for (int d = 0; d < 8; d++) _weekGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(d == 0 ? 24 : 34) });

        var hand = new Cursor(StandardCursorType.Hand);
        for (int h = 0; h < 24; h++)
        {
            int hour = h;
            var head = new TextBlock { Text = h.ToString("00"), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Cursor = hand, Background = Brushes.Transparent };
            head.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            ToolTip.SetTip(head, "Paint this hour on every day");
            head.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(head).Properties.IsLeftButtonPressed) return;
                e.Handled = true;
                for (int d = 0; d < 7; d++) Data.Schedule.Set(d, hour, _brush);
                EndPaint();
            };
            InCell(_weekGrid, head, h + 1, 0);
        }
        for (int d = 0; d < 7; d++)
        {
            int day = d;
            var name = new TextBlock { Text = DayNames[d], VerticalAlignment = VerticalAlignment.Center, Cursor = hand, Background = Brushes.Transparent };
            name.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            ToolTip.SetTip(name, "Paint the whole day");
            name.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(name).Properties.IsLeftButtonPressed) return;
                e.Handled = true;
                for (int h = 0; h < 24; h++) Data.Schedule.Set(day, h, _brush);
                EndPaint();
            };
            InCell(_weekGrid, name, 0, d + 1);
            for (int h = 0; h < 24; h++)
            {
                var clock = Data.FindClock(Data.Schedule.Get(d, h));
                var cell = new Border
                {
                    Margin = new Thickness(1),
                    CornerRadius = new CornerRadius(3),
                    Child = new TextBlock
                    {
                        Text = clock == null ? "" : Short(clock.Name),
                        FontSize = 10, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
                    }
                };
                if (clock == null) cell.SetResourceReference(Border.BackgroundProperty, "Panel2Brush");
                else cell.Background = Hex(clock.Color);
                ToolTip.SetTip(cell, clock?.Name ?? "no clock");
                _weekCells.Add((cell, d, h));
                InCell(_weekGrid, cell, h + 1, d + 1);
            }
        }
    }

    private void PaintCell(Border cell, int day, int hour)
    {
        Data.Schedule.Set(day, hour, _brush);
        var clock = Data.FindClock(_brush);
        if (clock == null) cell.SetResourceReference(Border.BackgroundProperty, "Panel2Brush");
        else cell.Background = Hex(clock.Color);
        ToolTip.SetTip(cell, clock?.Name ?? "no clock");
        ((TextBlock)cell.Child!).Text = clock == null ? "" : Short(clock.Name);
    }

    private void EndPaint()
    {
        _painting = false;
        Save();
        RebuildWeek();
    }

    private void RefreshOverrides()
    {
        _ovClock.Items.Clear();
        _ovClock.Items.Add(new ComboItem<Guid?>(null, "(no programming)"));
        foreach (var c in Data.Clocks) _ovClock.Items.Add(new ComboItem<Guid?>(c.Id, c.Name));
        _ovClock.SelectedIndex = Math.Min(1, _ovClock.Items.Count - 1);

        _overrideList.Items.Clear();
        foreach (var o in Data.Schedule.Overrides)
            _overrideList.Items.Add($"{o.Date:yyyy-MM-dd}  {o.FromHour:00}:00 to {o.ToHour:00}:00  →  {Data.FindClock(o.ClockId)?.Name ?? "no programming"}");
    }

    private void AddOverride()
    {
        if (!DateTime.TryParseExact((_ovDate.Text ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        { Ui.Warn(this, "The date is written yyyy-mm-dd."); return; }
        if (!int.TryParse(_ovFrom.Text, out int from) || !int.TryParse(_ovTo.Text, out int to) || from < 0 || from > 23 || to < 1 || to > 24 || to <= from)
        { Ui.Warn(this, "Hours: start 0 to 23, end 1 to 24, and the end after the start."); return; }
        Data.Schedule.Overrides.Add(new DateOverride { Date = date, FromHour = from, ToHour = to, ClockId = (_ovClock.SelectedItem as ComboItem<Guid?>)?.Value });
        Save();
        RefreshOverrides();
    }

    // ===================================================================== tab 4: settings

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
            row.Children.Add(Ui.Row(caption, box, 260, 2));
            var h = Ui.Text(hint, muted: true, size: 11);
            h.Margin = new Thickness(260, 0, 0, 10);
            row.Children.Add(h);
            panel.Children.Add(row);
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

    private void Save() => _store.Save();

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
