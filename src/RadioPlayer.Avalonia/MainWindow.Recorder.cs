using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Recording;

namespace RadioPlayer;

/// <summary>
/// The Recorder (BK Audio Player's, with all its options): the red bar at the top right above AUTO — "● Record", and while it records
/// the red time, Pause / Resume, Marker and Stop and save — the Recorder window (MainWindow.RecorderWindow.cs), the recording
/// schedules, and Settings › Recording. The engine is Core's <see cref="Recorder"/>; this file decides when it starts and stops.
/// </summary>
public partial class MainWindow
{
    /// <summary>A recording a schedule started: its time ends it (unless "Stop at…" took its place).</summary>
    private sealed class RecSchedNow
    {
        public required string Id, Name, Key;
        public DateTime? EndAt;
    }

    private static readonly TimeSpan RecStopSoon = TimeSpan.FromMinutes(30);
    /// <summary>The recording's time in figures of one width, so it does not jitter as it counts.</summary>
    private static readonly FontFamily RecClockFont = new("Menlo, Consolas, monospace");

    private Recorder _rec = null!;
    private readonly DispatcherTimer _recTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    private int _recTicks;
    private DateTime? _recStopAt;                 // "Stop at…" (by hand)
    private RecSchedNow? _recSched;
    private RecordingResult? _recLastSaved;
    private string _recProblem = "";
    /// <summary>The format chosen before can't be written on this computer: said once in the Recorder's status line.</summary>
    private string _recFormatNote = "";
    private bool _recBusy, _recStopping, _recSilentSaid, _recAwake, _recFillingSettings;
    private DateTime _recSplitAt = DateTime.MaxValue, _recDiskAt;

    private RecordingOptions RecOpt => _settings.Recording;

    private void InitRecorder()
    {
        RecOpt.Clean();
        RecCheckFormat();
        InitRack();
        _rec = new Recorder(() => _engine);
        _rec.Gain = RecOpt.Gain / 100f;
        _rec.Changed += () => Dispatcher.UIThread.Post(RecUi);
        _rec.Saved += r => Dispatcher.UIThread.Post(() => RecSaved(r));
        _rec.EndedByItself += (r, why) => Dispatcher.UIThread.Post(() => RecEndedByItself(r, why));
        _recTimer.Tick += RecTimer_Tick;
        _recTimer.Start();
        _vis.Visibility.Changed += RecUi;
        RecSetFill();
        RecUi();
        // (macOS asks again after each new version of the app: now, while someone is here, not when a planned recording starts)
        if (RecordingOptions.IsOutput(RecOpt.Source) || _rack.Units.Any(u => RecordingOptions.IsOutput(u.Settings.Options.Source))) RecordingBackend.Current.AskForOutput();
    }

    /// <summary>
    /// A format this computer can't write becomes MP3, and the Recorder says so once; otherwise the recording would not start.
    /// (WAV and MP3 are written by the player itself, so this is only for a Mac without a FLAC encoder.)
    /// </summary>
    private void RecCheckFormat()
    {
        var backend = RecordingBackend.Current;
        if (backend.CanEncode(RecOpt.Format)) return;
        string was = RecOpt.Format.ToUpperInvariant();
        RecOpt.Format = backend.CanEncode("mp3") ? "mp3" : "wav";
        try { _settings.Save(); } catch { /* the choice is used now; it is saved with the next change */ }
        _recFormatNote = $"{(Ui.IsMac ? "This Mac" : "This computer")} can’t write {was} files: recordings are saved as {RecOpt.Format.ToUpperInvariant()} (Settings › Recording)";
    }

    /// <summary>The name of a recording that starts now: what Settings › Recording says it starts with, then the date and time.</summary>
    private string RecFileName(DateTime? at = null) => RecordingNames.FileName(RecOpt.Prefix, at ?? DateTime.Now);

    // =================================================================== the bar at the top right

    /// <summary>
    /// The button above Auto only opens the Recorder (as BK Audio Player's red button in its top bar): its tab when a box has
    /// it, else its window. A recording starts with the Recorder's own Record button. While it records the button shows the
    /// red time, and the marker button beside it shows.
    /// </summary>
    private void RecMain_Click(object? sender, RoutedEventArgs e) => RecShow();

    private void RecMark_Click(object? sender, RoutedEventArgs e) => RecMark();
    private void RecWin_Click(object? sender, RoutedEventArgs e) => RecShow();

