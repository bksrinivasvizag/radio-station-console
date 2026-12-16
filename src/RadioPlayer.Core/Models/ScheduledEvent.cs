using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace RadioPlayer.Core.Models;

/// <summary>What a 1.0 timed event did (one action, one path). Read from old schedule files only, then moved into the new fields.</summary>
public enum ScheduleAction
{
    PlayTrack,
    InsertNext,
    StartPlaylist,
    OverlayCart,
    StopPlayback
}

[Flags]
public enum DayFlags
{
    None = 0,
    Monday = 1, Tuesday = 2, Wednesday = 4, Thursday = 8, Friday = 16, Saturday = 32, Sunday = 64,
    Weekdays = Monday | Tuesday | Wednesday | Thursday | Friday,
    All = Weekdays | Saturday | Sunday
}

/// <summary>Which days a schedule plays on (BK Audio Player's "Play on"; "Today only" is saved as a date).</summary>
public enum ScheduleRepeat { Daily, Date, Days }

/// <summary>What plays: songs chosen by hand, songs of a folder in turn, or nothing (the music stops).</summary>
public enum ScheduleSource { Songs, Folder, Stop }

/// <summary>How the scheduled songs come in on the player's sound card.</summary>
public enum ScheduleStart
{
    /// <summary>At its time: the playing song fades out and the scheduled songs play.</summary>
    Cut,
    /// <summary>When the playing song ends.</summary>
    AfterSong,
    /// <summary>Over the music, which goes quieter (as a jingle).</summary>
    Over
}

/// <summary>After the scheduled songs (BK Audio Player's): back to the interrupted song where it was, the next song, or stop.</summary>
public enum ScheduleAfter { Resume, Next, Stop }

/// <summary>One song of a schedule: a file, a playlist file, a folder (all its songs), or a YouTube link.</summary>
public sealed class ScheduleSong
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>A copy on this computer: where it was copied from (a network or USB drive). Null for any other song.</summary>
    public string? From { get; set; }

    [JsonIgnore] public string Title => Name.Length > 0 ? Name : ScheduledEvent.SongName(Path);

    public ScheduleSong Copy() => (ScheduleSong)MemberwiseClone();
}

/// <summary>One start time of a schedule, with its optional "until" (at or before the start = the next day, 23:00 – 01:00).</summary>
public sealed class ScheduleTime
{
    public TimeSpan At { get; set; }
    public TimeSpan? Until { get; set; }

    /// <summary>How long from the start to the "until" (null without one).</summary>
    [JsonIgnore]
    public TimeSpan? Length => Until is { } u ? (u > At ? u - At : u + TimeSpan.FromDays(1) - At) : null;

    /// <summary>"07:00", "07:00:30"; with "until": "19:00 – 19:30".</summary>
    [JsonIgnore] public string Text => Until is { } u ? $"{ScheduledEvent.Clock(At)} – {ScheduledEvent.Clock(u)}" : ScheduledEvent.Clock(At);

    /// <summary>The time in a key (always with seconds): "07:00:00".</summary>
    [JsonIgnore] public string Key => At.ToString(@"hh\:mm\:ss");

    public ScheduleTime Copy() => (ScheduleTime)MemberwiseClone();
}

/// <summary>A folder in turn: which of its songs have played in this round, the next songs, the last ones, lengths.</summary>
public sealed class ScheduleRot
{
    public List<string> Played { get; set; } = new();
    public List<string> Next { get; set; } = new();
    public List<string> Last { get; set; } = new();
    public int Round { get; set; } = 1;
    public int Total { get; set; }
    /// <summary>Songs longer than the time (with "minutes"): left out.</summary>
    public int Long { get; set; }
    public Dictionary<string, double> Len { get; set; } = new();

    public ScheduleRot Copy() => new()
    {
        Played = new(Played), Next = new(Next), Last = new(Last), Round = Round, Total = Total, Long = Long, Len = new(Len)
    };
}

