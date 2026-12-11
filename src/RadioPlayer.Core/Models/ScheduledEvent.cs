using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace RadioPlayer.Core.Models;

public enum ScheduleAction
{
    /// <summary>Crossfade into this track right now.</summary>
    PlayTrack,
    /// <summary>Queue this track (or folder / M3U) to play right after the current track.</summary>
    InsertNext,
    /// <summary>Replace the playlist with this M3U (or folder) and start it.</summary>
    StartPlaylist,
    /// <summary>Play a jingle / ad over the running playlist (ducking the music).</summary>
    OverlayCart,
    /// <summary>Stop playback.</summary>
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

public sealed class ScheduledEvent : INotifyPropertyChanged
{
    private string _name = "New event";
    private bool _enabled = true;
    private TimeSpan _time = TimeSpan.FromHours(12);
    private DayFlags _days = DayFlags.All;
    private DateTime? _date;
    private ScheduleAction _action = ScheduleAction.PlayTrack;
    private string _path = "";
    private DateTime? _lastRun;
    private TimeSpan? _until;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get => _name; set => Set(ref _name, value); }
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
    public TimeSpan Time { get => _time; set { Set(ref _time, value); OnChanged(nameof(When)); } }
    public DayFlags Days { get => _days; set { Set(ref _days, value); OnChanged(nameof(When)); } }
    /// <summary>One-off date. When set, <see cref="Days"/> is ignored.</summary>
    public DateTime? Date { get => _date; set { Set(ref _date, value); OnChanged(nameof(When)); } }
    public ScheduleAction Action { get => _action; set { Set(ref _action, value); OnChanged(nameof(ActionText)); } }

    [JsonIgnore]
    public string ActionText => Action switch
    {
        ScheduleAction.PlayTrack => "Play now",
        ScheduleAction.InsertNext => "Play next",
        ScheduleAction.StartPlaylist => "Start playlist",
        ScheduleAction.OverlayCart => "Jingle over music",
        ScheduleAction.StopPlayback => "Stop",
        _ => Action.ToString()
    };
    public string Path { get => _path; set => Set(ref _path, value); }
    public DateTime? LastRun { get => _lastRun; set => Set(ref _lastRun, value); }

    /// <summary>"Until" (BK Audio Player's): at this time the scheduled song stops and the playlist goes on. Needed for a YouTube live
    /// (a live stream never ends by itself). At or before <see cref="Time"/> = the next day (23:00 – 01:00). Null = it plays to its end.</summary>
    public TimeSpan? Until { get => _until; set { Set(ref _until, value); OnChanged(nameof(When)); } }

    /// <summary>How long from its time to its "until" (null without one).</summary>
    [JsonIgnore]
    public TimeSpan? Window => Until is { } u ? (u > Time ? u - Time : u + TimeSpan.FromDays(1) - Time) : null;

    [JsonIgnore]
    public string When
    {
        get
        {
            string t = Time.ToString(@"hh\:mm\:ss") + (Until is { } u ? "–" + u.ToString(@"hh\:mm") : "");
            if (Date.HasValue) return $"{Date.Value:yyyy-MM-dd} {t}";
            if (Days == DayFlags.All) return $"Daily {t}";
            if (Days == DayFlags.Weekdays) return $"Mon–Fri {t}";
            var names = Enum.GetValues<DayFlags>()
                .Where(d => d is >= DayFlags.Monday and <= DayFlags.Sunday && Days.HasFlag(d))
                .Select(d => d.ToString()[..3]);
            return $"{string.Join(",", names)} {t}";
        }
    }

    public bool IsDueOn(DateTime now)
    {
        if (!Enabled) return false;
        if (Date.HasValue)
        {
            if (Date.Value.Date != now.Date) return false;
        }
        else
        {
            var flag = (DayFlags)(1 << (((int)now.DayOfWeek + 6) % 7)); // Monday = bit 0
            if (!Days.HasFlag(flag)) return false;
        }
        var late = now.TimeOfDay - Time;
        // with an "until", a start that was missed (the player started later) still happens, up to 30 seconds before the end
        var grace = Window is { } w && w > TimeSpan.FromSeconds(90) ? w - TimeSpan.FromSeconds(30) : TimeSpan.FromSeconds(60);
        if (late < TimeSpan.Zero || late > grace) return false;
        return LastRun?.Date != now.Date;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnChanged(name!);
    }
}