    /// <summary>Record: it starts at once (the input is opened first if it was not).</summary>
    private void RecGo(string? fileName = null)
    {
        if (_rec.IsRecording) return;
        _recProblem = "";
        RecCheckFormat();
        string? error = _rec.Start(fileName ?? RecFileName(), RecOpt);
        if (error != null)
        {
            _recProblem = error;
            SetStatus("Recorder: " + error, true);
        }
        else
        {
            _recLastSaved = null;
            _recStopAt = null;
            _recSilentSaid = false;
            _recFormatNote = "";
            RecPlanSplit();
            SetStatus($"Recording… — {Path.GetFileName(_rec.File)}");
            _log.LogSystem($"Recording started: {_rec.File}");
        }
        RecUi();
    }

    private void RecMark(string? name = null)
    {
        if (!_rec.IsRecording) return;
        var r = _rec.Mark(name);
        if (!r.Ok) { SetStatus("Recorder: " + (r.Error ?? "the marker could not be placed"), true); return; }
        if (!r.Same && r.Marker != null) SetStatus($"{r.Marker.Name} — at {RecordingNames.Clock(r.Marker.Seconds)} of the recording");
        RecUi();
    }

    /// <summary>"Stop and save" asks first (Settings › Recording can turn the question off); it goes on recording until the answer.</summary>

    /// <summary>The file is finished and saved. <paramref name="why"/>: said instead of "Recording saved" (for example its set time came).</summary>
    private async Task RecFinish(string? why = null)
    {
        if (!_rec.IsRecording || _recStopping) return;
        _recStopping = true;
        try
        {
            _recStopAt = null;
            RecSchedOver();
            _recSplitAt = DateTime.MaxValue;
            var r = await _rec.StopAsync();
            if (r.Ok)
            {
                _recLastSaved = r;
                SetStatus($"{why ?? "Recording saved"}: {Path.GetFileName(r.File)} ({Ui2.Len(r.Seconds)}, {RecordingNames.Size(r.Size)}{(r.MarkerWords.Length > 0 ? ", " + r.MarkerWords : "")})");
            }
            else
            {
                _recProblem = r.Error ?? "The recording could not be saved";
                SetStatus("Recorder: " + _recProblem, true);
            }
            if (_recWin is not { IsVisible: true }) _rec.Close();
        }
        finally
        {
            _recStopping = false;
            RecUi();
        }
    }

    /// <summary>A file was finished (also each file of "a new file every …"): it goes to the recent list and the log.</summary>
    private void RecSaved(RecordingResult r)
    {
        if (!r.Ok || _shuttingDown) return;
        RecRemember(r);
        try { _settings.Save(); } catch { /* the recording is saved; the list is a help */ }
        _log.LogSystem($"Recording saved: {r.File} ({Ui2.Len(r.Seconds)}, {RecordingNames.Size(r.Size)}{(r.MarkerWords.Length > 0 ? ", " + r.MarkerWords : "")})");
        if (!r.Last) SetStatus($"New file — part {r.Part} saved: {Path.GetFileName(r.File)}. The recording goes on in part {r.Part + 1}.");
        RecWinRefresh();
    }

    private void RecRemember(RecordingResult r)
    {
        RecOpt.Recent.RemoveAll(f => string.Equals(f, r.File, StringComparison.OrdinalIgnoreCase));
        RecOpt.Recent.Insert(0, r.File);
        if (RecOpt.Recent.Count > 10) RecOpt.Recent.RemoveRange(10, RecOpt.Recent.Count - 10);
    }

    /// <summary>The recording stopped by itself (the file could not be written, or the input went away): say so; what was recorded is saved.</summary>
    private void RecEndedByItself(RecordingResult r, string why)
    {
        RecSchedOver();
        _recStopAt = null;
        _recSplitAt = DateTime.MaxValue;
        if (r.Ok) _recLastSaved = r;
        _recProblem = why;
        SetStatus(r.Ok ? $"{why} — the recording was saved ({Ui2.Len(r.Seconds)})" : $"{why} — the recording stopped", true);
        _log.LogSystem($"Recording stopped by itself: {why}");
        if (_recWin is not { IsVisible: true }) _rec.Close();
        RecUi();
    }

