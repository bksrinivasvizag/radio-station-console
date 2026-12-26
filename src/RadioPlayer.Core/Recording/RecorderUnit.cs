using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using RadioPlayer.Core.Audio;

namespace RadioPlayer.Core.Recording;

/// <summary>What is chosen for one of the recorders 1, 2, 3 (<see cref="RecorderUnit"/>).</summary>
public sealed class RecorderUnitSettings
{
    /// <summary>"Talk show" ("" = "Recorder 2"). Its files start with it.</summary>
    public string Name { get; set; } = "";
    /// <summary>The sound, format, quality and folder; its times are the one schedule in <see cref="RecordingOptions.Schedules"/>.</summary>
    public RecordingOptions Options { get; set; } = new() { Source = RecordingOptions.PlayerSource };

    /// <summary>When it records by itself.</summary>
    [JsonIgnore]
    public RecordingSchedule Plan
    {
        get
        {
            if (Options.Schedules.Count == 0) Options.Schedules.Add(new RecordingSchedule { Id = RecordingSchedules.NewId() });
            return Options.Schedules[0];
        }
        set => Options.Schedules = new List<RecordingSchedule> { value };
    }

    /// <summary>Puts values read from an older or hand-edited settings file back in range.</summary>
    public void Clean()
    {
        Name = RecordingSchedules.OneLine(Name, 40);
        Options ??= new() { Source = RecordingOptions.PlayerSource };
        Options.Clean();
        if (Options.Schedules.Count > 1) Options.Schedules.RemoveRange(1, Options.Schedules.Count - 1);
        _ = Plan;
    }

    private static readonly JsonSerializerOptions Json = new() { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };
    public RecorderUnitSettings Copy() => JsonSerializer.Deserialize<RecorderUnitSettings>(JsonSerializer.Serialize(this, Json), Json)!;

    /// <summary>
    /// Why this plan can't be kept, or null. One recorder makes one recording at a time, so its times may touch but not overlap (a recording
    /// past midnight also counts against the next morning).
    /// </summary>
    public static string? Problem(RecordingSchedule plan)
    {
        const int Day = 24 * 60;
        static int Min(string t) => (int)TimeSpan.ParseExact(t, @"hh\:mm", CultureInfo.InvariantCulture).TotalMinutes;
        var spans = new List<(int From, int To, string Words)>();
        foreach (var t in plan.Times)
        {
            if (!RecordingSchedules.IsHm(t.T)) return "Type the time it starts, for example 18:00.";
            if (t.Stop == "time" && !RecordingSchedules.IsHm(t.Until)) return "Type the time it ends, for example 18:30.";
            if (t.Stop == "manual") continue;                                          // (it ends by hand, or when the next one starts)
            int from = Min(t.T), to = t.Stop == "minutes" ? from + t.Minutes : Min(t.Until);
            if (to == from) return $"It starts and ends at {t.T}. Choose another end.";
            if (to < from) to += Day;
            spans.Add((from, to, $"{t.T} – {to / 60 % 24:00}:{to % 60:00}"));
        }
        if (plan.Times.GroupBy(t => t.T).FirstOrDefault(g => g.Count() > 1) is { } twice) return $"Two times start at {twice.Key}.";
        if (plan.Times.Count > 0 && plan.Repeat == "days" && plan.Days.Count == 0) return "Choose at least one day.";
        if (plan.Times.Count > 0 && plan.Repeat == "date" && plan.Date.Length == 0) return "Choose the date.";

        bool nextDay = plan.Repeat switch { "days" => plan.Days.Any(d => plan.Days.Contains((d + 1) % 7)), "date" => false, _ => true };
        foreach (var a in spans)
            foreach (var b in spans)
                if (a != b && a.From < b.To && b.From < a.To || nextDay && a.From + Day < b.To)
                    return a == b ? $"{a.Words} runs into the next day’s recording. Choose another end."
                                  : $"{a.Words} and {b.Words} overlap. One recorder makes one recording at a time: use another recorder for one of them.";
        return null;
    }
}

