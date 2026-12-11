using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.YouTube;

namespace RadioPlayer.Core.Services;

/// <summary>Carries out a scheduled event against the playlist and engine.</summary>
public sealed class ScheduleRunner
{
    private readonly PlaylistController _playlist;
    private readonly PlayerEngine _engine;

    public event Action<string>? Message;

    /// <summary>
    /// Turns a YouTube video link into what is played: the downloaded sound file (a video), or the link itself (a live stream, played from
    /// the internet). Set by the front end, which has the YouTube tools; null = YouTube links are played as live streams.
    /// </summary>
    public Func<string, Task<string>>? PrepareYouTube { get; set; }

    public ScheduleRunner(PlaylistController playlist, PlayerEngine engine)
    {
        _playlist = playlist;
        _engine = engine;
    }

    public async void Run(ScheduledEvent ev)
    {
        try
        {
            var now = DateTime.Now;
            string path = ev.Path;
            // a YouTube video: its sound is downloaded first (a live stream stays a link); a channel's live page plays what is live then
            if (YouTubeUrl.TryParse(path, out var yt) && yt.VideoId != null && PrepareYouTube != null) path = await PrepareYouTube(path);
            // with "until": it stops at that time (the start may have been late: the end stays where it was)
            DateTime? end = null;
            if (ev.Window is { } w)
            {
                var start = now.Date + ev.Time;
                if (start > now) start = start.AddDays(-1);
                end = start + w;
                if (AudioBackend.IsStream(path)) LiveStreamReader.KeepTrying(path, end.Value);
            }
            switch (ev.Action)
            {
                case ScheduleAction.PlayTrack:
                {
                    var added = await _playlist.InsertAfterCurrentAsync(new[] { path }, $"Scheduler · {ev.Name}");
                    if (added.Count > 0) _playlist.PlayItem(added[0]);
                    if (end != null && added.Count > 0) _ = EndAtAsync(added, end.Value, ev.Name);
                    break;
                }
                case ScheduleAction.InsertNext:
                {
                    var added = await _playlist.InsertAfterCurrentAsync(new[] { path }, $"Scheduler · {ev.Name}");
                    if (end != null && added.Count > 0) _ = EndAtAsync(added, end.Value, ev.Name);
                    break;
                }
                case ScheduleAction.StartPlaylist:
                {
                    _playlist.Stop();
                    _playlist.Clear();
                    await _playlist.AddAsync(new[] { path }, source: $"Scheduler · {ev.Name}");
                    _playlist.Play();
                    break;
                }
                case ScheduleAction.OverlayCart:
                    _engine.PlayCart(path);
                    break;
                case ScheduleAction.StopPlayback:
                    _playlist.Stop();
                    break;
            }
            Message?.Invoke($"Scheduler ran \"{ev.Name}\"");
        }
        catch (Exception ex)
        {
            Message?.Invoke($"Scheduler event \"{ev.Name}\" failed: {ex.Message}");
        }
    }

    /// <summary>At its "until": the scheduled song stops (the playlist goes on with the next one); not played yet = taken out.</summary>
    private async Task EndAtAsync(IReadOnlyList<PlaylistItem> items, DateTime end, string name)
    {
        var wait = end - DateTime.Now;
        if (wait > TimeSpan.Zero) await Task.Delay(wait);          // (back on the player's thread: no ConfigureAwait)
        bool stopped = false;
        foreach (var item in items)
        {
            if (_engine.Current?.Tag == item) { _playlist.Next(); stopped = true; }
            else if (!item.IsPlayed && _playlist.Items.Contains(item)) _playlist.Items.Remove(item);
        }
        if (stopped) Message?.Invoke($"Schedule “{name}” ended at {end:HH:mm}");
    }
}
