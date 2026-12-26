using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// The top strip (clock and next timed event, last track, on air, coming up next, station name), the next-hour strip under
/// the player, the Timeline tab, today's auto program in the Scheduler tab, the folder list of the Library tab,
/// and the Fade and Mute buttons.
/// </summary>
public partial class MainWindow
{
    private PlaylistItem? _onAirItem;
    private PlaylistItem? _lastItem;
    private DateTime _lastEndedAt;
    private int _timelineHours = 2;
    private readonly DispatcherTimer _plannedDebounce = new() { Interval = TimeSpan.FromMilliseconds(400) };

    private sealed record TimelineRow(DateTime At, string Time, IBrush Dot, CornerRadius DotRadius, string Title, string Sub, IBrush Back, string From, IBrush FromInk);
    private sealed record AutoHourRow(string Hour, string Clock, string Note, IBrush Dot, IBrush Back, double Fade, FontWeight Weight);

    private void InitStrip()
    {
        _plannedDebounce.Tick += (_, _) => { _plannedDebounce.Stop(); RefreshPlanned(); };
        _playlist.Items.CollectionChanged += (_, _) => { _plannedDebounce.Stop(); _plannedDebounce.Start(); };
        _auto.LogChanged += () => Dispatcher.UIThread.Post(() => { RefreshPlanned(); RefreshAutoToday(); AutoTabFollow(); });
        OnShown(TimelinePanel, RefreshTimeline);
        OnShown(SchedulerPanel, RefreshAutoToday);
        NextHourBar.SizeChanged += (_, _) => RefreshNextHour();
        _vis.Visibility.Changed += UpdateStripColumns;
        _vis.Visibility.Changed += ShowFolderRows;            // (the Favourites / history rows of the folder tree can be hidden)

        InitTopStrip();
        ShowLastTrack();
        RefreshFolderChecks();
        RefreshStrip(DateTime.Now);
    }

    /// <summary>Everything in the strip that changes with time; called by the UI timer.</summary>
    private void RefreshStrip(DateTime now)
    {
        DateText.Text = now.ToString("dddd, d MMMM yyyy");
        UpdateComingUp(now);
        UpdateNextEvent(now);
    }

    /// <summary>The playlist plan changed (track change, tracks added or moved): redraw what depends on it.</summary>
    private void RefreshPlanned()
    {
        RefreshNextHour();
        RefreshTimeline();
        UpdateComingUp(DateTime.Now);
    }

    private static IBrush Res(string key) => Ui.Brush(key);