    /// <summary>When the recording stops by itself: "Stop at…", else the end of the schedule that started it.</summary>
    private DateTime? RecStopTime() => !_rec.IsRecording ? null : _recStopAt ?? _recSched?.EndAt;

    /// <summary>"Stop at…": a time, or null to go on recording. A scheduled recording's own end no longer counts.</summary>
    private void RecSetStopAt(DateTime? at)
    {
        if (!_rec.IsRecording) return;
        _recStopAt = at;
        if (_recSched != null) _recSched.EndAt = null;
        SetStatus(at is { } t
            ? $"The recording stops by itself at {t:HH:mm}{(t.Date != DateTime.Today ? " tomorrow" : "")} — in {RecLeft(t)}"
            : "The recording no longer stops by itself — end it with “Stop and save”");
        RecUi();
    }

    /// <summary>59:58 · 1:02:03 — the time left until <paramref name="at"/>.</summary>
    private static string RecLeft(DateTime at)
    {
        long s = Math.Max(0, (long)Math.Ceiling((at - DateTime.Now).TotalSeconds));
        return s >= 3600 ? $"{s / 3600}:{s % 3600 / 60:00}:{s % 60:00}" : $"{s / 60:00}:{s % 60:00}";
    }

    // =================================================================== every 60 ms: the meters; every quarter second the rest

    private void RecTimer_Tick(object? sender, EventArgs e)
    {
        bool listening = _rec.IsListening;
        if (listening)
        {
            var (l, r) = _rec.TakePeaks();
            RecBarMeter.Push(Math.Max(l, r));
            RecWinMeters(l, r);
        }
        RackTick(++_recTicks);
        if (_recTicks % 4 != 0) return;
        RecTabCheck();
        if (_rec.IsRecording || _recWin is { IsVisible: true }) RecUi();
        if (_recTicks % 16 == 0) _ = RecEverySecond();
    }

    private async Task RecEverySecond()
    {
        if (_recBusy) return;
        _recBusy = true;
        try
        {
            var now = DateTime.Now;
            KeepAwake(_rec.IsRecording && RecOpt.KeepAwake || _rack.AnyRecording);

            if (_rec.IsRecording && RecStopTime() is { } stopAt && now >= stopAt && !_recStopping)
            {
                string? name = _recSched?.EndAt != null && _recStopAt == null ? _recSched.Name : null;
                await RecFinish(name != null ? $"Scheduled recording “{name}” — stopped and saved" : "The recording stopped at its set time — saved");
                return;
            }
            if (_rec.IsRecording && now >= _recSplitAt) RecSplit(now);
            if (_rec.IsRecording) RecCheckSilence(now);
            if (_rec.IsRecording && now - _recDiskAt > TimeSpan.FromSeconds(10)) { _recDiskAt = now; await RecCheckDisk(); }
            RecSchedTick(now);
        }
        catch { /* the next second tries again */ }
        finally { _recBusy = false; }
    }

    // ---- "Start a new file every …" (on the clock: every hour on the hour, every 15 minutes at :00, :15, :30, :45)

    private void RecPlanSplit()
    {
        int m = RecOpt.SplitMinutes;
        if (m <= 0 || !_rec.IsRecording) { _recSplitAt = DateTime.MaxValue; return; }
        var now = DateTime.Now;
        double since = (now - now.Date).TotalMinutes;
        var next = now.Date.AddMinutes(Math.Ceiling((since + 0.001) / m) * m);
        if (next - now < TimeSpan.FromMinutes(1)) next = next.AddMinutes(m);       // (not a file of a few seconds)
        _recSplitAt = next;
    }

    private void RecSplit(DateTime now)
    {
        string name = _recSched != null && RecOpt.Schedules.FirstOrDefault(s => s.Id == _recSched.Id) is { } sched
            ? RecordingSchedules.FileBase(sched, RecOpt.Prefix, now)
            : RecFileName(now);
        if (_rec.NewFile(name, RecOpt) is { } error) SetStatus("Recorder: a new file could not be started (" + error + ") — it goes on in the same file", true);
        RecPlanSplit();
    }

    // ---- nothing comes in: the red bar flashes orange and says so

    private bool RecIsSilent()
        => _rec.IsRecording && !_rec.IsPaused && RecOpt.SilenceAlarmSeconds > 0
           && (DateTime.Now - _rec.LastSoundAt).TotalSeconds >= RecOpt.SilenceAlarmSeconds;

