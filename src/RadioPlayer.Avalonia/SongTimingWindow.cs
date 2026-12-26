using RadioPlayer.Controls;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// The playlist's right-click dialogs, as in BK Audio Player: "Play at a specific time", "Play only part of it"
/// (and what happens after it) and "Wait after this song". The settings belong to these songs in the playlist only.
/// </summary>
public sealed class SongTimingWindow : Window
{
    public enum Mode { At, Part, Wait }

    private readonly Window _owner;
    private readonly Mode _mode;
    private readonly List<PlaylistItem> _items;
    private readonly PlaylistController _playlist;
    private readonly int _fadeLen;
    private readonly Action<string> _status;

    // play at a time
    private readonly TextBox _at = TimeBox();
    // part
    private readonly TextBox _cutM = NumBox(), _cutS = NumBox();
    private readonly TextBox _fromM = NumBox(), _fromS = NumBox(), _toM = NumBox(), _toS = NumBox();
    private readonly RadioButton _partFirst = Choice("The first", "part"), _partRange = Choice("From", "part");
    private readonly double _songLen;          // (one song: its length, for the checks; 0: unknown, or several songs)
    private readonly RadioButton _afterNext = Choice("The next song", "after"), _afterStop = Choice("Stop", "after"), _afterWait = Choice("Wait", "after");
    // wait
    private readonly RadioButton _wtFor = Choice("For a time", "wt"), _wtUntil = Choice("Until a time of day", "wt"), _wtNext = Choice("Until the next set time", "wt");
    private readonly TextBox _waitM = NumBox(), _waitS = NumBox();
    private readonly TextBox _waitUntil = TimeBox();
    private readonly StackPanel _waitBox = new(), _waitForLine = Line(), _waitUntilLine = Line();
    private readonly TextBlock _note = Ui.Text("", muted: true, size: 12), _waitNote = Ui.Text("", muted: true, size: 12);
    private readonly TextBlock _atIn = Ui.Text("", muted: true, size: 12), _untilIn = Ui.Text("", muted: true, size: 12);
    private bool _filling;