/// <summary>
/// A schedule (BK Audio Player's Scheduler): songs — chosen by hand, or some songs of a folder in turn — played at one or more
/// times of day (each with an optional "until"), on every day, one date, or chosen days; on the player's sound card (the music
/// fades out, and after the songs goes back to the interrupted song, the next one, or stops) or on another card alongside the
/// music. Times can be skipped beforehand, and single songs of a time.
/// </summary>
public sealed class ScheduledEvent : INotifyPropertyChanged
{
    public const int PerRunMax = 20, MinutesMax = 600, FadeBeforeMax = 300, SongsMax = 200;

    private string _name = "";
    private bool _enabled = true;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get => _name; set => Set(ref _name, value ?? ""); }
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }

    // ---------------------------------------------------------------- what plays
    public ScheduleSource Source { get; set; } = ScheduleSource.Songs;
    public List<ScheduleSong> Songs { get; set; } = new();
    /// <summary>"Songs from a folder, in turn": the folder (with its subfolders).</summary>
    public string Folder { get; set; } = "";
    /// <summary>"count": <see cref="PerRun"/> songs each time; "time": as many whole songs as fit in <see cref="Minutes"/>.</summary>
    public string Limit { get; set; } = "count";
    public int PerRun { get; set; } = 2;
    public int Minutes { get; set; } = 10;
    /// <summary>"random" or "name" (1, 2, 3…, going on from where it stopped).</summary>
    public string Order { get; set; } = "random";
    public ScheduleRot? Rot { get; set; }

    // ---------------------------------------------------------------- when
    public List<ScheduleTime> Times { get; set; } = new();
    public ScheduleRepeat Repeat { get; set; } = ScheduleRepeat.Daily;
    public DayFlags Days { get; set; } = DayFlags.All;
    /// <summary>The date of a schedule that plays on one date ("Today only", "A date").</summary>
    public DateTime? Date { get; set; }

    // ---------------------------------------------------------------- where and how
    /// <summary>The sound card: null = the player's own output (the music fades out); else another card, alongside the music.</summary>
    public string? Card { get; set; }
    /// <summary>The other card's name, shown while it is not connected.</summary>
    public string CardName { get; set; } = "";
    /// <summary>On another card: its volume, 0–100.</summary>
    public int Volume { get; set; } = 80;
    public ScheduleStart Start { get; set; } = ScheduleStart.Cut;
    /// <summary>Seconds before its time the playing song starts to fade out, so the scheduled songs start exactly at the time (0: off).</summary>
    public int FadeBefore { get; set; }
    public ScheduleAfter After { get; set; } = ScheduleAfter.Resume;
    /// <summary>The scheduled songs become the new playlist (the playlist is cleared first).</summary>
    public bool Replace { get; set; }

    // ---------------------------------------------------------------- what happened (kept so a restart never plays a time twice)
    /// <summary>The times that have played (or passed while skipped): "yyyy-MM-dd hh:mm:ss", the last 20.</summary>
    public List<string> Fired { get; set; } = new();
    /// <summary>Times skipped beforehand: "yyyy-MM-dd hh:mm:ss".</summary>
    public List<string> Skips { get; set; } = new();
    /// <summary>Songs skipped beforehand, by time ("yyyy-MM-dd hh:mm:ss" → song paths; a folder's: paths in the folder).</summary>
    public Dictionary<string, List<string>> SongSkips { get; set; } = new();

    [JsonIgnore] public bool IsFolder => Source == ScheduleSource.Folder;
    [JsonIgnore] public bool OnMainCard => string.IsNullOrEmpty(Card);

    // ---------------------------------------------------------------- shown in the lists (worked out by the Scheduler; not saved)
    private string _whenText = "", _nextText = "", _whatText = "", _detailText = "";
    private bool _isExpanded, _isDone;
    [JsonIgnore] public string WhenText { get => _whenText; set => Set(ref _whenText, value); }
    [JsonIgnore] public string NextText { get => _nextText; set => Set(ref _nextText, value); }
    [JsonIgnore] public string WhatText { get => _whatText; set => Set(ref _whatText, value); }
    [JsonIgnore] public string DetailText { get => _detailText; set => Set(ref _detailText, value); }
    [JsonIgnore] public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }
    /// <summary>A schedule for one date that has passed.</summary>
    [JsonIgnore] public bool IsDone { get => _isDone; set => Set(ref _isDone, value); }

    // ---------------------------------------------------------------- 1.0's fields: read once, then moved into the fields above
    private TimeSpan? _oldTime, _oldUntil;
    private ScheduleAction? _oldAction;
    private string? _oldPath;
    private DateTime? _oldLastRun;

    [JsonPropertyName("Time"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TimeSpan? OldTime { get => null; set => _oldTime = value; }
    [JsonPropertyName("Until"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TimeSpan? OldUntil { get => null; set => _oldUntil = value; }
    [JsonPropertyName("Action"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ScheduleAction? OldAction { get => null; set => _oldAction = value; }
    [JsonPropertyName("Path"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OldPath { get => null; set => _oldPath = value; }
    [JsonPropertyName("LastRun"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? OldLastRun { get => null; set => _oldLastRun = value; }

    /// <summary>
    /// A timed event saved by 1.0 (one time, one file, an action) becomes a schedule: its time (and "until"), its file as its one song,
    /// and its action as how it comes in. Returns true when something was moved.
    /// </summary>
    public bool Migrate()
    {
        if (_oldTime is not { } time) return false;
        if (Times.Count == 0) Times.Add(new ScheduleTime { At = time, Until = _oldUntil });
        Repeat = Date.HasValue ? ScheduleRepeat.Date : Days == DayFlags.All ? ScheduleRepeat.Daily : ScheduleRepeat.Days;
        if (Repeat == ScheduleRepeat.Days && Days == DayFlags.None) Days = DayFlags.All;
        if (!string.IsNullOrWhiteSpace(_oldPath) && Songs.Count == 0)
            Songs.Add(new ScheduleSong { Path = _oldPath, Name = SongName(_oldPath) });
        switch (_oldAction ?? ScheduleAction.PlayTrack)
        {
            case ScheduleAction.PlayTrack: Start = ScheduleStart.Cut; After = ScheduleAfter.Next; break;
            case ScheduleAction.InsertNext: Start = ScheduleStart.AfterSong; After = ScheduleAfter.Next; break;
            case ScheduleAction.StartPlaylist: Start = ScheduleStart.Cut; Replace = true; break;
            case ScheduleAction.OverlayCart: Start = ScheduleStart.Over; break;
            case ScheduleAction.StopPlayback: Source = ScheduleSource.Stop; Songs.Clear(); break;
        }
        if (_oldLastRun is { } last && last.TimeOfDay >= time - TimeSpan.FromMinutes(1))
            Fired.Add(Key(last.Date, time));
        if (string.IsNullOrWhiteSpace(Name)) Name = Songs.Count > 0 ? Songs[0].Title : "Schedule";
        _oldTime = _oldUntil = null;
        _oldAction = null;
        _oldPath = null;
        _oldLastRun = null;
        return true;
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>The key of one time on one day: "yyyy-MM-dd hh:mm:ss".</summary>
    public static string Key(DateTime day, TimeSpan at) => $"{day:yyyy-MM-dd} {at:hh\\:mm\\:ss}";

    /// <summary>"07:00", or "07:00:30" when it has seconds.</summary>
    public static string Clock(TimeSpan t)
    {
        t = TimeSpan.FromSeconds(Math.Floor(((t.TotalSeconds % 86400) + 86400) % 86400));
        return t.Seconds == 0 ? t.ToString(@"hh\:mm") : t.ToString(@"hh\:mm\:ss");
    }

    /// <summary>A song's name from its path or link (the file name without its extension).</summary>
    public static string SongName(string? path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        if (path.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return path;
        var p = path.Replace('\\', '/').TrimEnd('/');
        var name = p[(p.LastIndexOf('/') + 1)..];
        int dot = name.LastIndexOf('.');
        bool known = TrackInfo.IsAudioFile(name) || name.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase)
                     || name.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".pls", StringComparison.OrdinalIgnoreCase);
        return dot > 0 && known ? name[..dot] : name;
    }

    /// <summary>Monday = bit 0.</summary>
    public static DayFlags DayOf(DateTime day) => (DayFlags)(1 << (((int)day.DayOfWeek + 6) % 7));

    /// <summary>Does this schedule play on <paramref name="day"/>?</summary>
    public bool PlaysOn(DateTime day) => Repeat switch
    {
        ScheduleRepeat.Daily => true,
        ScheduleRepeat.Date => Date?.Date == day.Date,
        _ => (Days & DayOf(day)) != 0
    };

    /// <summary>A deep copy, for the editor (the schedule itself changes only when it is saved).</summary>
    public ScheduledEvent Clone()
    {
        var c = (ScheduledEvent)MemberwiseClone();
        c.PropertyChanged = null;
        c.Songs = Songs.Select(s => s.Copy()).ToList();
        c.Times = Times.Select(t => t.Copy()).ToList();
        c.Rot = Rot?.Copy();
        c.Fired = new(Fired);
        c.Skips = new(Skips);
        c.SongSkips = SongSkips.ToDictionary(kv => kv.Key, kv => new List<string>(kv.Value));
        return c;
    }

    /// <summary>Takes the settings of <paramref name="from"/> (what the editor saved); what has happened stays.</summary>
    public void TakeSettings(ScheduledEvent from)
    {
        bool sameFolder = from.Source == ScheduleSource.Folder && Source == ScheduleSource.Folder
                          && string.Equals(Folder, from.Folder, StringComparison.OrdinalIgnoreCase);
        bool sameRule = sameFolder && Order == from.Order && Limit == from.Limit && PerRun == from.PerRun && Minutes == from.Minutes;
        Name = from.Name;
        Enabled = from.Enabled;
        Source = from.Source;
        Songs = from.Songs.Select(s => s.Copy()).ToList();
        Folder = from.Folder;
        Limit = from.Limit;
        PerRun = from.PerRun;
        Minutes = from.Minutes;
        Order = from.Order;
        // the same folder: its round goes on (another order or number: the next songs are chosen again)
        if (!sameFolder) Rot = null;
        else if (!sameRule && Rot != null) Rot.Next = new();
        Times = from.Times.Select(t => t.Copy()).ToList();
        Repeat = from.Repeat;
        Days = from.Days;
        Date = from.Date;
        Card = from.Card;
        CardName = from.CardName;
        Volume = from.Volume;
        Start = from.Start;
        FadeBefore = from.FadeBefore;
        After = from.After;
        Replace = from.Replace;
    }

    /// <summary>Keeps the values in range (what the editor and old files can hold).</summary>
    public void Clean()
    {
        PerRun = Math.Clamp(PerRun, 1, PerRunMax);
        Minutes = Math.Clamp(Minutes, 1, MinutesMax);
        Volume = Math.Clamp(Volume, 0, 100);
        FadeBefore = Math.Clamp(FadeBefore, 0, FadeBeforeMax);
        if (Limit != "time") Limit = "count";
        if (Order != "name") Order = "random";
        Times = Times.GroupBy(t => t.Key).Select(g => g.First()).OrderBy(t => t.At).ToList();
        if (Songs.Count > SongsMax) Songs = Songs.Take(SongsMax).ToList();
        if (Repeat == ScheduleRepeat.Days && Days == DayFlags.None) Days = DayFlags.All;
        if (Repeat == ScheduleRepeat.Date && Date == null) Repeat = ScheduleRepeat.Daily;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public void OnChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnChanged(name!);
    }
}
