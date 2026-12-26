namespace RadioPlayer.Core.Models;

/// <summary>
/// A song in the playlist that a schedule put in: which schedule, which time, which run of scheduled songs; and, for the schedule
/// log, when it started playing and how far it got.
/// </summary>
public sealed class ScheduleMark
{
    public required int RunId { get; init; }
    public required ScheduledEvent Event { get; init; }
    /// <summary>"07:00" — the time it plays for.</summary>
    public required string Label { get; init; }
    /// <summary>A folder's song: its path in the folder ("" for a chosen song).</summary>
    public string Rel { get; init; } = "";
    /// <summary>A folder's song that was counted as played (not for "Play now").</summary>
    public bool Counted { get; init; }
    public string Name => string.IsNullOrWhiteSpace(Event.Name) ? "Schedule" : Event.Name;
    /// <summary>It belongs to an ad break (null: a schedule's song).</summary>
    public AdMark? Ad { get; init; }

    /// <summary>When it was put in the playlist.</summary>
    public DateTime Since { get; } = DateTime.Now;

    public DateTime? From { get; set; }
    public double Position { get; set; }
    public double Duration { get; set; }
    /// <summary>It ran to its end by itself (nobody stopped it or went on to the next).</summary>
    public bool RanOut { get; set; }
    /// <summary>Its outcome has been written to the schedule log.</summary>
    public bool Reported { get; set; }
}