    private void RecCheckSilence(DateTime now)
    {
        if (!RecIsSilent()) { _recSilentSaid = false; return; }
        if (_recSilentSaid) return;
        _recSilentSaid = true;
        int s = RecOpt.SilenceAlarmSeconds;
        SetStatus($"Recorder: nothing has come in for {(s >= 60 ? $"{s / 60} min" : $"{s} s")} — is the microphone on, and the right input chosen (Settings › Recording)?", true);
        _log.LogSystem("Recorder: no sound coming in");
    }

    // ---- the disk is nearly full: saved before nothing more fits

    private async Task RecCheckDisk()
    {
        if (RecOpt.MinFreeMb <= 0 || _rec.File is not { } file) return;
        long? free = null;
        try { free = RecFreeBytes(file); }
        catch { /* a network folder: not checked */ }
        if (free is { } f && f < RecOpt.MinFreeMb * 1024L * 1024L)
            await RecFinish($"The disk is nearly full ({RecordingNames.Size(f)} free) — the recording was stopped and saved");
    }

    /// <summary>The free space of the disk the file is on (null: not known, e.g. a network folder on Windows).</summary>
    private static long? RecFreeBytes(string file)
    {
        string full = Path.GetFullPath(file);
        if (OperatingSystem.IsWindows())
        {
            string? root = Path.GetPathRoot(full);
            return !string.IsNullOrEmpty(root) && !root.StartsWith(@"\\", StringComparison.Ordinal) ? new DriveInfo(root).AvailableFreeSpace : null;
        }
        // MAC: one tree ("/" and "/Volumes/…"): the disk is the mount point that is the longest start of the file's path
        DriveInfo? best = null;
        foreach (var d in DriveInfo.GetDrives())
        {
            string mount = d.Name;
            bool under = mount == "/" || full.StartsWith(mount.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase);
            if (under && (best == null || mount.Length > best.Name.Length)) best = d;
        }
        return best?.AvailableFreeSpace;
    }

    // ---- the computer does not sleep while it records

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    /// <summary>
    /// MAC: Windows is told with SetThreadExecutionState; a Mac with its own "caffeinate -i" (no idle sleep) for as long as it records —
    /// it is ended when the recording ends, and ends by itself with the player (-w).
    /// </summary>
    private Process? _recCaffeinate;

    private void KeepAwake(bool on)
    {
        if (on == _recAwake) return;
        _recAwake = on;
        if (OperatingSystem.IsWindows())
        {
            const uint Continuous = 0x80000000, System = 0x00000001;
            try { SetThreadExecutionState(on ? Continuous | System : Continuous); } catch { /* not on this system */ }
            return;
        }
        try
        {
            if (on && OperatingSystem.IsMacOS() && File.Exists("/usr/bin/caffeinate"))
            {
                var psi = new ProcessStartInfo("/usr/bin/caffeinate") { UseShellExecute = false, CreateNoWindow = true };
                psi.ArgumentList.Add("-i");
                psi.ArgumentList.Add("-w");
                psi.ArgumentList.Add(Environment.ProcessId.ToString());
                _recCaffeinate = Process.Start(psi);
            }
            else if (!on && _recCaffeinate != null)
            {
                try { if (!_recCaffeinate.HasExited) _recCaffeinate.Kill(); } catch { /* (it ended already) */ }
                _recCaffeinate.Dispose();
                _recCaffeinate = null;
            }
        }
        catch { /* not on this system */ }
    }

    // =================================================================== recording schedules

    private void RecSchedTick(DateTime now)
    {
        var due = RecordingSchedules.Due(RecOpt.Schedules, now, RecOpt.Runs).Where(o => _recSched?.Key != o.Key).ToList();
        if (due.Count == 0) return;
        var o = due[0];
        string name = o.Schedule.Name.Length > 0 ? o.Schedule.Name : "Scheduled recording";
        RecOpt.Runs.TryGetValue(o.Key, out var run);

        if (_rec.IsRecording)       // a recording is running: it goes on, with a marker here
        {
            RecSetRun(o.Key, new RecordingScheduleRun { Done = true });
            RecMark($"Schedule: {name}");
            SetStatus($"Recording schedule “{name}”: a recording is already running — it goes on, with a marker here");
            return;
        }
        if (run?.TryAt is { } tryAt && now < tryAt) return;

        RecGoScheduled(o, name, now, run);
    }