/// <summary>What a recorder can record from and which files this computer can write, in words for a list.</summary>
public static class RecordingChoices
{
    /// <summary>The player's own output, then every sound card (<see cref="Cards"/>).</summary>
    public static List<(string Id, string Text)> Sources(RecordingOptions o)
        => Cards(o).Prepend((RecordingOptions.PlayerSource, PlayerText)).ToList();

    public const string PlayerText = "What the player plays";

    /// <summary>The sound cards: first what each of them plays (where this computer can record that), then their inputs. One that was chosen and is gone stays in the list.</summary>
    public static List<(string Id, string Text)> Cards(RecordingOptions o)
    {
        var backend = RecordingBackend.Current;
        var list = new List<(string, string)>();
        if (backend.DefaultOutputName.Length > 0)
        {
            list.Add((RecordingOptions.OutputPrefix, backend.DefaultOutputDevice() is { } play ? $"{backend.DefaultOutputName} ({play}): what it plays" : backend.DefaultOutputName));
            list.AddRange(backend.GetOutputDevices().Select(d => (RecordingOptions.OutputPrefix + d.Id, d.Name + ": what it plays")));
        }
        list.Add(("", backend.DefaultInputDevice() is { } input ? $"{backend.DefaultInputName} ({input})" : backend.DefaultInputName));
        list.AddRange(backend.GetInputDevices().Select(i => (i.Id, i.Name + ": input")));
        string now = Resolve(o);
        if (now != RecordingOptions.PlayerSource && list.All(s => s.Item1 != now)) list.Add((now, $"{Chosen(o)} (not connected)"));
        return list;
    }

    private static string Chosen(RecordingOptions o)
        => o.SourceName.Length > 0 ? o.SourceName : RecordingOptions.IsOutput(o.Source) ? "The sound card chosen before" : "The input chosen before";

    /// <summary>The card a recorder starts with when "Sound card" is chosen: what the default card plays, or the default input where that can't be recorded.</summary>
    public static string FirstCard => RecordingBackend.Current.DefaultOutputName.Length > 0 ? RecordingOptions.OutputPrefix : "";

    /// <summary>The name to keep with a source, so it is found again when its id changes ("" for the player and the default entries).</summary>
    public static string NameOf(string source)
        => source is "" or RecordingOptions.PlayerSource or RecordingOptions.OutputPrefix ? ""
         : RecordingOptions.IsOutput(source) ? RecordingBackend.Current.GetOutputDevices().FirstOrDefault(d => RecordingOptions.OutputPrefix + d.Id == source)?.Name ?? ""
         : RecordingBackend.Current.GetInputDevices().FirstOrDefault(i => i.Id == source)?.Name ?? "";

    /// <summary>The source to open: a chosen input or sound card is found again by its name when the system gave it another id.</summary>
    public static string Resolve(RecordingOptions o)
    {
        if (o.Source is "" or RecordingOptions.PlayerSource or RecordingOptions.OutputPrefix || o.SourceName.Length == 0) return o.Source;
        bool plays = RecordingOptions.IsOutput(o.Source);
        var there = plays ? RecordingBackend.Current.GetOutputDevices().Select(d => (Id: RecordingOptions.OutputPrefix + d.Id, d.Name)).ToList()
                          : RecordingBackend.Current.GetInputDevices().Select(i => (i.Id, i.Name)).ToList();
        return there.Any(d => d.Id == o.Source) ? o.Source : there.FirstOrDefault(d => d.Name == o.SourceName).Id ?? o.Source;
    }

    /// <summary>"what the player plays" · "what Speakers plays" · "Microphone" …, for a sentence.</summary>
    public static string SourceWords(RecordingOptions o)
    {
        if (o.Source == RecordingOptions.PlayerSource) return "what the player plays";
        if (o.Source == RecordingOptions.OutputPrefix)
            return RecordingBackend.Current.DefaultOutputDevice() is { } d ? $"what the default sound card plays ({d})" : "what this computer plays";
        if (RecordingOptions.IsOutput(o.Source)) return o.SourceName.Length > 0 ? $"what {o.SourceName} plays" : "what a sound card plays";
        return o.Source.Length == 0 ? "the default input" : o.SourceName.Length > 0 ? o.SourceName : "an input";
    }

