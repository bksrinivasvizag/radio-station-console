namespace RadioPlayer.Core.Models;

/// <summary>One play of one ad: at a planned time, made up later for a missed one, or by hand (<see cref="Planned"/> is null).</summary>
public sealed class AdSlot
{
    public required Ad Ad { get; init; }
    public DateTime? Planned { get; init; }
    public bool MadeUp { get; init; }
    /// <summary>Skipped beforehand: it is not played, and not made up.</summary>
    public bool Skipped { get; init; }
    /// <summary>The sound file it plays (known when its time has come).</summary>
    public string File { get; set; } = "";
    /// <summary>That sound, with its start, end and volume.</summary>
    public AdFile? Sound { get; set; }
}

/// <summary>The ads of one time: they make one break by themselves.</summary>
public sealed class AdBreak
{
    public required DateTime At { get; init; }
    public required IReadOnlyList<AdSlot> Slots { get; init; }
    /// <summary>"Play now": plays as soon as it can, and is not one of the planned times.</summary>
    public bool ByHand { get; init; }
    /// <summary>How long it is, with the sounds that open and close it.</summary>
    public double Seconds { get; init; }

    public string Label => At.ToString("HH:mm");
    public string Name => ByHand ? "played by hand" : $"break {Label}";
    public int Count => Slots.Count(s => !s.Skipped);
    public bool Skipped => Slots.All(s => s.Skipped);
}

/// <summary>Where a scheduled sound of an ad break belongs: an ad, or a sound that opens or closes the break.</summary>
public sealed record AdMark(AdSlot? Slot, bool Closes);