    private void RecGoScheduled(RecordingOccurrence o, string name, DateTime now, RecordingScheduleRun? run)
    {
        RecCheckFormat();
        string? error = _rec.Start(RecordingSchedules.FileBase(o.Schedule, RecOpt.Prefix, now), RecOpt);
        if (error != null)          // (the input is missing, the folder can't be reached…): once a minute, until its time is over
        {
            if (run?.TryAt == null) SetStatus($"Recording schedule “{name}” could not start: {error}", true);
            RecSetRun(o.Key, new RecordingScheduleRun { TryAt = now.AddMinutes(1) });
            return;
        }
        _recSched = new RecSchedNow { Id = o.Schedule.Id, Name = name, Key = o.Key, EndAt = o.End };
        RecSetRun(o.Key, new RecordingScheduleRun { Started = now });
        _recLastSaved = null;
        _recProblem = "";
        _recFormatNote = "";
        _recStopAt = null;
        _recSilentSaid = false;
        RecPlanSplit();
        SetStatus($"Scheduled recording “{name}” started{(now - o.Start > TimeSpan.FromSeconds(90) ? $" (its time began at {o.Time.T})" : "")} — "
                  + (o.End is { } end ? $"it stops by itself at {end:HH:mm}" : "press Stop and save to end it"));
        _log.LogSystem($"Scheduled recording “{name}” started: {_rec.File}");
        RecUi();
    }

    private void RecSetRun(string key, RecordingScheduleRun run)
    {
        RecordingSchedules.SetRun(RecOpt.Runs, key, run, DateTime.Now);
        try { _settings.Save(); } catch { }
        RecWinRefresh();
    }

    /// <summary>The recording a schedule started has ended (by its time, by hand, or by itself).</summary>
    private void RecSchedOver()
    {
        if (_recSched == null) return;
        RecSetRun(_recSched.Key, new RecordingScheduleRun { Done = true });
        _recSched = null;
    }

    private void RecSchedSave()
    {
        try { _settings.Save(); } catch { }
        RecWinRefresh();
        RecSchedButtonUi();
    }

    private void RecSchedAdd_Click(object? sender, RoutedEventArgs e) => EditRecSchedule(null);
    private void RecSchedList_Click(object? sender, RoutedEventArgs e) => OpenRecSchedules();

    /// <summary>The Scheduler tab's button: "Recording schedules (2) — next today 07:00".</summary>
    private void RecSchedButtonUi()
    {
        var now = DateTime.Now;
        var next = RecOpt.Schedules.Select(s => RecordingSchedules.Next(s, now)).Where(o => o != null).OrderBy(o => o!.Start).FirstOrDefault();
        RecSchedButtonText.Text = RecOpt.Schedules.Count == 0 ? "Recording schedules…"
            : $"Recording schedules ({RecOpt.Schedules.Count})" + (next != null ? $" — next {RecordingSchedules.WhenWords(next, now)}" : "");
    }

    // =================================================================== what the bar shows

    private void RecUi()
    {
        bool on = _rec.IsRecording, paused = _rec.IsPaused;
        string key = OptionKey("Top bar|Recorder buttons");
        RecBar.IsVisible = on || !_vis.Visibility.IsHidden(key);      // (while it records it stays)

        RecMain.Tag = !on ? "" : paused ? "paused" : RecIsSilent() ? "silent" : "rec";
        RecMainText.Text = on ? RecordingNames.Clock(_rec.Seconds) : "Recorder";
        if (on) RecMainText.FontFamily = RecClockFont;
        else RecMainText.ClearValue(TextBlock.FontFamilyProperty);
        RecDot.Opacity = on && !paused && DateTime.Now.Millisecond >= 500 ? 0.3 : 1;          // (the dot blinks while it records)
        RecBarMeter.IsVisible = on;
        RecMarkBtn.IsVisible = on;
        int marks = _rec.MarkerCount;
        ToolTip.SetTip(RecMarkBtn, "Place a marker at this moment of the recording" + (marks > 0 && _rec.LastMarker is { } lm ? $" — {marks} so far, the last at {RecordingNames.Clock(lm.Seconds)}" : ""));

        var stopAt = RecStopTime();
        bool soon = stopAt is { } sa && sa - DateTime.Now <= RecStopSoon;
        RecLeftText.IsVisible = soon;
        // (the badge sits inside the pill, as the Recorder tab's "■ 19:05": a line under the pill squeezed the AUTO button away)
        if (soon) { RecLeftText.Text = "■ " + RecLeft(stopAt!.Value); RecLeftText.Opacity = DateTime.Now.Millisecond >= 500 ? 0.35 : 1; }

        ToolTip.SetTip(RecMain, on
            ? $"Recording{(paused ? " (paused)" : "")} — {Path.GetFileName(_rec.File)}{(_rec.Part > 1 ? $" (part {_rec.Part})" : "")}"
              + (stopAt is { } t ? $" — stops by itself at {t:HH:mm} (in {RecLeft(t)})" : "")
              + (RecIsSilent() ? " — nothing has come in for a while: is the microphone on?" : "")
              + " — click for the Recorder"
            : "Recorder — record from a microphone, a line input or a mixer (or what the player plays)");
        RecWinUi();
    }