    /// <summary>With a sound card's own sound: " (what the user must allow)", else "".</summary>
    public static string PermissionHint(RecordingOptions o)
        => RecordingOptions.IsOutput(o.Source) && RecordingBackend.Current.OutputPermission is { Length: > 0 } p ? $" ({p})" : "";

    /// <summary>What is written when <paramref name="format"/> is chosen: this computer may not have its encoder.</summary>
    public static string Written(string format)
        => format == "wav" || RecordingBackend.Current.CanEncode(format) ? format : RecordingBackend.Current.CanEncode("flac") ? "flac" : "wav";

    /// <summary>"mp3 128" → "MP3 128 kbps" …; only what this computer can write.</summary>
    public static List<(string Id, string Text)> Formats()
    {
        var list = new List<(string, string)>();
        if (RecordingBackend.Current.CanEncode("mp3")) list.AddRange(RecordingOptions.KbpsChoices.Select(k => ($"mp3 {k}", $"MP3 {k} kbps{(k == 192 ? " (recommended)" : "")}")));
        if (RecordingBackend.Current.CanEncode("flac")) list.Add(("flac", "FLAC, nothing lost, about half of WAV"));
        list.Add(("wav", "WAV, nothing lost, large files"));
        return list;
    }

    public static string FormatId(RecordingOptions o) => Written(o.Format) is var f && f == "mp3" ? $"mp3 {o.Kbps}" : f;

    public static void SetFormat(RecordingOptions o, string id)
    {
        var parts = id.Split(' ');
        o.Format = parts[0];
        if (parts.Length > 1 && int.TryParse(parts[1], out int k)) o.Kbps = k;
    }

    /// <summary>"MP3 192" · "WAV, mono".</summary>
    public static string FormatWords(RecordingOptions o) => (Written(o.Format) is var f && f == "mp3" ? $"MP3 {o.Kbps}" : f.ToUpperInvariant()) + (o.Mono ? ", mono" : "");
}

/// <summary>
/// One of the recorders 1, 2, 3: a <see cref="Recording.Recorder"/> of its own with its own times, sound, format and folder. They have nothing to
/// do with each other or with the Recorder at the top right, so all can record at the same time: the whole programme, and a talk show out of it.
///
/// <see cref="TickAsync"/> is called about once a second and does what is due. At its time the recording starts (a recording that still runs is
/// saved, and the planned one goes on without a gap in its own file), and at its end it is saved. When the input or the drive is missing or goes
/// away, a planned recording is tried again until its end. The player closed in between: what is left is recorded after it is opened again.
/// Everything here runs on the UI thread; the recorder's own events are brought there by <c>post</c>.
/// </summary>
public sealed class RecorderUnit : IDisposable
{
    private const long Mb = 1024 * 1024;
    /// <summary>A recording that could not start (or broke off) is tried again after this long, later once a minute.</summary>
    public static readonly TimeSpan Retry = TimeSpan.FromSeconds(15);

    private readonly Action<Action> _post;
    private bool _busy, _stopping, _silentSaid;
    private int _failed;                                     // tries in a row that did not work
    private DateTime _now = DateTime.Now, _splitAt = DateTime.MaxValue, _diskAt;
    private Task? _folder;                                   // looking at the folder (a network drive may not answer)

    public RecorderUnit(int number, RecorderUnitSettings settings, Func<PlayerEngine?> player, Action<Action> post)
    {
        Number = number;
        Settings = settings;
        _post = post;
        Recorder = new Recorder(player) { Gain = settings.Options.Gain / 100f };
        Recorder.Changed += () => _post(() => Changed?.Invoke());
        Recorder.Saved += r => _post(() => OnSaved(r));
        Recorder.EndedByItself += (r, why) => _post(() => OnEnded(r, why));
    }

