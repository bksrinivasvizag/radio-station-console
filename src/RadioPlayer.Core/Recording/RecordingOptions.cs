namespace RadioPlayer.Core.Recording;

/// <summary>
/// Everything about a recording that is chosen in Settings › Recording (as in BK Audio Player), plus the Recorder's own memory
/// (its window's place, the recording schedules, what was saved last). Kept in <see cref="Models.AppSettings.Recording"/>.
/// </summary>
public sealed class RecordingOptions
{
    /// <summary>The source "what this player plays": the music as it goes to the on-air sound card.</summary>
    public const string PlayerSource = "player";

    /// <summary>A source that starts with this is a sound card's own sound (all that plays on it): the card's id follows, or nothing for the default one.</summary>
    public const string OutputPrefix = "out:";

    public static bool IsOutput(string? source) => source?.StartsWith(OutputPrefix, StringComparison.Ordinal) == true;

    /// <summary>"" = the system's default input, <see cref="PlayerSource"/>, the id of a sound input, or <see cref="OutputPrefix"/> and a sound card's id.</summary>
    public string Source { get; set; } = "";
    /// <summary>The chosen input's or sound card's name, so it is found again when the system gives it another id.</summary>
    public string SourceName { get; set; } = "";
    /// <summary>mp3, wav or flac.</summary>
    public string Format { get; set; } = "mp3";
    /// <summary>MP3 quality: 64, 96, 128, 192, 256 or 320.</summary>
    public int Kbps { get; set; } = 192;
    public bool Mono { get; set; }
    /// <summary>The recording volume, 0–200 % (100 = the sound as it comes in).</summary>
    public int Gain { get; set; } = 100;
    /// <summary>What the file's name starts with ("" = "Recording"); the date and time follow.</summary>
    public string Prefix { get; set; } = "";
    /// <summary>The folder the recordings are saved in ("" = Music › Radio Station Console recordings).</summary>
    public string Folder { get; set; } = "";
    /// <summary>"Stop and save" asks first.</summary>
    public bool ConfirmStop { get; set; } = true;
    /// <summary>Keep the markers as a list (.csv) beside every recording, also when the file holds them.</summary>
    public bool MarkList { get; set; }

    // ---- added in Radio Station Console (not in BK Audio Player)

    /// <summary>The computer does not go to sleep while a recording runs.</summary>
    public bool KeepAwake { get; set; } = true;
    /// <summary>A new file every so many minutes (0 = one file for the whole recording).</summary>
    public int SplitMinutes { get; set; }
    /// <summary>Warn when nothing louder than a whisper came in for this many seconds while recording (0 = off).</summary>
    public int SilenceAlarmSeconds { get; set; } = 60;
    /// <summary>Stop and save before the disk is full: when less than this many MB are free (0 = off).</summary>
    public int MinFreeMb { get; set; } = 500;

    // ---- the Recorder's memory

    public List<RecordingSchedule> Schedules { get; set; } = new();
    /// <summary>Which scheduled times have run (key: "id|yyyy-MM-dd|HH:mm"); only today's and yesterday's are kept.</summary>
    public Dictionary<string, RecordingScheduleRun> Runs { get; set; } = new();
    /// <summary>The last recordings saved (newest first, at most 10).</summary>
    public List<string> Recent { get; set; } = new();
    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public double WindowWidth { get; set; } = 380;

    public static readonly int[] KbpsChoices = { 64, 96, 128, 192, 256, 320 };
    public static readonly string[] Formats = { "mp3", "wav", "flac" };

    /// <summary>Puts values read from an older or hand-edited settings file back in range.</summary>
    public void Clean()
    {
        Source ??= ""; SourceName ??= ""; Prefix ??= ""; Folder ??= "";
        Format = Formats.Contains(Format?.ToLowerInvariant()) ? Format!.ToLowerInvariant() : "mp3";
        if (!KbpsChoices.Contains(Kbps)) Kbps = 192;
        Gain = Math.Clamp(Gain, 0, 200);
        SplitMinutes = Math.Clamp(SplitMinutes, 0, 24 * 60);
        SilenceAlarmSeconds = Math.Clamp(SilenceAlarmSeconds, 0, 3600);
        MinFreeMb = Math.Clamp(MinFreeMb, 0, 100_000);
        Schedules = (Schedules ?? new()).Select(RecordingSchedules.Clean).Where(s => s != null).Select(s => s!).ToList();
        Runs ??= new();
        Recent = (Recent ?? new()).Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToList();
        if (double.IsNaN(WindowWidth) || WindowWidth < 340 || WindowWidth > 900) WindowWidth = 380;
    }

    /// <summary>"MP3 192 kbps, mono" · "WAV" · "FLAC, mono".</summary>
    public string FormatWords => (Format == "mp3" ? $"MP3 {Kbps} kbps" : Format.ToUpperInvariant()) + (Mono ? ", mono" : "");

    /// <summary>About how many bytes one hour takes (FLAC: about 60 % of WAV).</summary>
    public long BytesPerHour(int rate = 48000)
    {
        long wav = (long)rate * (Mono ? 2 : 4) * 3600;
        return Format switch { "mp3" => Kbps * 125L * 3600, "flac" => (long)(wav * 0.6), _ => wav };
    }
}

/// <summary>
/// A recording schedule (BK Audio Player's "Add recording schedule"): at its times the Recorder starts by itself, and the file is
/// saved after a number of minutes, at a time of the clock, or when the user stops it.
/// </summary>
public sealed class RecordingSchedule
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>"auto": the usual name of a recording; "name": <see cref="FileName"/>. The date and time follow either.</summary>
    public string File { get; set; } = "auto";
    public string FileName { get; set; } = "";
    public List<RecordingTime> Times { get; set; } = new();
    /// <summary>"daily", "date" (one day, <see cref="Date"/>) or "days" (<see cref="Days"/>).</summary>
    public string Repeat { get; set; } = "daily";
    /// <summary>yyyy-MM-dd, for <see cref="Repeat"/> "date".</summary>
    public string Date { get; set; } = "";
    /// <summary>0 = Sunday … 6 = Saturday, for <see cref="Repeat"/> "days".</summary>
    public List<int> Days { get; set; } = new();
    public bool Enabled { get; set; } = true;
}

/// <summary>One start time of a recording schedule, with its own stop.</summary>
public sealed class RecordingTime
{
    /// <summary>HH:mm.</summary>
    public string T { get; set; } = "07:00";
    /// <summary>"minutes", "time" (at <see cref="Until"/>) or "manual" (until Stop and save is pressed).</summary>
    public string Stop { get; set; } = "minutes";
    public int Minutes { get; set; } = 60;
    /// <summary>HH:mm, for <see cref="Stop"/> "time" (earlier than the start: the next day).</summary>
    public string Until { get; set; } = "";
}

/// <summary>What became of a scheduled time: it ran (or was passed), or it failed and is tried again at <see cref="TryAt"/>.</summary>
public sealed class RecordingScheduleRun
{
    public bool Done { get; set; }
    public DateTime? Started { get; set; }
    public DateTime? TryAt { get; set; }
}