    // =================================================================== Settings › Recording

    private string RecSourceWords()
    {
        if (RecOpt.Source.Length == 0)
            return RecordingBackend.Current.DefaultInputDevice() is { } d ? $"{RecordingBackend.Current.DefaultInputName} ({d})" : RecordingBackend.Current.DefaultInputName;
        return RecordingChoices.SourceWords(RecOpt);
    }

    /// <summary>The inputs (found again by name when the system gave the chosen one another id), the formats this computer can write, and the rest.</summary>
    private void RecSetFill()
    {
        _recFillingSettings = true;
        try
        {
            if (RecordingChoices.Resolve(RecOpt) is var now && now != RecOpt.Source)
            {
                RecOpt.Source = now;
                _settings.Save();
            }
            var sources = RecordingChoices.Sources(RecOpt);
            RecSourceCombo.Items.Clear();
            foreach (var (id, text) in sources) RecSourceCombo.Items.Add(new ComboItem<string>(id, text));
            RecSourceCombo.DisplayMemberBinding = new Binding(nameof(ComboItem<string>.Text));
            RecSourceCombo.SelectedItem = RecSourceCombo.Items.OfType<ComboItem<string>>().FirstOrDefault(i => i.Value == RecOpt.Source);

            // MAC: only the formats this computer can write are offered (WPF lists the others greyed out)
            RecCheckFormat();
            RecFormatCombo.Items.Clear();
            foreach (var (id, text) in new[] { ("mp3", "MP3 — small files, plays everywhere"), ("wav", "WAV — nothing lost, large files"), ("flac", "FLAC — nothing lost, about half of WAV") })
                if (RecordingBackend.Current.CanEncode(id))
                    RecFormatCombo.Items.Add(new ComboBoxItem { Content = text, Tag = id });
            RecFormatCombo.SelectedItem = RecFormatCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == RecOpt.Format);

            FillCombo(RecKbpsCombo, new[] { (64, "64 kbps — speech, smallest"), (96, "96 kbps — speech"), (128, "128 kbps"), (192, "192 kbps (recommended)"), (256, "256 kbps"), (320, "320 kbps — best") }, RecOpt.Kbps);
            FillCombo(RecSplitCombo, new[] { (0, "Never — one file"), (15, "15 minutes (at :00, :15, :30, :45)"), (30, "30 minutes (at :00 and :30)"), (60, "Hour (on the hour)"), (120, "2 hours") }, RecOpt.SplitMinutes);
            FillCombo(RecSilenceCombo, new[] { (0, "Off"), (30, "30 seconds"), (60, "1 minute"), (120, "2 minutes"), (300, "5 minutes") }, RecOpt.SilenceAlarmSeconds);
            FillCombo(RecDiskCombo, new[] { (0, "Off"), (200, "200 MB"), (500, "500 MB"), (1024, "1 GB"), (2048, "2 GB") }, RecOpt.MinFreeMb);

            RecMonoCheck.IsChecked = RecOpt.Mono;
            RecConfirmCheck.IsChecked = RecOpt.ConfirmStop;
            RecMarkListCheck.IsChecked = RecOpt.MarkList;
            RecAwakeCheck.IsChecked = RecOpt.KeepAwake;
            if (!RecPrefixBox.IsKeyboardFocusWithin) RecPrefixBox.Text = RecOpt.Prefix;
        }
        finally { _recFillingSettings = false; }
        RecSetShow();
        RecSchedButtonUi();
    }

    private static void FillCombo(ComboBox c, (int Value, string Text)[] items, int selected)
    {
        c.Items.Clear();
        foreach (var (v, t) in items) c.Items.Add(new ComboItem<int>(v, t));
        c.DisplayMemberBinding = new Binding(nameof(ComboItem<int>.Text));
        c.SelectedItem = c.Items.OfType<ComboItem<int>>().FirstOrDefault(i => i.Value == selected) ?? c.Items.OfType<ComboItem<int>>().First();
    }

    /// <summary>The notes under the settings (they follow the choices).</summary>
    private void RecSetShow()
    {
        RecKbpsRow.IsVisible = RecOpt.Format == "mp3";
        RecNameNote.Text = $"A recording is named “{RecFileName()}.{RecOpt.Format}” — the date and time it started.";
        RecSizeNote.Text = $"{RecOpt.FormatWords}: one hour is about {RecordingNames.Size(RecOpt.BytesPerHour())}.";
        // MAC: the last sentence names the Mac's microphone permission instead of Windows' (the app bundle's Info.plist asks for it)
        RecSourceNote.Text = RecOpt.Source == RecordingOptions.PlayerSource
            ? "The music as it goes to the sound card — with the volume, fades and jingles as they are. Pre-listening on the other sound card is not in it."
            : RecordingOptions.IsOutput(RecOpt.Source)
            ? "All that this sound card plays, from every program: this player, a browser, a video call. The computer’s own sounds are in it too. Nothing is changed in what you hear."
              + (RecordingBackend.Current.OutputPermission is { Length: > 0 } allow ? $" {allow}. Until then the recording is silent." : "")
            : "A microphone, a line input, a USB mixer — every sound input this computer has. The sound is recorded as it comes in; only the recording volume changes it. To record a speaker, plug the mixer’s recording output into the line input (or use a USB mixer). The player does not play the input back, so nothing can howl. "
              + (Ui.IsMac
                  ? $"If no input is listed, or the meters stay empty: System Settings › Privacy & Security › Microphone must allow {AppSettings.AppName}."
                  : "If no input is listed, or the meters stay empty: Windows Settings › Privacy & security › Microphone must let desktop apps use the microphone.");
        RecFolderText.Text = Recorder.FolderOf(RecOpt);
        RecUi();
    }

    private void RecSourceRefresh_Click(object? sender, RoutedEventArgs e)
    {
        RecSetFill();
        if (_recWin is { IsVisible: true } && !_rec.IsRecording) RecOpenSource();
    }

    private void RecSource_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_recFillingSettings || RecSourceCombo.SelectedItem is not ComboItem<string> item) return;
        RecOpt.Source = item.Value;
        RecOpt.SourceName = RecordingChoices.NameOf(item.Value);
        _settings.Save();
        if (RecordingOptions.IsOutput(item.Value)) RecordingBackend.Current.AskForOutput();
        RecSetShow();
        if (_recWin is { IsVisible: true } && !_rec.IsRecording) RecOpenSource();       // (the Recorder's meters follow the new input)
    }

    private void RecFormat_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_recFillingSettings || RecFormatCombo.SelectedItem is not ComboBoxItem { Tag: string f }) return;
        RecOpt.Format = f;
        _recFormatNote = "";
        _settings.Save();
        RecSetShow();
    }

    private void RecKbps_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_recFillingSettings || Ui.Picked<int>(RecKbpsCombo) is not (> 0 and var k)) return;
        RecOpt.Kbps = k;
        _settings.Save();
        RecSetShow();
    }

    private void RecExtra_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_recFillingSettings) return;
        RecOpt.SplitMinutes = Ui.Picked<int>(RecSplitCombo);
        RecOpt.SilenceAlarmSeconds = Ui.Picked<int>(RecSilenceCombo);
        RecOpt.MinFreeMb = Ui.Picked<int>(RecDiskCombo);
        _settings.Save();
        if (sender == RecSplitCombo && _rec.IsRecording) RecPlanSplit();
        RecUi();
    }

    private void RecOption_Click(object? sender, RoutedEventArgs e)
    {
        if (_recFillingSettings) return;
        RecOpt.Mono = RecMonoCheck.IsChecked == true;
        RecOpt.ConfirmStop = RecConfirmCheck.IsChecked == true;
        RecOpt.MarkList = RecMarkListCheck.IsChecked == true;
        RecOpt.KeepAwake = RecAwakeCheck.IsChecked == true;
        _settings.Save();
        RecSetShow();
    }

    private void RecPrefix_Changed(object? sender, TextChangedEventArgs e)
    {
        if (_recFillingSettings) return;
        RecOpt.Prefix = RecordingNames.CleanPart(RecPrefixBox.Text ?? "", 60);
        _settings.Save();
        RecSetShow();
    }

    private void RecChooseFolder_Click(object? sender, RoutedEventArgs e)
    {
        string current = Recorder.FolderOf(RecOpt);
        var folder = Ui.PickFolder(_settingsWindow is { IsVisible: true } w ? w : this, "Folder for recordings", Directory.Exists(current) ? current : null);
        if (folder == null) return;
        RecOpt.Folder = folder;
        _settings.Save();
        RecSetShow();
        RecWinRefresh();
    }

    private void RecOpenFolder_Click(object? sender, RoutedEventArgs e) => RecOpenFolder();

    private void RecOpenFolder()
    {
        string dir = Recorder.FolderOf(RecOpt);
        try
        {
            Directory.CreateDirectory(dir);
            Ui.OpenPath(dir);
        }
        catch (Exception ex) { SetStatus("Could not open the recordings folder: " + ex.Message, true); }
    }

    private void RecShowInFolder(string file)
    {
        try
        {
            if (File.Exists(file)) Ui.RevealInFinder(file);
            else SetStatus("That recording is not there any more: " + file, true);
        }
        catch (Exception ex) { SetStatus("Could not show the file: " + ex.Message, true); }
    }

    // =================================================================== closing the player while it records

    /// <summary>True: close (nothing records, or the recording was stopped and saved). False: keep the player open.</summary>
    private bool RecAllowClose()
    {
        var running = new List<string>();
        if (_rec.IsRecording) running.Add($"“{Path.GetFileName(_rec.File)}” — {RecordingNames.Clock(_rec.Seconds)} recorded so far.");
        running.AddRange(_rack.Units.Where(u => u.IsRecording).Select(u => $"“{u.Name}” — {RecordingNames.Clock(u.Recorder.Seconds)} recorded so far{(u.EndsAt is { } end ? $", planned until {RecordingSchedules.Hm(end)}" : "")}."));
        if (running.Count == 0) return true;
        bool one = running.Count == 1;
        int answer = Ui.Choose(this,
            $"{(one ? "A recording is running" : $"{running.Count} recordings are running")}.\n\n{string.Join("\n", running)}\n\nClosing {AppSettings.AppName} stops {(one ? "the recording" : "them")}. What has been recorded is saved."
            + (_rack.Units.Any(u => u.EndsAt != null) ? " Opened again before the planned end, the player records the rest in a new file." : ""),
            new[] { one ? "Stop the recording and close" : "Stop them and close", "Keep recording" }, primary: 0, defaultIndex: 1);
        if (answer != 0) return false;
        RecSchedOver();
        try
        {
            var stop = _rec.IsRecording ? _rec.StopAsync() : Task.FromResult(RecordingResult.Fail(""));
            var rack = _rack.CloseAsync();
            if (!Task.WhenAll(stop, rack).Wait(TimeSpan.FromSeconds(90))) return true;       // (the window is closing: Saved's turn would not come)
            if (stop.Result.Ok) RecRemember(stop.Result);
            foreach (var r in rack.Result.Append(stop.Result).Where(r => r.Ok))
                _log.LogSystem($"Recording saved as the player closed: {r.File} ({Ui2.Len(r.Seconds)})");
        }
        catch { /* closing anyway */ }
        return true;
    }

    private void RecShutdown()
    {
        _recTimer.Stop();
        KeepAwake(false);
        try { _recWin?.Close(); } catch { }
        try { _recSchedWin?.Close(); } catch { }
        try { _rackWin?.Window.Close(); } catch { }
        try { _rec.Dispose(); } catch { }
        try { _rack.Dispose(); } catch { }
    }
}

/// <summary>Small text helpers for the Recorder.</summary>
internal static class Ui2
{
    /// <summary>1:02:03 or 12:34 — a length.</summary>
    public static string Len(double seconds)
    {
        long s = Math.Max(0, (long)Math.Round(seconds));
        return s >= 3600 ? $"{s / 3600}:{s % 3600 / 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";
    }
}
