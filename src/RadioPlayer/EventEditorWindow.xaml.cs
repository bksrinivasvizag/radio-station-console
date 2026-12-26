using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using RadioPlayer.Controls;
using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;
using RadioPlayer.Core.YouTube;

namespace RadioPlayer;

/// <summary>What the schedule editor asks the main window for.</summary>
public sealed class ScheduleEditorHost
{
    public required SchedulerService Scheduler { get; init; }
    /// <summary>Library search: the songs to add.</summary>
    public required Func<string, IReadOnlyList<TrackInfo>> Search { get; init; }
    /// <summary>Asks for categories of the database; what stands for each in a line (<see cref="CategorySource"/>). Null: cancelled.</summary>
    public required Func<Window, IReadOnlyList<string>?> FromDatabase { get; init; }
    /// <summary>The song playing now (its file, its name), or null.</summary>
    public required Func<(string Path, string Title)?> Playing { get; init; }
    /// <summary>The name of the player's own sound card, and the other cards.</summary>
    public required string MainCardName { get; init; }
    public required IReadOnlyList<AudioDevice> OtherCards { get; init; }
    /// <summary>Settings › Scheduler: warn when a schedule overlaps another one.</summary>
    public required bool WarnOverlap { get; init; }
    /// <summary>An option of the editor hidden in Settings › Show / hide.</summary>
    public required Func<string, bool> Hidden { get; init; }
    /// <summary>A YouTube video or playlist link read: its videos (link, title). Null: YouTube can't be read here.</summary>
    public Func<string, Task<IReadOnlyList<(string Url, string Title)>>>? ReadYouTube { get; init; }
}

/// <summary>
/// Add / edit a schedule (BK Audio Player's Scheduler editor): its running order (songs, and folders that each play some of theirs) or the music stopping,
/// its times (each with an optional "until"), the days, the sound card, how it starts and what comes after.
/// The schedule itself changes only when it is saved: <see cref="Result"/> is the edited copy.
/// </summary>
public partial class EventEditorWindow : Window
{
    public const string OptStop = "Stop the music", OptSearch = "Search the library", OptPlaylist = "Add a playlist",
        OptLive = "Add a YouTube live channel", OptPlaying = "Add the playing song", OptPaste = "Paste a YouTube link",
        OptCard = "Sound card", OptHow = "How it starts", OptFade = "Fade the playing song out before its time", OptReplace = "Replace the playlist",
        OptDatabase = "Add from the database";

    /// <summary>The parts of the editor that Settings › Show / hide can hide (group "Schedule editor").</summary>
    public static readonly string[] ShowHideOptions = { OptStop, OptSearch, OptDatabase, OptPlaylist, OptLive, OptPlaying, OptPaste, OptCard, OptHow, OptFade, OptReplace };

    /// <summary>The YouTube live channels of Settings › YouTube (name, live page): set by the main window.</summary>
    public static Func<IReadOnlyList<(string Name, string Url)>>? LiveChannels { get; set; }

    /// <summary>The schedule as saved (a copy of the one edited; the main window hands it to the Scheduler).</summary>
    public ScheduledEvent Result { get; }

    private sealed record CardChoice(string? Id, string Name, string Text);
    private sealed record SearchHit(string Path, string Name, string Text);

    private readonly ScheduledEvent? _existing;
    private readonly ScheduleEditorHost _host;
    private readonly List<ScheduleSong> _songs;
    private readonly List<ScheduleTime> _times;
    private DayFlags _days;
    private bool _saveAnyway;
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    private Grid _nameRow = null!;
    private TextBox _name = null!;
    private readonly Dictionary<ScheduleSource, ToggleButton> _kind = new();
    private StackPanel _songsBox = null!, _songList = null!, _mixRow = null!, _stopBox = null!;
    private TextBox? _search, _paste;
    private ListBox? _results;
    private TextBlock _pasteNote = null!;
    private ComboBox _mix = null!;
    private readonly Dictionary<ScheduleSong, string> _badNumbers = new();          // a folder's number box with no right number in it: what to say
    private readonly Dictionary<ScheduleSong, FolderTurn> _allSongs = new();        // a folder set to "all its songs": its conditions before
    private WrapPanel _chips = null!;
    private TextBox _at = null!, _until = null!;
    private string _atAdded = "07:00:00";          // the time box as it was made, or as last added: another time in it is still to be added
    private readonly Dictionary<string, RadioButton> _repeat = new();
    private DatePicker _date = null!;
    private WrapPanel _dayRow = null!;
    private StackPanel _cardPart = null!, _volRow = null!, _howPart = null!, _afterPart = null!;
    private ComboBox _card = null!;
    private Slider _vol = null!;
    private TextBlock _volText = null!;
    private readonly Dictionary<ScheduleStart, RadioButton> _start = new();
    private WrapPanel _fadeRow = null!;
    private CheckBox _fade = null!, _replace = null!, _enabled = null!;
    private TextBox _fadeSecs = null!;
    private readonly Dictionary<ScheduleAfter, RadioButton> _after = new();
    private TextBlock _problem = null!, _overlapText = null!;
    private Border _overlap = null!;