    public int Number { get; }
    public RecorderUnitSettings Settings { get; }
    public Recorder Recorder { get; }
    private RecordingOptions Opt => Settings.Options;

    public string Name => Settings.Name.Length > 0 ? Settings.Name : $"Recorder {Number}";
    public string Folder => Recorder.FolderOf(Opt);
    public bool IsRecording => Recorder.IsRecording;
    /// <summary>The planned recording that runs now (null: none, or one started by hand).</summary>
    public RecordingOccurrence? Running { get; private set; }
    /// <summary>When the recording ends by itself.</summary>
    public DateTime? EndsAt => IsRecording ? Running?.End : null;
    /// <summary>What went wrong last ("" = nothing).</summary>
    public string Problem { get; private set; } = "";
    public RecordingResult? LastSaved { get; private set; }

    /// <summary>What it shows changed.</summary>
    public event Action? Changed;
    /// <summary>Something to tell the user and to write in the log; true: a problem.</summary>
    public event Action<string, bool>? Said;
    /// <summary>The settings must be saved (which times have run is kept there).</summary>
    public event Action? Save;

    /// <summary>
    /// Other settings. The recording volume counts at once, and so does a new end of the recording that runs; the rest from the next file on.
    /// </summary>
    public void Use(RecorderUnitSettings s)
    {
        s.Clean();
        s.Options.Runs = Opt.Runs;
        Settings.Name = s.Name;
        Settings.Options = s.Options;
        Recorder.Gain = Opt.Gain / 100f;
        if (Running is { } now && Settings.Plan.Times.FirstOrDefault(t => t.T == now.Time.T) is { } same)
            Running = RecordingSchedules.Occurrence(Settings.Plan, same, now.Start.Date) with { Key = now.Key };
        if (IsRecording) PlanSplit(_now);
        // (what could not start is tried again at once with the new settings)
        Problem = "";
        _failed = 0;
        foreach (var run in Opt.Runs.Values) run.TryAt = null;
        Save?.Invoke();
        Changed?.Invoke();
    }

    /// <summary>"Talk show 2026-12-23 18-00-00".</summary>
    public string FileName(DateTime at) => RecordingNames.FileName(Name, at);

    // ------------------------------------------------------------------ by hand

    /// <summary>Record: starts at once and goes on until Stop, or until its next planned time (that one gets its own file).</summary>
    public async Task<string?> StartAsync(DateTime now)
    {
        if (IsRecording || _busy || _stopping) return null;
        _busy = true;
        try
        {
            _now = now;
            Problem = await BeginAsync(now) ?? "";
            if (Problem.Length > 0) Said?.Invoke($"{Name} could not start: {Problem}", true);
            else Began(now, $"{Name} records: {Path.GetFileName(Recorder.File)}");
            return Problem.Length > 0 ? Problem : null;
        }
        finally
        {
            _busy = false;
            Changed?.Invoke();
        }
    }

    /// <summary>Stop and save. A planned recording that is stopped does not start again for that time.</summary>
    public async Task<RecordingResult?> StopAsync(string? why = null)
    {
        if (!IsRecording || _stopping) return null;
        _stopping = true;
        try
        {
            Over();
            _splitAt = DateTime.MaxValue;
            var r = await Recorder.StopAsync();
            Recorder.Close();
            if (r.Ok) Said?.Invoke($"{Name}: {why ?? "saved"}: {Path.GetFileName(r.File)} ({RecordingNames.Clock(r.Seconds)}, {RecordingNames.Size(r.Size)})", false);
            else Said?.Invoke($"{Name}: {Problem = r.Error ?? "the recording could not be saved"}", true);
            return r;
        }
        finally
        {
            _stopping = false;
            Changed?.Invoke();
        }
    }

