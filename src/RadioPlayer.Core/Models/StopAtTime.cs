namespace RadioPlayer.Core.Models;

/// <summary>A time of day the music fades out and stops ("Stop at…" in the player).</summary>
public sealed class StopAtTime
{
    public string Id { get; set; } = "sa" + Guid.NewGuid().ToString("N")[..10];
    /// <summary>The time of day, "HH:mm".</summary>
    public string Time { get; set; } = "22:00";
    /// <summary>True: the music plays until the time, then fades out. False: the fade starts before it, so nothing plays at the time.</summary>
    public bool FadeStartsAtTime { get; set; }
    /// <summary>How long the fade-out takes, 1 to 300 seconds.</summary>
    public int FadeSeconds { get; set; } = 10;
    /// <summary>Every day until it is taken out; otherwise once, then it leaves the list.</summary>
    public bool Daily { get; set; }
    /// <summary>For a "once" time: the moment it stops the music at.</summary>
    public DateTime? At { get; set; }
}
