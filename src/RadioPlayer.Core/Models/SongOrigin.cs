namespace RadioPlayer.Core.Models;

public enum OriginKind { None, Clock, Schedule, Folder, Ads }

/// <summary>What a song plays for, in a few words for the playlist and the Timeline: "Clock: Hindi Fillers", "Schedule: News", "Folder: Bhajans".</summary>
public sealed record SongOrigin(OriginKind Kind, string Words)
{
    /// <summary>A song that was simply added to the playlist.</summary>
    public static readonly SongOrigin None = new(OriginKind.None, "");

    /// <summary>A song of the auto program ("" when its day log names no clock).</summary>
    public static SongOrigin OfClock(string? clock)
        => new(OriginKind.Clock, string.IsNullOrWhiteSpace(clock) ? "AUTO" : clock == ProgramData.DefaultClockName ? clock : $"Clock: {clock.Trim()}");

    public static SongOrigin OfSchedule(string? name)
        => new(OriginKind.Schedule, string.IsNullOrWhiteSpace(name) || name.Trim() == "Schedule" ? "Schedule" : $"Schedule: {name.Trim()}");

    /// <summary>"Ads: break 10:30".</summary>
    public static SongOrigin OfAds(string name) => new(OriginKind.Ads, $"Ads: {name}");

    public static SongOrigin Of(PlaylistItem item)
        => item.IsAd ? OfAds(item.Sched!.Event.Name)
         : item.Sched is { } s ? OfSchedule(s.Event.Name)
         : item.FromFolder is { } f ? new(OriginKind.Folder, $"{(f.IsCategory ? "Category" : "Folder")}: {f.Title}")
         : item.AutoClock is { } clock ? OfClock(clock)
         : None;
}