    /// <param name="preset">A new schedule from the calendar: its day, and its time in the time box (added when it is saved).</param>
    public EventEditorWindow(ScheduledEvent? existing, ScheduleEditorHost host, SchedulePreset? preset = null)
    {
        InitializeComponent();
        DarkTitleBar.Apply(this);
        _host = host;
        _existing = existing;
        Result = existing?.Clone() ?? preset?.New(DateTime.Today) ?? new ScheduledEvent { Enabled = true };
        Title = existing == null ? "New schedule" : "Edit schedule";
        _songs = Result.Songs.Select(s => s.Copy()).ToList();
        _times = Result.Times.Select(t => t.Copy()).ToList();
        _days = Result.Days == DayFlags.None ? DayFlags.All : Result.Days;
        MaxHeight = SystemParameters.WorkArea.Height - 40;
        Scroller.Content = Build();
        if (existing == null && preset?.At is { } at) _at.Text = at.ToString(@"hh\:mm\:ss");
        CornerHelp.Attach(this, WindowHelp.Schedule, _nameRow);
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); RunSearch(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (_results is { Visibility: Visibility.Visible }) _results.Visibility = Visibility.Collapsed;
            else Close();
            e.Handled = true;
        };
        Loaded += (_, _) => { _name.Focus(); _name.SelectAll(); };
        Closed += (_, _) => _searchTimer.Stop();
        Render();
    }

    private bool Hidden(string option) => _host.Hidden(option);

    // =================================================================== the window's parts

    private UIElement Build()
    {
        var root = new StackPanel { Margin = new Thickness(20, 16, 20, 18) };

        _name = new TextBox { Text = Result.Name, MaxLength = 80, ToolTip = "For example: Traffic control" };
        root.Children.Add(_nameRow = Ui.Row("Name", WithHint(_name, "For example: Traffic control"), 90));
        if (!_host.Scheduler.On)
            root.Children.Add(Warn("The Scheduler is off (Scheduler tab): no schedule plays until it is on again."));

        // ---- what it plays
        root.Children.Add(Ui.Caption("Songs", topMargin: 10));
        var kinds = new WrapPanel();
        foreach (var (k, label, tip) in new[]
                 {
                     (ScheduleSource.Songs, "Songs and folders", "A running order: songs, playlists, YouTube links, and folders that each play some of their songs"),
                     (ScheduleSource.Stop, "Stop the music", "At its time the music fades out and stops"),
                 })
        {
            if (k == ScheduleSource.Stop && Hidden(OptStop) && Result.Source != ScheduleSource.Stop) continue;
            var tb = new ToggleButton { Content = label, ToolTip = tip, Style = Ui.Style("ModeToggle"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 6), IsChecked = Result.Source == k };
            var kind = k;
            tb.Click += (_, _) => { Result.Source = kind; Problem(null); Render(); };
            _kind[k] = tb;
            kinds.Children.Add(tb);
        }
        root.Children.Add(kinds);
        root.Children.Add(_songsBox = BuildSongs());
        _stopBox = new StackPanel();
        _stopBox.Children.Add(Note("At its time the music fades out and stops — on the player's sound card, or the other sound card chosen below stops."));
        root.Children.Add(_stopBox);

        // ---- times
        root.Children.Add(Ui.Caption("Times", topMargin: 14));
        _chips = new WrapPanel();
        root.Children.Add(_chips);
        _at = new TextBox { Width = 82, Text = "07:00:00", TextAlignment = TextAlignment.Center, ToolTip = "The time it starts (HH:MM:SS — the seconds can be left out)" };
        _until = new TextBox { Width = 82, TextAlignment = TextAlignment.Center, ToolTip = "Optional: the time the scheduled songs stop (HH:MM:SS)" };
        var addTime = Ui.Button("Add this time", (_, _) => AddTime());
        addTime.Margin = new Thickness(10, 0, 0, 0);
        var line = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        line.Children.Add(Muted("Start  "));
        line.Children.Add(_at);
        line.Children.Add(Muted("   until  "));
        line.Children.Add(WithHint(_until, "--:--:--"));
        line.Children.Add(addTime);
        root.Children.Add(line);
        foreach (var box in new[] { _at, _until })
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { AddTime(); e.Handled = true; } };
        Info.AddTo(root, "“until” is optional: the scheduled songs stop at that time, then what you choose below. A YouTube live needs it; until then it reconnects by itself if it drops. Add as many times as you need.");

        // ---- days
        root.Children.Add(Ui.Caption("Play on", topMargin: 14));
        string sel = Result.Repeat == ScheduleRepeat.Date && Result.Date?.Date == DateTime.Today ? "today"
            : Result.Repeat switch { ScheduleRepeat.Date => "date", ScheduleRepeat.Days => "days", _ => "daily" };
        var repeatRow = new WrapPanel();
        foreach (var (k, label) in new[] { ("daily", "Every day"), ("today", "Today only"), ("date", "A date"), ("days", "Selected days") })
        {
            var rb = new RadioButton { Content = label, GroupName = "schRepeat", Margin = new Thickness(0, 0, 16, 0), IsChecked = sel == k };
            string key = k;
            rb.Checked += (_, _) => { if (key == "days" && _days == DayFlags.None) _days = DayFlags.All; RenderDays(); Render(); };
            _repeat[k] = rb;
            repeatRow.Children.Add(rb);
        }
        root.Children.Add(repeatRow);
        _date = new DatePicker { Width = 160, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), SelectedDate = Result.Date ?? DateTime.Today };
        root.Children.Add(_date);
        _dayRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        string[] names = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };
        for (int i = 0; i < 7; i++)
        {
            var flag = (DayFlags)(1 << i);
            var tb = new ToggleButton { Content = names[i], Tag = flag, Style = Ui.Style("ModeToggle"), Width = 46, Height = 30, Margin = new Thickness(0, 0, 4, 0) };
            tb.Click += (_, _) => { if (tb.IsChecked == true) _days |= flag; else _days &= ~flag; };
            _dayRow.Children.Add(tb);
        }
        RenderDays();
        root.Children.Add(_dayRow);

        // ---- sound card
        _cardPart = new StackPanel();
        _cardPart.Children.Add(Ui.Caption("Sound card", topMargin: 14));
        string? cur = string.IsNullOrEmpty(Result.Card) ? null : Result.Card;
        var cards = new List<CardChoice> { new(null, "", $"The player's sound output — {_host.MainCardName} (fades out the music)") };
        cards.AddRange(_host.OtherCards.Select(d => new CardChoice(d.Id, d.Name, $"{d.Name} — alongside the music")));
        if (cur != null && cards.All(c => c.Id != cur))
            cards.Add(new CardChoice(cur, Result.CardName, $"{(Result.CardName.Length > 0 ? Result.CardName : "Its sound card")} — not connected now"));
        _card = new ComboBox { ItemsSource = cards, DisplayMemberPath = nameof(CardChoice.Text), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 320, MaxWidth = 560 };
        _card.SelectedItem = cards.First(c => c.Id == cur);
        _card.SelectionChanged += (_, _) => Render();
        _cardPart.Children.Add(_card);
        _volRow = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        var volLine = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        volLine.Children.Add(Muted("Volume  "));
        _vol = new Slider { Minimum = 0, Maximum = 100, Value = Result.Volume, Width = 220, IsSnapToTickEnabled = true, TickFrequency = 1, VerticalAlignment = VerticalAlignment.Center };
        _volText = new TextBlock { Text = Result.Volume.ToString(CultureInfo.InvariantCulture), Width = 34, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _vol.ValueChanged += (_, _) => _volText.Text = ((int)_vol.Value).ToString(CultureInfo.InvariantCulture);
        volLine.Children.Add(_vol);
        volLine.Children.Add(_volText);
        _volRow.Children.Add(volLine);
        Info.AddTo(_volRow, "Another card plays them alongside the music, with its own volume.");
        _cardPart.Children.Add(_volRow);
        root.Children.Add(_cardPart);

        // ---- how it starts
        _howPart = new StackPanel();
        _howPart.Children.Add(Ui.Caption("How it starts", topMargin: 14));
        Info.AddTo(_howPart, "The scheduled songs are shown in amber in the playlist, and each leaves the playlist when it has played.");
        var howRow = new WrapPanel();
        foreach (var (k, label, tip) in new[]
                 {
                     (ScheduleStart.Cut, "At its time — the music fades out", "The playing song fades out at the time (or from the seconds chosen below) and the scheduled songs play"),
                     (ScheduleStart.AfterSong, "When the playing song ends", "It waits for the playing song to end: it may start a little after its time"),
                     (ScheduleStart.Over, "Over the music (it goes quieter)", "Like a jingle: the music goes quieter while it plays, then comes back"),
                 })
        {
            var rb = new RadioButton { Content = label, ToolTip = tip, GroupName = "schStart", Margin = new Thickness(0, 0, 16, 2), IsChecked = Result.Start == k };
            rb.Checked += (_, _) => Render();
            _start[k] = rb;
            howRow.Children.Add(rb);
        }
        _howPart.Children.Add(howRow);
        root.Children.Add(_howPart);
        _fade = new CheckBox { Content = "Before its time, fade the playing song out — starting", IsChecked = Result.FadeBefore > 0, VerticalAlignment = VerticalAlignment.Center };
        _fade.Click += (_, _) => Render();
        _fadeSecs = new TextBox { VerticalAlignment = VerticalAlignment.Center, Width = 48, Text = (Result.FadeBefore > 0 ? Result.FadeBefore : 10).ToString(CultureInfo.InvariantCulture), TextAlignment = TextAlignment.Center, Margin = new Thickness(6, 0, 6, 0),
                                  ToolTip = $"1 to {ScheduledEvent.FadeBeforeMax} seconds" };
        _fadeRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        _fadeRow.Children.Add(_fade);
        _fadeRow.Children.Add(_fadeSecs);
        _fadeRow.Children.Add(Muted("seconds before"));
        root.Children.Add(_fadeRow);
        Info.AddTo(root, "The scheduled songs then start exactly at the time.");

        // ---- after
        _afterPart = new StackPanel();
        _afterPart.Children.Add(Ui.Caption("After the scheduled songs", topMargin: 14));
        var afterRow = new WrapPanel();
        foreach (var (k, label) in new[] { (ScheduleAfter.Resume, "Go back to the interrupted song"), (ScheduleAfter.Next, "Next song in the playlist"), (ScheduleAfter.Stop, "Stop") })
        {
            var rb = new RadioButton { Content = label, GroupName = "schAfter", Margin = new Thickness(0, 0, 16, 0), IsChecked = Result.After == k };
            _after[k] = rb;
            afterRow.Children.Add(rb);
        }
        _afterPart.Children.Add(afterRow);
        root.Children.Add(_afterPart);
        _replace = new CheckBox { Content = "Replace the playlist: the scheduled songs become the new playlist", IsChecked = Result.Replace, Margin = new Thickness(0, 12, 0, 0),
                                  ToolTip = "At its time the playlist is cleared, the scheduled songs are put in and play" };
        _replace.Click += (_, _) => Render();
        root.Children.Add(_replace);

        _enabled = new CheckBox { Content = "This schedule is on", IsChecked = Result.Enabled, Margin = new Thickness(0, 14, 0, 0) };
        root.Children.Add(_enabled);

        _problem = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
        _problem.SetResourceReference(TextBlock.ForegroundProperty, "WarnBrush");
        root.Children.Add(_problem);

        var ov = new StackPanel();
        var ovTitle = new TextBlock { Text = "This schedule overlaps another one", FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        ovTitle.SetResourceReference(TextBlock.ForegroundProperty, "WarnBrush");
        ov.Children.Add(ovTitle);
        _overlapText = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        ov.Children.Add(_overlapText);
        ov.Children.Add(Note("Two schedules on the same sound card can't play together: the later one waits until the first one's songs have played."));
        var anyway = Ui.Button("Save anyway", (_, _) => { _saveAnyway = true; Save(); });
        anyway.HorizontalAlignment = HorizontalAlignment.Left;
        anyway.Margin = new Thickness(0, 8, 0, 0);
        ov.Children.Add(anyway);
        _overlap = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(12, 8, 12, 10), Margin = new Thickness(0, 10, 0, 0), Child = ov, Visibility = Visibility.Collapsed };
        _overlap.SetResourceReference(Border.BorderBrushProperty, "WarnBrush");
        _overlap.SetResourceReference(Border.BackgroundProperty, "Panel2Brush");
        root.Children.Add(_overlap);

        var save = Ui.Button("Save", (_, _) => { _saveAnyway = false; Save(); }, primary: true, minWidth: 90);
        var cancel = Ui.Button("Cancel", (_, _) => Close(), minWidth: 90);
        root.Children.Add(Ui.ButtonBar(cancel, save));
        return root;
    }

    private StackPanel BuildSongs()
    {
        var box = new StackPanel { Margin = new Thickness(0, 2, 0, 0) };
        _songList = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        box.Children.Add(_songList);

        _mixRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        _mixRow.Children.Add(Muted("Each time play  "));
        _mix = Choice(190, (int)Result.Mix, _ => { }, "all, in this order", "all, the songs shuffled", "one line, in turn", "one line, at random");
        _mixRow.Children.Add(_mix);
        _mixRow.Children.Add(new Info { Text = "All, in this order: line 1, then line 2, and so on. Shuffled: the same songs in another order each time. "
            + "One line, in turn: line 1 at the first time, line 2 at the next time, and so on. One line, at random: any line, never the same one twice in a row." });
        box.Children.Add(_mixRow);

        if (!Hidden(OptSearch))
        {
            _search = new TextBox { ToolTip = "Type part of a song's name, artist or album" };
            _search.TextChanged += (_, _) => { _searchTimer.Stop(); _searchTimer.Start(); };
            _search.KeyDown += (_, e) =>
            {
                if (_results is not { Visibility: Visibility.Visible, Items.Count: > 0 }) return;
                if (e.Key == Key.Down) { _results.SelectedIndex = 0; (_results.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus(); e.Handled = true; }
                else if (e.Key == Key.Enter && _results.Items[0] is SearchHit hit) { AddSong(hit.Path, hit.Name); e.Handled = true; }
            };
            var s = WithHint(_search, "Search the library to add songs…");
            s.Margin = new Thickness(0, 8, 0, 0);
            box.Children.Add(s);
            _results = new ListBox { MaxHeight = 200, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 0), DisplayMemberPath = nameof(SearchHit.Text) };
            _results.MouseLeftButtonUp += (_, _) => { if (_results.SelectedItem is SearchHit hit) AddSong(hit.Path, hit.Name); };
            _results.KeyDown += (_, e) => { if (e.Key == Key.Enter && _results.SelectedItem is SearchHit hit) { AddSong(hit.Path, hit.Name); e.Handled = true; } };
            box.Children.Add(_results);
        }

        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(Small("Add folders…", "One line for each folder: it plays some of its songs each time — how many and in which order, you choose on its line", AddFolders));
        if (!Hidden(OptDatabase))
            buttons.Children.Add(Small("Add from the database…", "One line for each category: it plays some of its songs each time, like a folder", () =>
            {
                foreach (var c in _host.FromDatabase(this) ?? Array.Empty<string>()) AddSong(c, "", turn: new FolderTurn());
            }));
        buttons.Children.Add(Small("Add files…", "Songs on this computer, a network drive or a USB drive", AddFiles));
        if (!Hidden(OptPlaylist))
            buttons.Children.Add(Small("Add a playlist…", "A playlist file (.m3u): its songs play, as the playlist is at the time", AddPlaylist));
        if (!Hidden(OptLive) && (LiveChannels?.Invoke().Count ?? 0) > 0)
        {
            Button? live = null;
            live = Small("Add a YouTube live channel…", "A YouTube live channel of Settings › YouTube: what it streams live at the time", () => LiveMenu(live!));
            buttons.Children.Add(live);
        }
        if (!Hidden(OptPlaying))
            buttons.Children.Add(Small("Add the playing song", "The song on air now", AddPlaying));
        box.Children.Add(buttons);

        if (!Hidden(OptPaste))
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
            var add = Ui.Button("Add", (_, _) => _ = AddPastedAsync());
            add.Margin = new Thickness(6, 0, 0, 0);
            DockPanel.SetDock(add, Dock.Right);
            row.Children.Add(add);
            _paste = new TextBox { ToolTip = "A YouTube video, a playlist, or a channel's live page (…/live) — or a song's file" };
            _paste.KeyDown += (_, e) => { if (e.Key == Key.Enter) { _ = AddPastedAsync(); e.Handled = true; } };
            row.Children.Add(WithHint(_paste, "Or paste a YouTube link — a video, a playlist, or a channel's live page (…/live)"));
            box.Children.Add(row);
        }
        Info.AddTo(box, "No song of a folder plays again until every song in it (and its subfolders) has played; songs added to the folder join in, and a skipped time uses up no song. "
            + "Songs on a network drive (NAS) or a USB drive are copied to this computer (a folder's next songs too), so they play even when the NAS is off or the pendrive is out.");
        _pasteNote = Note("");
        _pasteNote.Visibility = Visibility.Collapsed;
        box.Children.Add(_pasteNote);
        return box;
    }

    // =================================================================== showing what is chosen

    private ScheduleSource Source => Result.Source;
    private CardChoice? Card => _card.SelectedItem as CardChoice;
    private bool OtherCard => Card?.Id != null;
    private ScheduleStart Start => _start.FirstOrDefault(kv => kv.Value.IsChecked == true).Key;

    private void Render()
    {
        foreach (var (k, tb) in _kind) tb.IsChecked = Source == k;
        _songsBox.Visibility = Source == ScheduleSource.Songs ? Visibility.Visible : Visibility.Collapsed;
        _stopBox.Visibility = Source == ScheduleSource.Stop ? Visibility.Visible : Visibility.Collapsed;
        RenderSongs();
        RenderTimes();

        string sel = _repeat.First(kv => kv.Value.IsChecked == true).Key;
        _date.Visibility = sel == "date" ? Visibility.Visible : Visibility.Collapsed;
        _dayRow.Visibility = sel == "days" ? Visibility.Visible : Visibility.Collapsed;

        bool stop = Source == ScheduleSource.Stop;
        _cardPart.Visibility = !Hidden(OptCard) || OtherCard ? Visibility.Visible : Visibility.Collapsed;
        _volRow.Visibility = OtherCard && !stop ? Visibility.Visible : Visibility.Collapsed;
        bool replace = _replace.IsChecked == true;
        bool main = !OtherCard && !stop;
        _howPart.Visibility = main && !replace && (!Hidden(OptHow) || Start != ScheduleStart.Cut) ? Visibility.Visible : Visibility.Collapsed;
        var start = replace ? ScheduleStart.Cut : Start;
        _fadeRow.Visibility = main && start == ScheduleStart.Cut && (!Hidden(OptFade) || _fade.IsChecked == true) ? Visibility.Visible : Visibility.Collapsed;
        _fadeSecs.IsEnabled = _fade.IsChecked == true;
        _afterPart.Visibility = main && !replace && start != ScheduleStart.Over ? Visibility.Visible : Visibility.Collapsed;
        // "when the playing song ends": nothing is interrupted, so there is no song to go back to
        _after[ScheduleAfter.Resume].Visibility = start == ScheduleStart.AfterSong ? Visibility.Collapsed : Visibility.Visible;
        if (start == ScheduleStart.AfterSong && _after[ScheduleAfter.Resume].IsChecked == true) _after[ScheduleAfter.Next].IsChecked = true;
        _replace.Visibility = main && start != ScheduleStart.Over && (!Hidden(OptReplace) || replace) ? Visibility.Visible : Visibility.Collapsed;
        if (_overlap.Visibility == Visibility.Visible) _overlap.Visibility = Visibility.Collapsed;
    }

    private void RenderSongs()
    {
        _songList.Children.Clear();
        _badNumbers.Clear();
        _mixRow.Visibility = _songs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (_songs.Count == 0)
        {
            _songList.Children.Add(Muted("Nothing yet — add a folder or files, search the library, or paste a YouTube link."));
            return;
        }
        for (int i = 0; i < _songs.Count; i++)
        {
            var s = _songs[i];
            int idx = i;
            bool folder = IsFolderLine(s);
            var row = new Grid { Margin = new Thickness(0, 1, 0, 1) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(Muted((i + 1).ToString(CultureInfo.InvariantCulture)));
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock { Text = s.Title, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            title.ToolTip = s.From ?? s.Path;
            text.Children.Add(title);
            SongWhere where;
            try { where = _host.Scheduler.Copies.WhereInEditor(s); } catch { where = SongWhere.Gone; }
            var sub = Muted(folder ? FolderWords(s, where) : ScheduleCopies.Words(where) + PlaceOf(s));
            sub.FontSize = 11;
            sub.TextTrimming = TextTrimming.CharacterEllipsis;
            sub.TextWrapping = TextWrapping.NoWrap;
            if (folder) sub.ToolTip = sub.Text;
            if (where == SongWhere.Gone) sub.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
            else if (!folder && where is SongWhere.Remote or SongWhere.Waiting) sub.SetResourceReference(TextBlock.ForegroundProperty, "WarnBrush");
            text.Children.Add(sub);
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            if (folder)
            {
                var rule = FolderRule(s);
                Grid.SetColumn(rule, 2);
                row.Children.Add(rule);
            }
            var tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var up = ArrowBtn("▲", "Up", () => MoveSong(idx, -1));
            up.IsEnabled = idx > 0;
            var down = ArrowBtn("▼", "Down", () => MoveSong(idx, 1));
            down.IsEnabled = idx < _songs.Count - 1;
            tools.Children.Add(up);
            tools.Children.Add(down);
            tools.Children.Add(IconBtn("x", "Take it out", () => { _songs.RemoveAt(idx); Problem(null); RenderSongs(); }));
            Grid.SetColumn(tools, 3);
            row.Children.Add(tools);
            _songList.Children.Add(row);
        }
    }

    private static bool IsFolderLine(ScheduleSong s)
        => s.Turn != null || (!ScheduleCopies.IsYouTube(s.Path) && !TrackInfo.IsAudioFile(s.From ?? s.Path) && !IsPlaylistFile(s.Path));

    /// <summary>A folder's own conditions: how many of its songs (or minutes, or all), in which order, and its round.</summary>
    private StackPanel FolderRule(ScheduleSong s)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 6, 0) };
        var turn = s.Turn;
        if (turn != null)
        {
            var n = new TextBox { Width = 40, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Text = (turn.ByTime ? turn.Minutes : turn.PerRun).ToString(CultureInfo.InvariantCulture) };
            n.ToolTip = turn.ByTime ? $"How many minutes of songs each time (1 to {ScheduledEvent.MinutesMax})" : $"How many songs each time (1 to {ScheduledEvent.PerRunMax})";
            n.TextChanged += (_, _) =>
            {
                int max = turn.ByTime ? ScheduledEvent.MinutesMax : ScheduledEvent.PerRunMax;
                if (int.TryParse((n.Text ?? "").Trim(), out int v) && v >= 1 && v <= max)
                {
                    if (turn.ByTime) turn.Minutes = v; else turn.PerRun = v;
                    _badNumbers.Remove(s);
                }
                else _badNumbers[s] = turn.ByTime ? $"“{s.Title}”, minutes: a number from 1 to {max}." : $"“{s.Title}”, songs each time: a number from 1 to {max}.";
            };
            p.Children.Add(n);
        }
        var how = Choice(100, turn == null ? 2 : turn.ByTime ? 1 : 0, k =>
        {
            if (k == 2) { if (s.Turn != null) _allSongs[s] = s.Turn; s.Turn = null; }
            else
            {
                s.Turn ??= _allSongs.GetValueOrDefault(s) ?? new FolderTurn();
                s.Turn.Limit = k == 1 ? "time" : "count";
            }
            RenderSongs();
        }, "songs", "minutes", "all its songs");
        how.Margin = new Thickness(4, 0, 0, 0);
        how.ToolTip = "Songs: that many songs each time. Minutes: as many whole songs as fit in that time (longer songs are left out). All its songs: the whole folder, by name.";
        p.Children.Add(how);
        if (turn == null) return p;

        var order = Choice(96, turn.ByName ? 1 : 0, k => turn.Order = k == 1 ? "name" : "random", "at random", "by name");
        order.Margin = new Thickness(4, 0, 0, 0);
        order.ToolTip = "At random, or by name: 1, 2, 3… (2 before 10), going on from where it stopped last time";
        p.Children.Add(order);
        if (RoundOf(s) is { Played.Count: > 0 })
            p.Children.Add(IconBtn("undo", "Start this folder's round again: every song of it can play again from now", () => _ = RestartAsync(s)));
        return p;
    }

    private static ComboBox Choice(double width, int at, Action<int> chosen, params string[] items)
    {
        var c = new ComboBox { Width = width, VerticalAlignment = VerticalAlignment.Center, ItemsSource = items, SelectedIndex = at };
        c.SelectionChanged += (_, _) => { if (c.SelectedIndex >= 0 && c.SelectedIndex != at) { at = c.SelectedIndex; chosen(at); } };
        return c;
    }

    /// <summary>The round of a folder as the schedule has it now (null: a folder that is new in it).</summary>
    private ScheduleRot? RoundOf(ScheduleSong s)
        => _existing?.Songs.FirstOrDefault(l => l.Turn?.Rot != null && string.Equals(l.Path, s.Path, StringComparison.OrdinalIgnoreCase))?.Turn!.Rot;

    /// <summary>Under a folder's name: "4 of 20 played · Music › Telugu".</summary>
    private string FolderWords(ScheduleSong s, SongWhere where)
    {
        if (CategorySource.Is(s.Path))
            return where == SongWhere.Gone ? "The category is not in the database" : s.Turn != null && RoundOf(s) is { Total: > 0 } done ? $"{done.Played.Count} of {done.Total} played · from the database" : "From the database";
        if (where == SongWhere.Gone) return "The folder can't be found" + PlaceOf(s);
        string place = PlaceOf(s).TrimStart(' ', '·');
        return s.Turn != null && RoundOf(s) is { Total: > 0 } r ? $"{r.Played.Count} of {r.Total} played · {place}" : place.Length > 0 ? place : "A folder";
    }

    /// <summary>" · Jingles › Station" — where a song is (its last two folders); a network / USB song says so.</summary>
    private string PlaceOf(ScheduleSong s)
    {
        string p = s.From ?? s.Path;
        if (ScheduleCopies.IsYouTube(p)) return "";
        try
        {
            bool file = TrackInfo.IsAudioFile(p) || IsPlaylistFile(p);
            string? dir = file ? Path.GetDirectoryName(p) : p;
            if (string.IsNullOrEmpty(dir)) return "";
            var parts = dir.TrimEnd('\\', '/').Split('\\', '/').Where(x => x.Length > 0 && !x.EndsWith(':')).ToList();
            string kind = IsPlaylistFile(p) ? " · a playlist" : "";
            if (_host.Scheduler.Copies.NeedsCopy(p) || s.From != null)
                return " · from a network / USB drive" + (parts.Count > 0 ? " › " + parts[^1] : "") + kind;
            return (parts.Count > 0 ? " · " + string.Join(" › ", parts.TakeLast(2)) : "") + kind;
        }
        catch { return ""; }
    }

    private static bool IsPlaylistFile(string p) => p.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);

    private void RenderTimes()
    {
        _chips.Children.Clear();
        if (_times.Count == 0) _chips.Children.Add(Muted("No time yet — type the start (and an “until” if you like) below and press “Add this time”."));
        foreach (var t in _times.OrderBy(x => x.At))
        {
            var chip = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 3, 4, 3), Margin = new Thickness(0, 0, 6, 6), BorderThickness = new Thickness(1) };
            chip.SetResourceReference(Border.BackgroundProperty, "Panel2Brush");
            chip.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = t.At.ToString(@"hh\:mm\:ss") + (t.Until is { } u ? " – " + u.ToString(@"hh\:mm\:ss") : ""), VerticalAlignment = VerticalAlignment.Center });
            var entry = t;
            var x = IconBtn("x", "Take this time out", () => { _times.Remove(entry); RenderTimes(); });
            x.Width = 22;
            x.Height = 22;
            sp.Children.Add(x);
            chip.Child = sp;
            _chips.Children.Add(chip);
        }
    }

    private void RenderDays()
    {
        foreach (ToggleButton tb in _dayRow.Children) tb.IsChecked = (_days & (DayFlags)tb.Tag) != 0;
    }

    // =================================================================== adding songs

    private bool AddSong(string path, string name, bool quiet = false, FolderTurn? turn = null)
    {
        if (_songs.Count >= ScheduledEvent.SongsMax) { Problem($"A schedule can have up to {ScheduledEvent.SongsMax} lines."); return false; }
        int there = _songs.Count(s => string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase) || string.Equals(s.From, path, StringComparison.OrdinalIgnoreCase));
        if (there > 0 && quiet) return false;
        var line = new ScheduleSong { Path = path, Name = name.Trim(), Turn = turn };
        _songs.Add(line);
        if (!quiet) Problem(null);
        // (a jingle between the folders may be there more than once)
        if (!quiet) Note(_pasteNote, there > 0 ? $"“{line.Title}” is in the list {there + 1} times now." : "");
        RenderSongs();
        return true;
    }

    private void RunSearch()
    {
        if (_search == null || _results == null) return;
        string q = _search.Text.Trim();
        if (q.Length < 2) { _results.Visibility = Visibility.Collapsed; return; }
        IReadOnlyList<TrackInfo> found;
        try { found = _host.Search(q); } catch { found = Array.Empty<TrackInfo>(); }
        _results.ItemsSource = found.Take(50).Select(t =>
        {
            string nm = t.DisplayName.Length > 0 ? t.DisplayName : ScheduledEvent.SongName(t.Path);
            return new SearchHit(t.Path, nm, t.Duration > TimeSpan.Zero ? $"{nm}   ·   {(int)t.Duration.TotalMinutes}:{t.Duration.Seconds:00}" : nm);
        }).ToList();
        _results.Visibility = found.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddPlaylist()
    {
        var dlg = new OpenFileDialog { Filter = "Playlists|*.m3u;*.m3u8|All files|*.*", Title = "Add a playlist" };
        if (dlg.ShowDialog(this) != true) return;
        AddSong(dlg.FileName, Path.GetFileNameWithoutExtension(dlg.FileName) + " (playlist)");
    }

    private void AddFiles()
    {
        var dlg = new OpenFileDialog { Multiselect = true, Title = "Add files",
                                       Filter = "Songs|*.mp3;*.wav;*.flac;*.ogg;*.m4a;*.aac;*.wma;*.opus|All files|*.*" };
        if (dlg.ShowDialog(this) != true) return;
        int added = dlg.FileNames.Count(f => AddSong(f, "", quiet: true));
        Problem(added < dlg.FileNames.Length ? $"{dlg.FileNames.Length - added} of them {(dlg.FileNames.Length - added == 1 ? "was" : "were")} in the list already." : null);
    }

    private void AddPlaying()
    {
        if (_host.Playing() is not { } p) { Problem("No song is playing now."); return; }
        if (p.Path.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !ScheduleCopies.IsYouTube(p.Path)) { Problem("The playing song is a stream: it can't be scheduled."); return; }
        AddSong(p.Path, p.Title);
    }

    private void LiveMenu(Button button)
    {
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        foreach (var (name, url) in LiveChannels?.Invoke() ?? Array.Empty<(string, string)>())
        {
            var item = new MenuItem { Header = name + " — live", ToolTip = url };
            item.Click += (_, _) =>
            {
                if (!AddSong(url, name + " — live")) return;
                if (string.IsNullOrWhiteSpace(_name.Text)) _name.Text = name + " — live";
                if (_times.Count > 0 && _times.Any(t => t.Until == null)) Problem("Give each time an “until”: a live stream never ends by itself.");
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    /// <summary>A pasted YouTube link (a video, a playlist: its videos, a channel's live page) — or a file's path.</summary>
    private async Task AddPastedAsync()
    {
        if (_paste == null) return;
        string text = _paste.Text.Trim().Trim('"');
        if (text.Length == 0) return;
        if (Path.IsPathFullyQualified(text) && (File.Exists(text) || Directory.Exists(text)))
        {
            if (AddSong(text, "", turn: Directory.Exists(text) ? new FolderTurn() : null)) _paste.Text = "";
            return;
        }
        var links = YouTubeUrl.FindAll(text);
        if (links.Count == 0) { Problem("That doesn't look like a YouTube link (or a song's file)."); return; }
        _paste.Text = "";
        int added = 0;
        foreach (var link in links)
        {
            if (link.ChannelPath != null)
            {
                string label = YouTubeUrl.ChannelLabel(link.LiveUrl) + " — live";
                if (AddSong(link.LiveUrl!, label, quiet: true)) added++;
                if (_times.Any(t => t.Until == null)) Problem("Give each time an “until”: a live stream never ends by itself.");
                continue;
            }
            string url = link.VideoId != null ? link.VideoUrl! : link.PlaylistUrl!;
            IReadOnlyList<(string Url, string Title)> videos = Array.Empty<(string, string)>();
            if (_host.ReadYouTube != null)
            {
                Note(_pasteNote, "Reading the link…");
                try { videos = await _host.ReadYouTube(url); }
                catch (Exception ex) { Note(_pasteNote, $"The link could not be read ({ex.Message.TrimEnd('.')})."); }
            }
            if (videos.Count == 0 && link.VideoId != null) videos = new[] { (link.VideoUrl!, "") };
            foreach (var (u, t) in videos)
                if (AddSong(u, t, quiet: true)) added++;
        }
        if (added > 0)
        {
            Note(_pasteNote, added == 1 ? "Added. A YouTube video is downloaded before its time (it needs the internet)." : $"{added} songs added. A YouTube video is downloaded before its time (it needs the internet).");
            if (_problem.Text.Length == 0 || !_problem.Text.Contains("until")) Problem(null);
        }
        else if (_pasteNote.Visibility != Visibility.Visible) Problem("Nothing new was added — those links are in the list already.");
    }

    private void MoveSong(int i, int delta)
    {
        int j = i + delta;
        if (j < 0 || j >= _songs.Count) return;
        (_songs[i], _songs[j]) = (_songs[j], _songs[i]);
        RenderSongs();
    }

    private void AddFolders()
    {
        var dlg = new OpenFolderDialog { Title = "Add folders to the running order", Multiselect = true };
        if (dlg.ShowDialog(this) != true) return;
        var folders = dlg.FolderNames;
        foreach (var f in folders) AddSong(f, "", turn: new FolderTurn());
    }

    private async Task RestartAsync(ScheduleSong s)
    {
        if (_existing == null) return;
        if (!Ui.Confirm(this, $"Start the round of “{s.Title}” again?\n\nEvery song of the {CategorySource.Word(s.Path)} can play again from now, even the ones that played in this round.")) return;
        Problem(await _host.Scheduler.RestartRoundAsync(_existing, s.Path));
        RenderSongs();
    }

    // =================================================================== times

    /// <summary>"7:05", "07:05:30", "0705" or "070530" as a time of day.</summary>
    public static TimeSpan? ParseClock(string? s)
    {
        s = (s ?? "").Trim().Replace('.', ':');
        if (s.Length == 0 || s.Contains('-')) return null;
        if (!s.Contains(':') && s.All(char.IsDigit))
        {
            if (s.Length is 3 or 4) s = s[..^2] + ":" + s[^2..];
            else if (s.Length is 5 or 6) s = s[..^4] + ":" + s[^4..^2] + ":" + s[^2..];
        }
        return TimeSpan.TryParseExact(s, new[] { @"h\:mm", @"hh\:mm", @"h\:mm\:ss", @"hh\:mm\:ss" }, CultureInfo.InvariantCulture, out var t) && t < TimeSpan.FromDays(1) ? t : null;
    }

    /// <summary>The time in the boxes as a time of the schedule — or why it can't be one.</summary>
    private (ScheduleTime? Time, string? Error) TimeEntry()
    {
        if (ParseClock(_at.Text) is not { } at) return (null, "Type the time it starts, like 07:00:00 (or 7:00).");
        TimeSpan? until = null;
        if (_until.Text.Trim().Length > 0)
        {
            if (ParseClock(_until.Text) is not { } u) return (null, "“until” must look like 07:30:00 — or leave it empty.");
            if (u == at) return (null, "The “until” time is the same as the start.");
            until = u;
        }
        return (new ScheduleTime { At = at, Until = until }, null);
    }

    private void AddTime()
    {
        var (t, err) = TimeEntry();
        if (t == null) { Problem(err); return; }
        _times.RemoveAll(x => x.Key == t.Key);
        _times.Add(t);
        Problem(null);
        _atAdded = _at.Text;
        _until.Text = "";
        RenderTimes();
        _at.Focus();
        _at.SelectAll();
    }

    // =================================================================== saving

    private void Save()
    {
        Problem(null);
        // a time typed but not added yet is taken
        if (_at.Text.Trim().Length > 0 && (_times.Count == 0 || _at.Text != _atAdded || _until.Text.Trim().Length > 0))
        {
            var (t, err) = TimeEntry();
            if (t == null) { Problem(err); return; }
            _times.RemoveAll(x => x.Key == t.Key);
            _times.Add(t);
            _atAdded = _at.Text;
            _until.Text = "";
            RenderTimes();
        }
        var ev = Result;
        ev.Name = _name.Text.Trim().Length > 0 ? _name.Text.Trim() : DefaultName();
        ev.Enabled = _enabled.IsChecked == true;
        ev.Songs = _songs.Select(s => s.Copy()).ToList();
        ev.Mix = _songs.Count > 1 ? (ScheduleMix)Math.Max(0, _mix.SelectedIndex) : ScheduleMix.All;
        if (ev.Source == ScheduleSource.Songs)
        {
            if (_badNumbers.Count > 0) { Problem(_badNumbers.Values.First()); return; }
            if (_songs.FirstOrDefault(s => IsFolderLine(s) && Path.IsPathFullyQualified(s.Path) && !_host.Scheduler.Copies.NeedsCopy(s.Path) && !Directory.Exists(s.Path)) is { } gone)
            {
                Problem($"The folder “{gone.Title}” can't be found.");
                return;
            }
        }
        ev.Times = _times.Select(t => t.Copy()).ToList();
        string sel = _repeat.First(kv => kv.Value.IsChecked == true).Key;
        ev.Repeat = sel switch { "today" or "date" => ScheduleRepeat.Date, "days" => ScheduleRepeat.Days, _ => ScheduleRepeat.Daily };
        ev.Date = sel == "today" ? DateTime.Today : sel == "date" ? _date.SelectedDate?.Date : null;
        ev.Days = sel == "days" ? _days : DayFlags.All;
        var card = Card;
        ev.Card = card?.Id;
        ev.CardName = card?.Id != null ? card.Name : "";
        ev.Volume = (int)_vol.Value;
        bool main = card?.Id == null && ev.Source != ScheduleSource.Stop;
        ev.Replace = main && _replace.IsChecked == true && _replace.Visibility == Visibility.Visible;
        ev.Start = ev.Replace ? ScheduleStart.Cut : Start;
        ev.FadeBefore = 0;
        if (main && ev.Start == ScheduleStart.Cut && _fade.IsChecked == true && _fadeRow.Visibility == Visibility.Visible)
        {
            if (!int.TryParse(_fadeSecs.Text.Trim(), out int f) || f < 1 || f > ScheduledEvent.FadeBeforeMax)
            {
                Problem($"Fade out before: a number of seconds from 1 to {ScheduledEvent.FadeBeforeMax}.");
                return;
            }
            ev.FadeBefore = f;
        }
        ev.After = _after.First(kv => kv.Value.IsChecked == true).Key;
        if (ev.Start == ScheduleStart.AfterSong && ev.After == ScheduleAfter.Resume) ev.After = ScheduleAfter.Next;

        if (SchedulerService.Check(ev) is { } problem) { Problem(problem + "."); return; }
        if (sel == "date" && ev.Date < DateTime.Today) { Problem("That date has passed — choose today or a later day."); return; }

        if (_host.WarnOverlap && !_saveAnyway)
        {
            IReadOnlyList<string> lines;
            try { lines = _host.Scheduler.Overlaps(ev, DateTime.Now); } catch { lines = Array.Empty<string>(); }
            if (lines.Count > 0)
            {
                _overlapText.Text = string.Join("\n", lines.Select(l => "— " + l));
                _overlap.Visibility = Visibility.Visible;
                _overlap.BringIntoView();
                return;
            }
        }
        DialogResult = true;
    }

    private string DefaultName() => Source switch
    {
        ScheduleSource.Stop => "Stop the music",
        _ when _songs.Count == 1 && _songs[0].Turn != null => _songs[0].Title + " in turn",
        _ => _songs.Count > 0 ? _songs[0].Title : "Schedule",
    };

    // =================================================================== little builders

    private void Problem(string? msg)
    {
        _problem.Text = msg ?? "";
        _problem.Visibility = string.IsNullOrEmpty(msg) ? Visibility.Collapsed : Visibility.Visible;
        if (!string.IsNullOrEmpty(msg)) _problem.BringIntoView();
    }

    private static void Note(TextBlock t, string text)
    {
        t.Text = text;
        t.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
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

    private static TextBlock Warn(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "WarnBrush");
        return t;
    }

    /// <summary>A text box with grey words in it while it is empty.</summary>
    internal static Grid WithHint(TextBox box, string hint)
    {
        var g = new Grid();
        var h = Muted(hint);
        h.IsHitTestVisible = false;
        h.TextWrapping = TextWrapping.NoWrap;
        h.TextTrimming = TextTrimming.CharacterEllipsis;
        h.Margin = new Thickness(6, 0, 6, 0);
        g.Children.Add(box);
        g.Children.Add(h);
        void Update() => h.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_, _) => Update();
        Update();
        return g;
    }

    private static Button Small(string text, string tip, Action click)
    {
        var b = new Button { Content = text, ToolTip = tip, Style = Ui.Style("SmallButton"), Margin = new Thickness(0, 0, 6, 6) };
        b.Click += (_, _) => click();
        return b;
    }

    private static Button IconBtn(string icon, string tip, Action click)
    {
        var b = new Button { Style = Ui.Style("BkIcon"), Width = 26, Height = 26, ToolTip = tip, Content = new Icon { Kind = icon, Width = 13, Height = 13 } };
        b.Click += (_, e) => { click(); e.Handled = true; };
        return b;
    }

    private static Button ArrowBtn(string arrow, string tip, Action click)
    {
        var b = new Button { Style = Ui.Style("BkIcon"), Width = 26, Height = 26, ToolTip = tip, Content = new TextBlock { Text = arrow, FontSize = 10 } };
        b.Click += (_, e) => { click(); e.Handled = true; };
        return b;
    }
}
