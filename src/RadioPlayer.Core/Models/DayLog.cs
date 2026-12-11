namespace RadioPlayer.Core.Models;

/// <summary>One planned track in a day's final log.</summary>
public sealed class LogEntry
{
    public int Seq { get; set; }
    public DateTime PlannedStart { get; set; }
    public int Hour { get; set; }
    public string Path { get; set; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public TrackKind Kind { get; set; }
    public int CategoryId { get; set; }
    public string Category { get; set; } = "";
    public double DurationSeconds { get; set; }
    public string ClockName { get; set; } = "";
    /// <summary>A rule had to be relaxed to find this track (see the problems log).</summary>
    public bool Relaxed { get; set; }

    public DateTime PlannedEnd => PlannedStart.AddSeconds(DurationSeconds);
    public string DisplayName => string.IsNullOrWhiteSpace(Artist) ? Title : $"{Artist} - {Title}";
}

/// <summary>The compiled programming of one day: every track in order with its planned start time.</summary>
public sealed class DayLog
{
    public DateTime Date { get; set; }
    public DateTime CreatedAt { get; set; }
    public List<LogEntry> Entries { get; set; } = new();
    /// <summary>What the scheduler did, hour by hour.</summary>
    public List<string> Creation { get; set; } = new();
    /// <summary>Things you should look at: empty hours, relaxed rules, tracks that were hard to place.</summary>
    public List<string> Problems { get; set; } = new();

    public TimeSpan TotalDuration => TimeSpan.FromSeconds(Entries.Sum(e => e.DurationSeconds));
}