    /// <summary>The player closes: what is recorded is saved. A planned time is not over: what is left of it is recorded after the next start.</summary>
    public async Task<RecordingResult?> CloseAsync()
    {
        if (!IsRecording) return null;
        _stopping = true;                    // (nothing starts any more)
        return await Recorder.StopAsync().ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ by its times

    public RecordingOccurrence? Next(DateTime now) => RecordingSchedules.Next(Settings.Plan, now);

    /// <summary>Does what is due at <paramref name="now"/>.</summary>
    public async Task TickAsync(DateTime now)
    {
        if (_busy || _stopping) return;
        _busy = true;
        try
        {
            _now = now;
            // the latest start counts: a time that begins where another ends takes over from it
            var due = RecordingSchedules.Due(Opt.Schedules, now, Opt.Runs).LastOrDefault();
            if (due != null && Running != null && due.Start <= Running.Start) due = null;
            if (due != null && !(Opt.Runs.TryGetValue(due.Key, out var run) && run.TryAt is { } at && now < at)) await StartPlannedAsync(due, now);
            else if (EndsAt is { } end && now >= end) await StopAsync("its time is over, saved");
            if (IsRecording) await LookAfterAsync(now);
        }
        finally { _busy = false; }
    }

    private async Task StartPlannedAsync(RecordingOccurrence due, DateTime now)
    {
        string? error;
        if (IsRecording && Recorder.Source == RecordingChoices.Resolve(Opt))
        {
            Over();
            error = await FolderProblemAsync() ?? Recorder.NewFile(FileName(now), Opt);
            if (error != null) await StopAsync();                    // (it would have no end)
        }
        else
        {
            if (IsRecording) await StopAsync();
            error = await BeginAsync(now);
        }

        if (error != null)                                           // (tried again until its time is over)
        {
            if (Problem != error) Said?.Invoke($"{Name} could not start at {due.Time.T}: {error}. It is tried again{(due.End is { } e ? $" until {RecordingSchedules.Hm(e)}" : "")}.", true);
            Problem = error;
            TryAgain(due.Key);
        }
        else
        {
            Problem = "";
            Running = due;
            SetRun(due.Key, new RecordingScheduleRun { Started = now });
            Began(now, $"{Name} records{(due.End is { } end ? $" until {RecordingSchedules.Hm(end)}" : "")}: {Path.GetFileName(Recorder.File)}");
        }
        Changed?.Invoke();
    }

    /// <summary>While it records: a new file every …, no sound coming in, the disk nearly full.</summary>
    private async Task LookAfterAsync(DateTime now)
    {
        if (now >= _splitAt)
        {
            if (Recorder.NewFile(FileName(now), Opt) is { } error) Said?.Invoke($"{Name}: a new file could not be started ({error}). It goes on in the same file.", true);
            PlanSplit(now);
        }
        if (!IsSilent(now)) _silentSaid = false;
        else if (!_silentSaid)
        {
            _silentSaid = true;
            Said?.Invoke($"{Name}: no sound has come in for {(Opt.SilenceAlarmSeconds >= 60 ? $"{Opt.SilenceAlarmSeconds / 60} min" : $"{Opt.SilenceAlarmSeconds} s")}{RecordingChoices.PermissionHint(Opt)}", true);
        }
        if (Opt.MinFreeMb > 0 && now - _diskAt > TimeSpan.FromSeconds(10))
        {
            _diskAt = now;
            if (await FreeSpaceAsync() is { } free && free < Opt.MinFreeMb * Mb && IsRecording)
            {
                string? key = Running?.Key;
                string problem = $"the disk is nearly full ({RecordingNames.Size(free)} free)";
                await StopAsync(problem + ", stopped and saved");
                Problem = problem;
                if (key != null) TryAgain(key);                      // (it goes on when there is room again)
                Changed?.Invoke();
            }
        }
    }

    /// <summary>Opens the input and the file. Null when it records, else why not.</summary>
    private async Task<string?> BeginAsync(DateTime now)
    {
        if (await FolderProblemAsync() is { } problem) return problem;
        string source = RecordingChoices.Resolve(Opt);
        try { if (Recorder.Source != source || !Recorder.IsListening) Recorder.Listen(source); }
        catch (Exception ex) { return ex.Message.Trim().TrimEnd('.'); }
        string kept = Opt.Source;
        Opt.Source = source;                                          // (Start opens what the settings say)
        string? error = Recorder.Start(FileName(now), Opt);
        Opt.Source = kept;
        if (error != null) Recorder.Close();
        return error?.TrimEnd('.');
    }

    private async Task<string?> FolderProblemAsync()
    {
        string dir = Folder;
        try
        {
            if (_folder is { IsCompleted: false }) throw new TimeoutException();
            var look = Task.Run(() => { Directory.CreateDirectory(dir); return FreeSpace(dir); });
            _folder = look;
            long? free = await look.WaitAsync(TimeSpan.FromSeconds(8));
            // (a little more than where it stops, so it does not start and stop in turn)
            return Opt.MinFreeMb > 0 && free is { } f && f < (Opt.MinFreeMb + 200) * Mb ? $"the disk is nearly full ({RecordingNames.Size(f)} free)" : null;
        }
        catch (TimeoutException) { return $"the folder “{dir}” does not answer. Is the drive connected?"; }
        catch (Exception ex) { return $"the folder “{dir}” can’t be used ({ex.Message.Trim().TrimEnd('.')})"; }
    }

    private async Task<long?> FreeSpaceAsync()
    {
        string dir = Folder;
        if (_folder is { IsCompleted: false }) return null;
        var look = Task.Run(() => FreeSpace(dir));
        _folder = look;
        try { return await look.WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (TimeoutException) { return null; }
    }

    /// <summary>Free bytes on the folder's drive; null: not known (a network folder).</summary>
    private static long? FreeSpace(string dir)
    {
        try
        {
            string? drive = OperatingSystem.IsWindows() ? Path.GetPathRoot(Path.GetFullPath(dir)) : dir;
            return string.IsNullOrEmpty(drive) || drive.StartsWith(@"\\", StringComparison.Ordinal) ? null : new DriveInfo(drive).AvailableFreeSpace;
        }
        catch { return null; }
    }

    private void Began(DateTime now, string words)
    {
        LastSaved = null;
        _failed = 0;
        _silentSaid = false;
        _diskAt = now;
        PlanSplit(now);
        Said?.Invoke(words, false);
    }

    /// <summary>The planned recording that runs is over: it does not start again.</summary>
    private void Over()
    {
        if (Running is not { } o) return;
        Running = null;
        SetRun(o.Key, new RecordingScheduleRun { Done = true });
    }

    private void TryAgain(string key) => SetRun(key, new RecordingScheduleRun { TryAt = _now + (++_failed > 4 ? TimeSpan.FromMinutes(1) : Retry) });

    private void SetRun(string key, RecordingScheduleRun run)
    {
        RecordingSchedules.SetRun(Opt.Runs, key, run, _now);
        Save?.Invoke();
    }

    /// <summary>"A new file every …", on the clock (every hour on the hour); not a file of a few seconds.</summary>
    private void PlanSplit(DateTime now)
    {
        int m = Opt.SplitMinutes;
        if (m <= 0) { _splitAt = DateTime.MaxValue; return; }
        var next = now.Date.AddMinutes(Math.Ceiling(((now - now.Date).TotalMinutes + 0.001) / m) * m);
        _splitAt = next - now < TimeSpan.FromMinutes(1) ? next.AddMinutes(m) : next;
    }

    public bool IsSilent(DateTime now) => IsRecording && Opt.SilenceAlarmSeconds > 0 && (now - Recorder.LastSoundAt).TotalSeconds >= Opt.SilenceAlarmSeconds;

    private void OnSaved(RecordingResult r)
    {
        if (!r.Ok) return;
        LastSaved = r;
        if (!r.Last) Said?.Invoke($"{Name}: saved: {Path.GetFileName(r.File)} ({RecordingNames.Clock(r.Seconds)}, {RecordingNames.Size(r.Size)}). It goes on in a new file.", false);
        Changed?.Invoke();
    }

    /// <summary>The input or the drive went away. What was recorded is saved; a planned recording is tried again until its end.</summary>
    private void OnEnded(RecordingResult r, string why)
    {
        var o = Running;
        Running = null;
        _splitAt = DateTime.MaxValue;
        Problem = why;
        Recorder.Close();
        if (o != null) TryAgain(o.Key);
        Said?.Invoke($"{Name}: {why}. {(r.Ok ? $"What was recorded is saved ({RecordingNames.Clock(r.Seconds)})." : "The recording stopped.")}{(o != null ? " It is tried again." : "")}", true);
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ in words

    /// <summary>"06:00 – 22:00 · 23:00 – 23:30, every day" ("" = no times).</summary>
    public string TimesWords(DateTime now)
    {
        var plan = Settings.Plan;
        return plan.Times.Count == 0 ? "" : $"{string.Join(" · ", plan.Times.Select(t => Span(RecordingSchedules.Occurrence(plan, t, now))))}, {RecordingSchedules.DaysWords(plan, now)}";
    }

    private static string Span(RecordingOccurrence o) => RecordingSchedules.Hm(o.Start) + (o.End is { } e ? $" – {RecordingSchedules.Hm(e)}" : "");

    /// <summary>One line: what it does now, or when it records next. True: it needs a look.</summary>
    public (string Words, bool Warn) State(DateTime now)
    {
        if (IsRecording)
            return IsSilent(now) ? ("Records, but no sound comes in", true)
                 : (EndsAt is { } end ? $"Until {RecordingSchedules.Hm(end)}{(end.Date > now.Date ? " tomorrow" : "")}" : "Until you press Stop", false);
        if (Problem.Length > 0) return (char.ToUpper(Problem[0]) + Problem[1..], true);
        var plan = Settings.Plan;
        if (plan.Times.Count == 0) return ("No times yet", false);
        if (!plan.Enabled) return ("Its times are off", false);
        return (Next(now) is { } next ? "Next: " + RecordingSchedules.WhenWords(next, now) + (next.End is { } e ? $" – {RecordingSchedules.Hm(e)}" : "") : "Its date is over", false);
    }

    public void Dispose() => Recorder.Dispose();
}

/// <summary>The recorders 1, 2 and 3.</summary>
public sealed class RecorderRack : IDisposable
{
    public const int Count = 3;
    public IReadOnlyList<RecorderUnit> Units { get; }

    /// <param name="settings">The list in the app's settings; it is filled up to three.</param>
    public RecorderRack(List<RecorderUnitSettings> settings, Func<PlayerEngine?> player, Action<Action> post)
    {
        settings.RemoveAll(s => s == null);
        while (settings.Count < Count) settings.Add(new RecorderUnitSettings());
        foreach (var s in settings) s.Clean();
        Units = settings.Take(Count).Select((s, i) => new RecorderUnit(i + 1, s, player, post)).ToList();
    }

    public bool AnyRecording => Units.Any(u => u.IsRecording);

    public Task TickAsync(DateTime now) => Task.WhenAll(Units.Select(u => u.TickAsync(now)));

    /// <summary>The player closes: all are saved.</summary>
    public async Task<List<RecordingResult>> CloseAsync()
        => (await Task.WhenAll(Units.Select(u => u.CloseAsync())).ConfigureAwait(false)).Where(r => r != null).Select(r => r!).ToList();

    /// <summary>The button at the top right: one line for each recorder.</summary>
    public string Words(DateTime now) => string.Join("\n", Units.Select(u => $"{u.Number}  {(u.Settings.Name.Length > 0 ? u.Name + ": " : "")}{(u.IsRecording ? $"records, {char.ToLower(u.State(now).Words[0])}{u.State(now).Words[1..]}" : u.State(now).Words)}"));

    public void Dispose() { foreach (var u in Units) u.Dispose(); }
}