    public SongTimingWindow(Window owner, Mode mode, List<PlaylistItem> items, PlaylistController playlist, int fadeLen, Action<string> status)
    {
        _owner = owner;
        _mode = mode;
        _items = items;
        _playlist = playlist;
        _fadeLen = Math.Max(1, fadeLen);
        _status = status;
        var t = items[0];
        _songLen = items.Count == 1 && t.Duration > TimeSpan.Zero ? t.Duration.TotalSeconds : 0;
        string who = items.Count == 1 ? $"“{(t.Title.Length > 0 ? t.Title : "song")}”" : $"{items.Count} songs";

        var root = new StackPanel { Margin = new Thickness(18) };
        var save = Ui.Button(mode == Mode.At ? "Set the time" : "Save", (_, _) => Save(), primary: true, minWidth: 90);
        save.IsDefault = true;
        var cancel = Ui.Button("Cancel", (_, _) => Close(false));
        cancel.IsCancel = true;
        var bar = new DockPanel { Margin = new Thickness(0, 18, 0, 0), LastChildFill = false };

        _filling = true;
        if (mode == Mode.At)
        {
            Title = $"Play at a specific time — {who}";
            var at = t.PlayAt ?? DateTime.Now.AddMinutes(10);
            _at.Text = $"{at:HH:mm}";
            var row = Line();
            row.Children.Add(Label("Play at"));
            row.Children.Add(_at);
            _atIn.Margin = new Thickness(10, 0, 0, 0);
            row.Children.Add(_atIn);
            root.Children.Add(row);
            var quick = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            foreach (var m in new[] { 5, 10, 15, 30, 60 })
            {
                int min = m;
                var b = Ui.Button(m < 60 ? $"In {m} min" : "In 1 hour", (_, _) => { _at.Text = $"{DateTime.Now.AddMinutes(min):HH:mm}"; Refresh(); });
                b.Padding = new Thickness(10, 3, 10, 3);
                quick.Children.Add(b);
            }
            root.Children.Add(quick);
            _note.Margin = new Thickness(0, 14, 0, 0);
            root.Children.Add(_note);
            if (items.Any(x => x.PlayAt != null))
            {
                var remove = Ui.Button("Cancel the set time", (_, _) => RemoveTime());
                DockPanel.SetDock(remove, Dock.Left);
                bar.Children.Add(remove);
            }
            _at.TextChanged += (_, _) => Refresh();
        }
        else
        {
            bool part = mode == Mode.Part;
            Title = $"{(part ? "Play only part" : "Wait after the song")} — {who}";
            string what = items.Count > 1 ? $"The {items.Count} selected" : t.Duration > TimeSpan.Zero ? $"Length {Clock(t.Duration.TotalSeconds)}" : "";
            if (what.Length > 0) root.Children.Add(Ui.Text(what, muted: true, size: 12));

            if (part)
            {
                root.Children.Add(Ui.Caption("How much of it plays"));
                // its first so many minutes (as BK), or from one point of it to another
                var cutRow = Line();
                _partFirst.Width = 80;
                ToolTip.SetTip(_partFirst, "It plays from its start, for this long");
                cutRow.Children.Add(_partFirst);
                AddMinSec(cutRow, _cutM, _cutS);
                root.Children.Add(cutRow);
                var rangeRow = Line();
                rangeRow.Margin = new Thickness(0, 8, 0, 0);
                _partRange.Width = 80;
                ToolTip.SetTip(_partRange, "It starts part-way into the song (fading in) and stops at the second time (fading out)");
                rangeRow.Children.Add(_partRange);
                AddMinSec(rangeRow, _fromM, _fromS);
                rangeRow.Children.Add(Small("to", 14, 10));
                AddMinSec(rangeRow, _toM, _toS);
                root.Children.Add(rangeRow);

                bool range = t.StartSeconds > 0;
                SetMinSec(_cutM, _cutS, !range && t.CutSeconds > 0 ? t.CutSeconds : 180);
                double from = range ? t.StartSeconds : 60;
                double to = range ? (t.CutSeconds > t.StartSeconds ? t.CutSeconds : _songLen > 0 ? _songLen : t.StartSeconds + 120) : 180;
                if (_songLen > 0 && to > _songLen) to = Math.Floor(_songLen);
                if (to - from < 5) from = 0;
                SetMinSec(_fromM, _fromS, from);
                SetMinSec(_toM, _toS, to);
                (range ? _partRange : _partFirst).IsChecked = true;
                foreach (var b in new[] { _cutM, _cutS }) b.GotFocus += (_, _) => _partFirst.IsChecked = true;
                foreach (var b in new[] { _fromM, _fromS, _toM, _toS }) b.GotFocus += (_, _) => _partRange.IsChecked = true;
                _note.Margin = new Thickness(0, 8, 0, 0);
                root.Children.Add(_note);

                root.Children.Add(Ui.Caption("After it", topMargin: 16));
                var after = Line();
                after.Children.Add(_afterNext);
                after.Children.Add(_afterStop);
                after.Children.Add(_afterWait);
                root.Children.Add(after);
                if (t.StopAfter) _afterStop.IsChecked = true;
                else if (t.HasWait) _afterWait.IsChecked = true;
                else _afterNext.IsChecked = true;
            }
            else root.Children.Add(Ui.Caption("Wait"));

            var kinds = Line();
            kinds.Children.Add(_wtFor);
            kinds.Children.Add(_wtUntil);
            kinds.Children.Add(_wtNext);
            _waitBox.Children.Add(kinds);
            _waitForLine.Margin = new Thickness(0, 10, 0, 0);
            _waitForLine.Children.Add(Label("Wait"));
            AddMinSec(_waitForLine, _waitM, _waitS);
            _waitBox.Children.Add(_waitForLine);
            _waitUntilLine.Margin = new Thickness(0, 10, 0, 0);
            _waitUntilLine.Children.Add(Label("Until"));
            _waitUntilLine.Children.Add(_waitUntil);
            _untilIn.Margin = new Thickness(10, 0, 0, 0);
            _waitUntilLine.Children.Add(_untilIn);
            _waitBox.Children.Add(_waitUntilLine);
            _waitNote.Margin = new Thickness(0, 8, 0, 0);
            _waitBox.Children.Add(_waitNote);
            _waitBox.Margin = new Thickness(0, part ? 10 : 0, 0, 0);
            root.Children.Add(_waitBox);

            SetMinSec(_waitM, _waitS, t.WaitSeconds > 0 ? t.WaitSeconds : 240);
            _waitUntil.Text = t.WaitUntil ?? $"{DateTime.Now.AddHours(1):HH}:00";
            if (t.WaitNext) _wtNext.IsChecked = true;
            else if (t.WaitUntil != null) _wtUntil.IsChecked = true;
            else _wtFor.IsChecked = true;

            foreach (var box in new[] { _cutM, _cutS, _fromM, _fromS, _toM, _toS, _waitM, _waitS, _waitUntil }) box.TextChanged += (_, _) => Refresh();
            foreach (var r in new[] { _partFirst, _partRange, _afterNext, _afterStop, _afterWait, _wtFor, _wtUntil, _wtNext })
                r.IsCheckedChanged += (_, _) => { if (r.IsChecked == true) Refresh(); };      // (WPF's Checked: only when it turns on)
            // seconds over 59 carry into the minutes
            foreach (var (m, s) in new[] { (_cutM, _cutS), (_fromM, _fromS), (_toM, _toS), (_waitM, _waitS) })
                s.LostFocus += (_, _) => SetMinSec(m, s, ReadMinSec(m, s));

            var only = Ui.Text("Only for this song in the playlist.", muted: true, size: 11);
            only.Margin = new Thickness(0, 14, 0, 0);
            root.Children.Add(only);
        }
        _filling = false;

        DockPanel.SetDock(save, Dock.Right);
        DockPanel.SetDock(cancel, Dock.Right);
        save.Margin = new Thickness(0);
        bar.Children.Add(save);
        bar.Children.Add(cancel);
        root.Children.Add(bar);

        Content = root;
        CornerHelp.Attach(this, WindowHelp.SongTiming);
        Width = 560;                // (WPF: 520 — the number boxes are wider here)
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        CanResize = false;
        Ui.WindowLook(this);
        DarkTitleBar.Apply(this);
        Refresh();
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            var first = mode == Mode.At ? _at : mode == Mode.Part ? (_partRange.IsChecked == true ? _fromM : _cutM) : _wtUntil.IsChecked == true ? _waitUntil : _waitM;
            first.Focus();
            first.SelectAll();
        });
    }

    /// <summary>
    /// WPF's ShowDialog: shows the window as a dialog of the window that made it and waits until it closes (Avalonia gives a
    /// window its owner when it is shown, see <see cref="Ui.ShowDialog"/>). The window changes the songs itself; as in WPF the
    /// result is never true.
    /// </summary>
    public bool? ShowDialog() => Ui.ShowDialog(this, _owner);

    // ------------------------------------------------------------------ small parts

    private static TextBox TimeBox()
    {
        var b = new TextBox { Width = 64, MaxLength = 5, TextAlignment = TextAlignment.Center };
        ToolTip.SetTip(b, "24-hour clock, for example 14:30");
        return b;
    }

    private static TextBox NumBox()
    {
        var b = new TextBox { Width = 44, MaxLength = 4, TextAlignment = TextAlignment.Center };
        b.GotFocus += (_, _) => b.SelectAll();
        return b;
    }

    private static RadioButton Choice(string text, string group) => new() { Content = text, GroupName = group, Margin = new Thickness(0, 0, 16, 0) };
    private static StackPanel Line() => new() { Orientation = Orientation.Horizontal };
    private static TextBlock Label(string text)
    {
        var t = Ui.Text(text, muted: true);
        t.Width = 70;
        return t;
    }

    private static void AddMinSec(StackPanel row, TextBox m, TextBox s)
    {
        row.Children.Add(m);
        row.Children.Add(Small("min", 6, 10));
        row.Children.Add(s);
        row.Children.Add(Small("sec", 6, 0));
    }

    private static TextBlock Small(string text, double left, double right)
    {
        var t = Ui.Text(text, muted: true, size: 12);
        t.Margin = new Thickness(left, 0, right, 0);
        return t;
    }

    private static void SetMinSec(TextBox m, TextBox s, double seconds)
    {
        int total = Math.Max(0, (int)Math.Round(seconds));
        m.Text = (total / 60).ToString(CultureInfo.InvariantCulture);
        s.Text = (total % 60).ToString("00", CultureInfo.InvariantCulture);
    }

    private static int ReadMinSec(TextBox m, TextBox s)
    {
        int.TryParse((m.Text ?? "").Trim(), out int mm);
        int.TryParse((s.Text ?? "").Trim(), out int ss);
        return Math.Max(0, mm * 60 + ss);
    }

    /// <summary>"22:30", "7:5", "0730", "22.30" → "22:30", "07:05"… (null: not a time).</summary>
    private static string? NormTime(string? text)
    {
        var t = (text ?? "").Trim().Replace('.', ':');
        if (t.Length == 4 && !t.Contains(':') && t.All(char.IsDigit)) t = t[..2] + ":" + t[2..];
        var p = t.Split(':');
        if (p.Length != 2 || !int.TryParse(p[0], out int h) || !int.TryParse(p[1], out int m) || h is < 0 or > 23 || m is < 0 or > 59) return null;
        return $"{h:00}:{m:00}";
    }

    private static string Clock(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Round(seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    private static string In(TimeSpan left)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, Math.Round(left.TotalSeconds)));
        return t.TotalMinutes < 1.5 ? $"{t.TotalSeconds:0} s" : t.TotalHours < 1 ? $"{(int)Math.Round(t.TotalMinutes)} min" : $"{(int)t.TotalHours} h {t.Minutes:00} min";
    }

    /// <summary>Play at a time: today, or tomorrow when that time has passed today.</summary>
    private static DateTime? AtWhen(string? text)
    {
        if (NormTime(text) is not { } hm) return null;
        var now = DateTime.Now;
        var at = now.Date + TimeSpan.Parse(hm, CultureInfo.InvariantCulture);
        return at <= now ? at.AddDays(1) : at;
    }

    /// <summary>A wait until a time of day: the nearest such time within 12 hours (null: more than 12 hours away or passed).</summary>
    private static DateTime? UntilWhen(string hm)
    {
        var now = DateTime.Now;
        var at = now.Date + TimeSpan.Parse(hm, CultureInfo.InvariantCulture);
        var d = at - now;
        if (d < TimeSpan.FromHours(-12)) at = at.AddDays(1);
        else if (d > TimeSpan.FromHours(12)) at = at.AddDays(-1);
        return at > now ? at : null;
    }

    /// <summary>The song with a set time that comes next ("until the next set time").</summary>
    private PlaylistItem? NextTimed()
        => _playlist.Items.Where(i => i.PlayAt is { } at && at > DateTime.Now && !_items.Contains(i)).OrderBy(i => i.PlayAt).FirstOrDefault();

    /// <summary>"4:00", "until 15:00", "until the next set time" (the right-click menu).</summary>
    public static string WaitWords(PlaylistItem t)
        => t.WaitSeconds > 0 ? Clock(t.WaitSeconds) : t.WaitUntil != null ? $"until {t.WaitUntil}" : "until the next set time";

    // ------------------------------------------------------------------ the notes

    private void Refresh()
    {
        if (_filling) return;
        if (_mode == Mode.At)
        {
            var at = AtWhen(_at.Text);
            _atIn.Text = at is { } a ? $"{(a.Date == DateTime.Today ? "today" : "tomorrow")}, in {In(a - DateTime.Now)}" : "";
            _note.Text = at is { } x
                ? $"Until then the playlist passes it over. At {x:HH:mm} the playing song fades out and it plays — also if nothing is playing then — and the playlist goes on after it."
                : "Type the time, as 14:30 (24-hour clock).";
            return;
        }

        bool part = _mode == Mode.Part;
        bool wait = !part || _afterWait.IsChecked == true;
        _waitBox.IsVisible = wait;
        if (part)
        {
            string then = _afterStop.IsChecked == true ? " Then the music stops — the next song is ready: press Play for it."
                        : _afterNext.IsChecked == true ? " Then the next song in the playlist plays." : "";
            if (_partRange.IsChecked == true)
            {
                int a = ReadMinSec(_fromM, _fromS), b = ReadMinSec(_toM, _toS);
                if (RangeProblem(a, b) is { } problem) _note.Text = problem;
                else
                {
                    bool toEnd = _songLen > 0 && b >= _songLen;
                    double len = (toEnd ? _songLen : b) - a;
                    double f = Math.Max(0.5, Math.Min(_fadeLen, len / 4.0));
                    _note.Text = $"It starts at {Clock(a)}, fading in ({PlaylistController.PartFadeIn:0.#} s), and plays {Clock(len)}: "
                                 + (toEnd ? "to the song’s end." : $"up to {Clock(b)}, then fades out ({f:0.#} s).")
                                 + (_songLen > 0 ? "" : $" A song that ends before {Clock(b)} plays to its end.")
                                 + then
                                 + (_items.Any(i => i == _playlist.CurrentItem && i.IsCurrent) ? " (The song on air now is not moved back: it stops at the end time.)" : "");
                }
            }
            else
            {
                int cs = ReadMinSec(_cutM, _cutS);
                double f = Math.Max(0.5, Math.Min(_fadeLen, (cs > 0 ? cs : 180) / 4.0));
                _note.Text = cs < 5 ? "Type the time — at least 5 seconds."
                    : $"It plays the first {Clock(cs)}, then fades out ({f:0.#} s). A song shorter than that plays to its end." + then;
            }
        }

        var nx = NextTimed();
        _wtNext.IsEnabled = nx != null || _wtNext.IsChecked == true;
        ToolTip.SetTip(_wtNext, nx != null ? $"Until {nx.PlayAt:HH:mm} — the time “{nx.Title}” is set to play at"
                                           : "No song in the playlist has a set time yet. Give the next song one first: right-click it › Play at a specific time…");
        _waitForLine.IsVisible = _wtFor.IsChecked == true;
        _waitUntilLine.IsVisible = _wtUntil.IsChecked == true;
        string w = part ? "it" : "the song";
        if (_wtNext.IsChecked == true)
            _waitNote.Text = nx != null
                ? $"The next set time in the playlist: {nx.PlayAt:HH:mm} — “{nx.Title}”. After {w} there is silence until then, and it plays at its time; the playlist goes on after it."
                : "No song in the playlist has a set time yet: give the next song one (right-click it › Play at a specific time…). Without one, the next song plays at once.";
        else if (_wtUntil.IsChecked == true)
        {
            var hm = NormTime(_waitUntil.Text);
            var until = hm != null ? UntilWhen(hm) : null;
            _untilIn.Text = until is { } u ? $"in {In(u - DateTime.Now)}" : hm != null ? "has passed (or is more than 12 hours away)" : "";
            _waitNote.Text = hm == null ? "Type the time of day the next song plays at."
                : $"When {w} has finished: silence until {hm} — the player counts it down (Play ends the wait) — then the next song plays. If {w} ends after {hm}, the next song plays at once.";
        }
        else
        {
            int ws = ReadMinSec(_waitM, _waitS);
            _waitNote.Text = ws < 1 ? "Type how long to wait."
                : $"When {w} has finished: {Clock(ws)} of silence — the player counts it down (Play ends the wait) — then the next song plays.";
        }
    }

    /// <summary>What is wrong with "From a to b" (null: nothing).</summary>
    private string? RangeProblem(int a, int b)
    {
        if (_songLen > 0 && a >= _songLen - 5) return $"The song is {Clock(_songLen)} long — type a start before that.";
        if (b - a < 5) return "The end must be at least 5 seconds after the start.";
        return null;
    }

    // ------------------------------------------------------------------ saving

    private void RemoveTime()
    {
        foreach (var t in _items) t.PlayAt = null;
        _playlist.TimingChanged();
        _status("The set time is cancelled — it plays in its turn.");
        Close();
    }

    private void Save()
    {
        string who = _items.Count == 1 ? $"“{_items[0].Title}”" : $"{_items.Count} songs";
        if (_mode == Mode.At)
        {
            if (AtWhen(_at.Text) is not { } at) { _at.Focus(); return; }
            foreach (var t in _items)
            {
                if (t == _playlist.CurrentItem && t.IsCurrent) continue;     // (not the song on air)
                t.PlayAt = at;
            }
            _playlist.TimingChanged();
            _status($"{who} play{(_items.Count == 1 ? "s" : "")} at {at:HH:mm}{(at.Date == DateTime.Today ? "" : " tomorrow")}.");
            Close();
            return;
        }

        bool cut = _mode == Mode.Part;
        bool range = cut && _partRange.IsChecked == true;
        int cs = ReadMinSec(_cutM, _cutS), ws = ReadMinSec(_waitM, _waitS);
        int ra = ReadMinSec(_fromM, _fromS), rb = ReadMinSec(_toM, _toS);
        bool wait = !cut || _afterWait.IsChecked == true;
        if (cut && !range && cs < 5) { _cutM.Focus(); return; }
        if (range && RangeProblem(ra, rb) != null) { (_songLen > 0 && ra >= _songLen - 5 ? _fromM : _toM).Focus(); return; }
        bool wUntil = wait && _wtUntil.IsChecked == true, wNext = wait && _wtNext.IsChecked == true;
        var hm = NormTime(_waitUntil.Text);
        if (wUntil && hm == null) { _waitUntil.Focus(); return; }
        if (wait && !wUntil && !wNext && ws < 1) { _waitM.Focus(); return; }

        foreach (var t in _items)
        {
            if (cut)
            {
                t.StartSeconds = range ? ra : 0;
                t.CutSeconds = range ? rb : cs;
            }
            t.WaitSeconds = 0;
            t.WaitUntil = null;
            t.WaitNext = false;
            if (wait)
            {
                if (wNext) t.WaitNext = true;
                else if (wUntil) t.WaitUntil = hm;
                else t.WaitSeconds = ws;
                t.StopAfter = false;
            }
            else t.StopAfter = _afterStop.IsChecked == true;
        }
        _playlist.TimingChanged();
        string afterWords = wait
            ? (wNext ? "silence until the next song’s set time" : wUntil ? $"silence until {hm}" : $"{Clock(ws)} of silence") + ", then the next song"
            : _afterStop.IsChecked == true ? "the music stops" : "the next song";
        _status($"{who}: {(cut ? $"plays {(range ? $"{Clock(ra)} – {Clock(rb)}" : Clock(cs))}, then " : "after it, ")}{afterWords}.");
        Close();
    }
}
