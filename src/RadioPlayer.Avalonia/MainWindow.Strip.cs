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

    private sealed record TimelineRow(DateTime At, string Time, IBrush Dot, CornerRadius DotRadius, string Title, string Sub, IBrush Back);
    private sealed record AutoHourRow(string Hour, string Clock, string Note, IBrush Dot, IBrush Back, double Fade, FontWeight Weight);

    private void InitStrip()
    {
        _plannedDebounce.Tick += (_, _) => { _plannedDebounce.Stop(); RefreshPlanned(); };
        _playlist.Items.CollectionChanged += (_, _) => { _plannedDebounce.Stop(); _plannedDebounce.Start(); };
        _auto.LogChanged += () => Dispatcher.UIThread.Post(RefreshAutoToday);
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
        LastLengthText.Text = FormatTime(_lastItem.Duration);
        LastLengthChip.IsVisible = true;
    }

    /// <summary>Coming up next card, and the "ends at" time on the On air card.</summary>
    private void UpdateComingUp(DateTime now)
    {
        var cur = _engine.Current;
        TimeSpan? left = cur != null && cur.Length > TimeSpan.Zero ? cur.Length - cur.Position : null;
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        string ends = left is { } l0 && _engine.HasTrack ? "ends " + now.Add(l0).ToString("HH:mm:ss") : "";
        OnAirInfo.Text = ends.Length > 0 && _onAirFormat.Length > 0 ? ends + "  ·  " + _onAirFormat : ends;

        var next = _playlist.PeekNext();
        if (next == null)
        {
            NextText.Text = "—";
            NextArtistText.Text = _playlist.Items.Count == 0 ? "The playlist is empty" : "Nothing after this track";
            NextInText.Text = "";
            NextChips.IsVisible = false;
            return;
        }
        NextText.Text = next.Title;
        NextArtistText.Text = next.Artist;
        NextLengthText.Text = FormatTime(next.Duration);
        NextChips.IsVisible = true;
        if (left is { } l && _engine.HasTrack)
        {
            var until = l - TimeSpan.FromSeconds(_engine.CrossfadeSeconds);    // the next track starts while this one fades
            if (until < TimeSpan.Zero) until = TimeSpan.Zero;
            NextInText.Text = _engine.IsPaused ? "paused" : "in " + FormatTime(until);
            NextStartText.Text = "starts " + now.Add(until).ToString("HH:mm:ss");
        }
        else
        {
            NextInText.Text = "";
            NextStartText.Text = "press play";
        }
    }

    private void UpdateNextEvent(DateTime now)
    {
        var next = SchedulesAhead(now, now.AddDays(8)).FirstOrDefault();
        if (next == null)
        {
            NextEventText.Text = _scheduler.On ? "No schedules ahead" : "Scheduler off";
            ToolTip.SetTip(NextEventText, _scheduler.On ? "Add schedules (news, jingles, songs from a folder in turn, stop…) in the Scheduler tab"
                                                        : "The Scheduler is off (Scheduler tab): no schedule plays until it is on again");
            return;
        }
        var at = next.At;
        var wait = at - now;
        string when = wait.TotalHours >= 24 ? at.ToString("ddd HH:mm")
                    : wait.TotalHours >= 1 ? $"{at:HH:mm} · in {(int)wait.TotalHours} h {wait.Minutes:00} min"
                    : $"{at:HH:mm} · in {wait:mm\\:ss}";
        NextEventText.Text = "Next schedule " + when;
        ToolTip.SetTip(NextEventText, $"{NameOf(next.Event)}: {_scheduler.SongsWords(next.Event)} · {SchedulerService.HowWords(next.Event)} — {at:dddd HH:mm:ss}");
    }

    // =================================================================== schedules ahead

    /// <summary>The times schedules play between two moments (not the skipped ones), in order.</summary>
    private IEnumerable<ScheduleOccurrence> SchedulesAhead(DateTime from, DateTime until)
        => _scheduler.Upcoming(from, until).Where(o => !o.Skipped && o.At > from);

    /// <summary>
    /// When each coming playlist track plays: the one on air first, then the tracks after it, each starting while the
    /// one before fades. Nothing when the player is stopped.
    /// </summary>
    private IEnumerable<(DateTime Start, DateTime End, PlaylistItem Item)> PlannedPlaylist(DateTime now, DateTime until)
    {
        var cur = _playlist.CurrentItem;
        if (cur == null || _engine.Current is not { } voice || voice.Length <= TimeSpan.Zero) yield break;
        var left = voice.Length - voice.Position;
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        yield return (now - voice.Position, now + left, cur);

        var fade = TimeSpan.FromSeconds(_engine.CrossfadeSeconds);
        var t = now + left - fade;
        var items = _playlist.Items;
        for (int i = items.IndexOf(cur) + 1; i < items.Count && t < until; i++)
        {
            var item = items[i];
            if (item.IsPlayed || item.IsMissing || item.Duration <= TimeSpan.Zero) continue;
            yield return (t, t + item.Duration, item);
            var step = item.Duration - fade;
            t += step > TimeSpan.FromSeconds(1) ? step : TimeSpan.FromSeconds(1);
        }
    }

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
        foreach (var (start, stop, item) in PlannedPlaylist(now, end))
        {
            double x = X(start);
            var block = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(x, 0, 0, 0),
                Width = Math.Max(1, X(stop) - x - 1),
                CornerRadius = new CornerRadius(2),
                Opacity = n++ % 2 == 0 ? 0.85 : 0.5,
            };
            ToolTip.SetTip(block, $"{start:HH:mm:ss}  {item.Info.DisplayName}");
            block.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            NextHourBar.Children.Add(block);
        }

        string label = "";
        var ahead = SchedulesAhead(now, end).ToList();
        foreach (var o in ahead)
        {
            var mark = new Border { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(Math.Max(0, X(o.At) - 1), 0, 0, 0), Width = 3 };
            ToolTip.SetTip(mark, $"{o.Label}  {NameOf(o.Event)}");
            mark.SetResourceReference(Border.BackgroundProperty, "WarnBrush");
            NextHourBar.Children.Add(mark);
        }
        if (ahead.FirstOrDefault() is { } first) label = $"{NameOf(first.Event)} {first.Label}";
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
        IBrush accent = Res("AccentBrush"), warn = Res("WarnBrush"), accent2 = Res("Accent2Brush"), panel2 = Res("Panel2Brush"), none = Brushes.Transparent;

        var rows = new List<TimelineRow>();
        foreach (var (start, _, item) in PlannedPlaylist(now, until))
        {
            bool onAir = ReferenceEquals(item, _playlist.CurrentItem);
            rows.Add(new TimelineRow(start, start.ToString("HH:mm:ss"), accent, new CornerRadius(5), item.Title,
                $"{(string.IsNullOrWhiteSpace(item.Artist) ? "" : item.Artist + " · ")}{FormatTime(item.Duration)}{(onAir ? " · on air now" : "")}", onAir ? panel2 : none));
        }
        if (_playlist.CurrentItem == null)
        {
            // stopped: list what is waiting, without times
            foreach (var item in _playlist.Items.Where(i => !i.IsPlayed && !i.IsMissing).Take(40))
                rows.Add(new TimelineRow(now, "waiting", accent, new CornerRadius(5), item.Title,
                    $"{(string.IsNullOrWhiteSpace(item.Artist) ? "" : item.Artist + " · ")}{FormatTime(item.Duration)}", none));
        }
        foreach (var o in _scheduler.Upcoming(now, until).Where(o => o.At > now))      // the schedules (in amber, as their songs in the playlist)
        {
            var ev = o.Event;
            rows.Add(new TimelineRow(o.At, o.At.ToString("HH:mm:ss"), warn, new CornerRadius(2), NameOf(ev) + (o.Skipped ? " — skipped" : ""),
                o.Skipped ? "Skipped (Coming up › Skip): nothing plays" : $"{_scheduler.SongsWords(ev)} · {SchedulerService.HowWords(ev)}{(o.End is { } e ? $" · until {e:HH:mm}" : "")}", none));
        }
        if (_auto.Enabled && _auto.Log is { } log)
        {
            foreach (var hour in log.Entries.Where(x => x.PlannedStart > now && x.PlannedStart <= until).GroupBy(x => x.Hour))
            {
                var first = hour.OrderBy(x => x.PlannedStart).First();
                rows.Add(new TimelineRow(first.PlannedStart, first.PlannedStart.ToString("HH:mm:ss"), accent2, new CornerRadius(2),
                    "AUTO: " + (string.IsNullOrWhiteSpace(first.ClockName) ? "next hour" : first.ClockName), $"{hour.Count()} items from the day log", none));
            }
        }
        TimelineList.ItemsSource = rows.OrderBy(r => r.At).Take(300).ToList();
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
            AutoTodayEmpty.IsVisible = true;
            AutoTodayNote.Text = _auto.Enabled ? "AUTO ON" : "AUTO off";
            return;
        }

        AutoTodayEmpty.IsVisible = false;
        int hourNow = DateTime.Now.Hour;
        IBrush accent = Res("AccentBrush"), accent2 = Res("Accent2Brush"), muted = Res("MutedBrush"), panel2 = Res("Panel2Brush"), none = Brushes.Transparent;
        var rows = log.Entries.GroupBy(x => x.Hour).OrderBy(g => g.Key).Select(g =>
        {
            bool current = g.Key == hourNow, past = g.Key < hourNow;
            var length = TimeSpan.FromSeconds(g.Sum(x => x.DurationSeconds));
            var clock = g.Select(x => x.ClockName).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c)) ?? "(no clock)";
            string note = current ? (_auto.Enabled ? "on air now" : "this hour") : $"{g.Count()} items · {FormatTime(length)}";
            return new AutoHourRow($"{g.Key:00}:00", clock, note, current ? accent2 : past ? muted : accent, current ? panel2 : none,
                past ? 0.5 : 1, current ? FontWeight.SemiBold : FontWeight.Normal);
        }).ToList();
        AutoTodayList.ItemsSource = rows;
        AutoTodayNote.Text = $"{rows.Count} hours · AUTO {(_auto.Enabled ? "ON" : "off")}";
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