    /// <summary>
    /// WPF's IsVisibleChanged: <paramref name="refresh"/> runs when the panel may have come into view (its tab was opened, or it
    /// was put in another box), after layout.
    /// </summary>
    private static void OnShown(Control panel, Action refresh)
    {
        void Queue() => Dispatcher.UIThread.Post(refresh, DispatcherPriority.Background);
        panel.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) Queue(); };
        panel.AttachedToVisualTree += (_, _) => Queue();
    }

    /// <summary>WPF's IsVisible: shown on screen (it and every panel around it are shown, and it is in the window).</summary>
    private static bool IsShown(Control c) => c.IsEffectivelyVisible && TopLevel.GetTopLevel(c) != null;

    // =================================================================== top strip

    /// <summary>Remembers the track that just went off air, for the Last track card.</summary>
    private void NoteOnAir(PlaylistItem? item)
    {
        if (_onAirItem != null && !ReferenceEquals(_onAirItem, item))
        {
            _lastItem = _onAirItem;
            _lastEndedAt = DateTime.Now;
            ShowLastTrack();
        }
        _onAirItem = item;
    }

    private void ShowLastTrack()
    {
        if (_lastItem == null)
        {
            LastTitleText.Text = "—";
            LastArtistText.Text = "Nothing has played yet";
            LastTimeText.Text = "";
            LastLengthChip.IsVisible = false;
            return;
        }
        LastTitleText.Text = _lastItem.Title;
        LastArtistText.Text = _lastItem.Artist;
        LastTimeText.Text = "ended " + _lastEndedAt.ToString("HH:mm");
        LastLengthText.Text = FormatTime(_lastItem.ListLength);
        LastLengthChip.IsVisible = true;
    }

    /// <summary>Coming up next card, and the "ends at" time on the On air card.</summary>
    private void UpdateComingUp(DateTime now)
    {
        ShowIdleWords();
        ShowPlayingOrigin();
        string ends = _engine.HasTrack && _playlist.CurrentEnds(now) is { } end ? "ends " + end.ToString("HH:mm:ss") : "";
        OnAirInfo.Text = ends.Length > 0 && _onAirFormat.Length > 0 ? ends + "  ·  " + _onAirFormat : ends;

        var next = _playlist.PeekNext();
        if (next == null)
        {
            // (nothing is queued, but AUTO knows what comes next)
            var auto = _auto.ComingNext();
            NextText.Text = auto is { At: not null } a ? a.Clock : "—";
            NextArtistText.Text = AutoWords(auto) ?? (_playlist.Items.Count == 0 ? "The playlist is empty" : "Nothing after this track");
            NextInText.Text = "";
            NextChips.IsVisible = false;
            return;
        }
        NextText.Text = next.Title;
        NextArtistText.Text = next.Artist;
        NextLengthText.Text = FormatTime(next.ListLength);
        NextChips.IsVisible = true;
        if (_playlist.NextStarts(now) is { } at)          // (a fade, a silence, a part of the song and the speed all count)
        {
            NextInText.Text = _engine.IsPaused ? "paused" : "in " + FormatTime(at - now);
            NextStartText.Text = "starts " + at.ToString("HH:mm:ss");
        }
        else if (_engine.HasTrack)
        {
            NextInText.Text = "";
            NextStartText.Text = "after this one";        // (a live stream: it has no end)
        }
        else
        {
            NextInText.Text = "";
            NextStartText.Text = "press play";
        }
    }

    /// <summary>Above the playlist: the clock, the schedule or the folder that the playing song is from ("Clock: Hindi Fillers").</summary>
    private void ShowPlayingOrigin()
    {
        var o = _playlist.CurrentItem is { } item ? SongOrigin.Of(item) : SongOrigin.None;
        FitPlayingOrigin(o.Words.Length > 0);
        string tip = $"On air now, from: {o.Words}";
        if (PlaylistOriginText.Text == o.Words) return;
        PlaylistOriginText.Text = o.Words;
        PlaylistOriginText.SetResourceReference(TextBlock.ForegroundProperty, o.Kind is OriginKind.Schedule or OriginKind.Ads ? "WarnBrush" : "InfoBrush");
        ToolTip.SetTip(PlaylistOriginChip, tip);
    }

    /// <summary>
    /// Those words only take the room that is free beside the buttons: a long name is cut short (its tip has all of it), and the
    /// buttons stay on their line.
    /// </summary>
    private void FitPlayingOrigin(bool any)
    {
        double width = 0;
        if (any && PlaylistTitleRow.Parent is DockPanel head)
        {
            double free = head.Bounds.Width - PlaylistSummaryChip.DesiredSize.Width - 32;          // (its own padding, the margins)
            foreach (Control c in head.Children) if (c != PlaylistTitleRow && c != PlaylistToolbar) free -= c.DesiredSize.Width;
            foreach (Control c in PlaylistToolbar.Children) free -= c.DesiredSize.Width;
            width = free >= 60 ? Math.Min(free, 190) : 0;                   // (a narrow player: the Timeline still says it)
        }
        if (width > 0) PlaylistOriginText.MaxWidth = width;
        PlaylistOriginChip.IsVisible = width > 0;
    }

    /// <summary>"AUTO starts it at 14:00"; null when auto mode is off or still getting ready.</summary>
    private static string? AutoWords((string Clock, DateTime? At)? next)
        => next is not { } n ? null : n.At is not { } at ? "AUTO has nothing more today" : at <= DateTime.Now ? "AUTO starts it now" : $"AUTO starts it at {at:HH:mm}";

    private string _cartName = "";
    private bool _cartIsJingle;

    /// <summary>
    /// The playlist is stopped: the On-air card says what is heard all the same (a jingle, a scheduled sound: the level bars move),
    /// and the empty playlist says what AUTO does next.
    /// </summary>
    private void ShowIdleWords()
    {
        bool track = _engine.HasTrack, sound = _engine.ActiveCarts > 0;
        CartText.Text = sound && track ? "♪ " + _cartName : "";                 // (over a song: beside ON AIR)
        var next = _auto.ComingNext();
        PlaylistHint.Text = next is not { } n ? "Drop audio files or folders here,\ndrag songs from the Library tab, or use the buttons above"
            : n.At is { } at ? $"AUTO is on\n“{n.Clock}” {(at <= DateTime.Now ? "starts now" : $"starts at {at:HH:mm}")}"
            : "AUTO is on, but no clock is planned for the rest of today.\nGive the coming hours a clock, or choose a default folder: Auto program › Week";
        if (track) return;

        PlayerArtistText.Text = next is { At: { } t } ? $"AUTO: “{next.Value.Clock}” {(t <= DateTime.Now ? "starts now" : $"starts at {t:HH:mm}")}"
            : _playlist.Items.Count == 0 ? "Add songs from the left to start" : "Press play to start the playlist";
        TitleText.Text = sound ? _cartName : "Nothing playing";
        ArtistText.Text = !sound ? PlayerArtistText.Text : _cartIsJingle ? "A jingle plays. The playlist is stopped." : "A scheduled sound plays. The playlist is stopped.";
        SetOnAirState(!sound ? "STOPPED" : _cartIsJingle ? "JINGLE" : "SCHEDULE", sound ? "WarnBrush" : "MutedBrush");
    }

    private void UpdateNextEvent(DateTime now)
    {
        var next = SchedulesAhead(now, now.AddDays(8)).FirstOrDefault();
        var ads = NextAdBreak(now);
        if (ads != null && (next == null || ads.At <= next.At))
        {
            NextEventText.Text = "Next ads " + WhenWords(ads.At, now);
            ToolTip.SetTip(NextEventText, $"{AdViews.NextBreak(ads, _ads.Options, now)}\n{string.Join(", ", ads.Slots.Where(s => !s.Skipped).Select(s => s.Ad.Name))}");
            return;
        }
        if (next == null)
        {
            NextEventText.Text = _scheduler.On ? "No schedules ahead" : "Scheduler off";
            ToolTip.SetTip(NextEventText, _scheduler.On ? "Add schedules (news, jingles, songs from a folder in turn, stop…) in the Scheduler tab"
                                                        : "The Scheduler is off (Scheduler tab): no schedule plays until it is on again");
            return;
        }
        var at = next.At;
        NextEventText.Text = "Next schedule " + WhenWords(at, now);
        ToolTip.SetTip(NextEventText, $"{NameOf(next.Event)}: {_scheduler.SongsWords(next.Event)} · {SchedulerService.HowWords(next.Event)} — {at:dddd HH:mm:ss}");
    }

    /// <summary>"10:30 · in 05:12", "Mon 10:30".</summary>
    private static string WhenWords(DateTime at, DateTime now)
    {
        var wait = at - now;
        return wait.TotalHours >= 24 ? at.ToString("ddd HH:mm")
             : wait.TotalHours >= 1 ? $"{at:HH:mm} · in {(int)wait.TotalHours} h {wait.Minutes:00} min"
             : $"{at:HH:mm} · in {(wait < TimeSpan.Zero ? TimeSpan.Zero : wait):mm\\:ss}";
    }

    // =================================================================== schedules ahead

    /// <summary>The ad breaks between two moments (none while the ads are off).</summary>
    private IEnumerable<AdBreak> AdsAhead(DateTime from, DateTime until) => _ads.Options.On ? _ads.Breaks(from, until) : Array.Empty<AdBreak>();

    /// <summary>The times schedules play between two moments (not the skipped ones), in order.</summary>
    private IEnumerable<ScheduleOccurrence> SchedulesAhead(DateTime from, DateTime until)
        => _scheduler.Upcoming(from, until).Where(o => !o.Skipped && o.At > from);

    // =================================================================== next-hour strip under the player

    private void RefreshNextHour()
    {
        NextHourBar.Children.Clear();
        double width = NextHourBar.Bounds.Width;
        if (width <= 0 || !IsShown(NextHourRow)) return;

        var now = DateTime.Now;
        var end = now.AddHours(1);
        double X(DateTime t) => Math.Clamp((t - now).TotalSeconds / 3600.0, 0, 1) * width;

        int n = 0;
        foreach (var c in _auto.Coming(now, end))          // (with AUTO on: also what it will queue)
        {
            var (start, stop, title, artist) = (c.Start, c.End, c.Title, c.Artist);
            string from = c.Origin.Words.Length > 0 ? $"\n{c.Origin.Words}" : "";
            double x = X(start);
            string name = string.IsNullOrWhiteSpace(artist) ? title : $"{artist} - {title}";
            var block = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(x, 0, 0, 0),
                Width = Math.Max(1, X(stop) - x - 1),
                CornerRadius = new CornerRadius(2),
                Opacity = n++ % 2 == 0 ? 0.85 : 0.5,
            };
            ToolTip.SetTip(block, $"{start:HH:mm:ss}  {name}{from}");
            block.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            NextHourBar.Children.Add(block);
        }

        string label = "";
        var ahead = SchedulesAhead(now, end).Select(o => (o.At, o.Label, Name: NameOf(o.Event), Tip: $"{o.Label}  {NameOf(o.Event)}"))
            .Concat(AdsAhead(now, end).Where(b => !b.Skipped).Select(b => (b.At, b.Label, Name: "Ads", Tip: $"{b.Label}  Ads: {string.Join(", ", b.Slots.Where(s => !s.Skipped).Select(s => s.Ad.Name))}")))
            .OrderBy(x => x.At).ToList();
        foreach (var o in ahead)
        {
            var mark = new Border { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(Math.Max(0, X(o.At) - 1), 0, 0, 0), Width = 3 };
            ToolTip.SetTip(mark, o.Tip);
            mark.SetResourceReference(Border.BackgroundProperty, "WarnBrush");
            NextHourBar.Children.Add(mark);
        }
        if (ahead.Count > 0) label = $"{ahead[0].Name} {ahead[0].Label}";
        NextHourLabel.Text = label;
    }

    // =================================================================== Timeline tab

    private void TimelineRange_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var b in new[] { Timeline1h, Timeline2h, TimelineDay }) b.Tag = ReferenceEquals(b, sender) ? "active" : "";
        _timelineHours = ReferenceEquals(sender, Timeline1h) ? 1 : ReferenceEquals(sender, Timeline2h) ? 2 : 24;
        RefreshTimeline();
    }

    private void RefreshTimeline()
    {
        if (!IsShown(TimelinePanel)) return;
        var now = DateTime.Now;
        var until = _timelineHours >= 24 ? now.Date.AddDays(1) : now.AddHours(_timelineHours);
        IBrush accent = Res("AccentBrush"), warn = Res("WarnBrush"), accent2 = Res("Accent2Brush"), panel2 = Res("Panel2Brush"), info = Res("InfoBrush"), none = Brushes.Transparent;
        IBrush InkOf(SongOrigin o) => o.Kind is OriginKind.Schedule or OriginKind.Ads ? warn : info;       // (what a song plays for, in small bright letters)

        var rows = new List<TimelineRow>();
        var coming = _auto.Coming(now, until);
        foreach (var c in coming)
        {
            // (a clock of the auto program, and then its songs: those in the playlist and those AUTO will put there)
            if (c.NewClock != null)
                rows.Add(new TimelineRow(c.Start, c.Start.ToString("HH:mm:ss"), accent2, new CornerRadius(2), c.Origin.Words, $"{c.ClockTracks} track{(c.ClockTracks == 1 ? "" : "s")}{(c.NewClock == ProgramData.DefaultClockName ? "" : " from this clock")}", none, "", info));
            bool onAir = c.Item != null && ReferenceEquals(c.Item, _playlist.CurrentItem);
            rows.Add(new TimelineRow(c.Start, c.Start.ToString("HH:mm:ss"), accent, new CornerRadius(5), c.Title,
                $"{(string.IsNullOrWhiteSpace(c.Artist) ? "" : c.Artist + " · ")}{FormatTime(c.Length)}{(onAir ? " · on air now" : "")}", onAir ? panel2 : none, c.Origin.Words, InkOf(c.Origin)));
        }
        if (_playlist.CurrentItem == null)
        {
            // stopped: list what is waiting, without times
            foreach (var item in _playlist.Items.Where(i => !i.IsPlayed && !i.IsMissing && coming.All(c => c.Item != i)).Take(40))
            {
                var origin = SongOrigin.Of(item);
                rows.Add(new TimelineRow(now, "waiting", accent, new CornerRadius(5), item.Title,
                    $"{(string.IsNullOrWhiteSpace(item.Artist) ? "" : item.Artist + " · ")}{FormatTime(item.ListLength)}", none, origin.Words, InkOf(origin)));
            }
        }
        int first = 0;                                         // (at the same time as a clock the ads go first, then the schedule)
        foreach (var b in AdsAhead(now, until))
            rows.Insert(first++, new TimelineRow(b.At, b.At.ToString("HH:mm:ss"), warn, new CornerRadius(2), SongOrigin.OfAds(b.Name).Words + (b.Skipped ? " — skipped" : ""),
                b.Skipped ? "Skipped (Ads › Today's breaks): nothing plays" : $"{string.Join(", ", b.Slots.Where(s => !s.Skipped).Select(s => s.Ad.Name))} · {AdReport.Length(b.Seconds)} · {AdViews.StartWords(_ads.Options)}", none, "", warn));
        foreach (var o in _scheduler.Upcoming(now, until).Where(o => o.At > now))      // the schedules (in amber, as their songs in the playlist)
        {
            var ev = o.Event;
            rows.Insert(first++, new TimelineRow(o.At, o.At.ToString("HH:mm:ss"), warn, new CornerRadius(2), SongOrigin.OfSchedule(NameOf(ev)).Words + (o.Skipped ? " — skipped" : ""),
                o.Skipped ? "Skipped (Coming up › Skip): nothing plays" : $"{_scheduler.SongsWords(ev)} · {SchedulerService.HowWords(ev)}{(o.End is { } e ? $" · until {e:HH:mm}" : "")}", none, "", warn));
        }
        // (drawn again only when it looks different: a whole day of AUTO is a long list)
        var shown = rows.OrderBy(r => r.At).Take(400).Select(r => r with { At = default }).ToList();
        if (TimelineList.ItemsSource is not List<TimelineRow> old || !old.SequenceEqual(shown)) TimelineList.ItemsSource = shown;
        TimelineNow.Text = now.ToString("HH:mm");
    }

    // =================================================================== Scheduler tab: today's auto program

    private void RefreshAutoToday()
    {
        if (!IsShown(SchedulerPanel)) return;
        var today = DateTime.Today;
        var log = _auto.Log is { } l && l.Date.Date == today ? l : null;
        if (log == null && _dayLogs.Exists(today))
        {
            try { log = _dayLogs.Load(today); } catch { /* shown as "no day log" */ }
        }
        if (log == null || log.Entries.Count == 0)
        {
            AutoTodayList.ItemsSource = null;
            ShowAutoToday(false);
            AutoTodayNote.Text = $"no day log · AUTO {(_auto.Enabled ? "ON" : "off")}";
            return;
        }

        ShowAutoToday(true);
        var now = DateTime.Now;
        // the part of the day that runs now (an hour, or a program): the last one that has begun, unless it ended early in an hour before
        var parts = log.Parts();
        var blockNow = parts.LastOrDefault(p => today.AddMinutes(p.From) <= now) is { Entries: not null } b
                       && (b.From / 60 == now.Hour || b.Entries.Max(x => x.PlannedEnd) > now) ? b.From : -1;
        IBrush accent = Res("AccentBrush"), accent2 = Res("Accent2Brush"), muted = Res("MutedBrush"), panel2 = Res("Panel2Brush"), none = Brushes.Transparent;
        var rows = parts.Select(p =>
        {
            bool current = p.From == blockNow, past = !current && today.AddMinutes(p.From) <= now;
            var length = TimeSpan.FromSeconds(p.Entries.Sum(x => x.DurationSeconds));
            string note = current ? (_auto.Enabled ? "on air now" : "now") : $"{p.Entries.Count} items · {FormatTime(length)}";
            return new AutoHourRow(DayTime.Text(p.From), p.Clock.Length > 0 ? p.Clock : "(no clock)", note, current ? accent2 : past ? muted : accent, current ? panel2 : none,
                past ? 0.5 : 1, current ? FontWeight.SemiBold : FontWeight.Normal);
        }).ToList();
        AutoTodayList.ItemsSource = rows;
        AutoTodayNote.Text = $"{rows.Count} {(log.Entries.All(x => x.Minute == 0) ? "hours" : "parts")} · AUTO {(_auto.Enabled ? "ON" : "off")}";
    }

    /// <summary>Today's hours take part of the Scheduler tab only when there are any: without a day log the schedules have all of it.</summary>
    private void ShowAutoToday(bool any)
    {
        var row = SchedulerPanel.RowDefinitions[4];
        row.MinHeight = any ? 80 : 0;
        row.Height = any ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
    }

    // =================================================================== remote button

    private void UpdateRemoteButton()
    {
        bool on = _remote is { IsRunning: true };
        if (on) RemoteButton.SetResourceReference(ForegroundProperty, "AccentBrush");
        else RemoteButton.ClearValue(ForegroundProperty);
        ToolTip.SetTip(RemoteButton, on ? "Phone remote control is on. Click for the link and the QR code." : "Phone remote control is off. Click to set it up.");
    }
}
