namespace RadioPlayer.Core.Remote;

/// <summary>One entry of the on-air playlist, as the phone sees it.</summary>
/// <param name="Id">Stable number of the entry (it survives reordering). 0 = none.</param>
/// <param name="Start">Estimated start time of an upcoming entry, null when unknown / already played.</param>
public sealed record RemoteQueueItem(
    int Id, string Title, string Artist, string Album, double Duration,
    bool IsCurrent, bool IsPlayed, bool IsMissing, DateTime? Start = null)
{
    public string Display => string.IsNullOrWhiteSpace(Artist) ? Title : $"{Artist} - {Title}";
}

/// <summary>The playlist at one moment. <see cref="Version"/> changes whenever the list or the on-air entry changes.</summary>
public sealed record RemoteQueue(int Version, int CurrentIndex, int CurrentId, IReadOnlyList<RemoteQueueItem> Items);

/// <summary>A track of the music library. <see cref="Id"/> is what <see cref="IRemoteHost.EnqueueLibraryTrack"/> takes.</summary>
public sealed record RemoteLibraryTrack(
    string Id, string Title, string Artist, string Album, string Genre, string Category, string Kind, double Duration, bool Enabled)
{
    public string Display => string.IsNullOrWhiteSpace(Artist) ? Title : $"{Artist} - {Title}";
}

/// <summary>What <c>/api/status</c> and the live <c>state</c> events are built from.</summary>
public sealed record RemoteStatus
{
    /// <summary>"playing", "paused" or "stopped".</summary>
    public string State { get; init; } = "stopped";
    /// <summary>The track on air (empty when stopped).</summary>
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    /// <summary>Seconds.</summary>
    public double Position { get; init; }
    /// <summary>Seconds (0 = unknown).</summary>
    public double Duration { get; init; }
    /// <summary>0-100.</summary>
    public int Volume { get; init; }
    /// <summary>The volume is locked with the operator PIN: the remote cannot change it.</summary>
    public bool VolumeLocked { get; init; }
    /// <summary>The playlist starts again when it reaches its end.</summary>
    public bool Loop { get; init; }
    public bool AutoMode { get; init; }
    /// <summary>One line about what auto mode is doing (empty when it is off).</summary>
    public string AutoStatus { get; init; } = "";
    /// <summary>Number of entries in the playlist (played ones included).</summary>
    public int QueueCount { get; init; }
    /// <summary>Same value as <see cref="RemoteQueue.Version"/>: the phone reloads the list when it changes.</summary>
    public int QueueVersion { get; init; }
    /// <summary>Index of the on-air entry in the playlist, -1 when none.</summary>
    public int CurrentIndex { get; init; } = -1;
    public int CurrentId { get; init; }
    /// <summary>The next few entries that will play (at most 5).</summary>
    public IReadOnlyList<RemoteQueueItem> Next { get; init; } = Array.Empty<RemoteQueueItem>();
}

/// <summary>
/// Everything the remote needs from the player. <see cref="RemoteServer"/> calls it from web-server threads, so an
/// implementation has to be thread-safe; <see cref="PlayerRemoteHost"/> does that by hopping onto the UI thread.
/// </summary>
public interface IRemoteHost
{
    /// <summary>The user's station name (just that, e.g. "Brahmakumaris"). The page title is "Radio Station Console (name)".</summary>
    string StationName { get; }

    // ---- transport
    void Play();
    void Pause();
    /// <summary>Pause when playing, otherwise play / resume.</summary>
    void Toggle();
    void Next();
    void Previous();
    /// <summary>Stop at once (short fade).</summary>
    void Stop();
    /// <summary>Fade the current track out, then stop.</summary>
    void Fade();
    /// <summary>0-100.</summary>
    int Volume { get; set; }
    /// <summary>The volume is locked on the player: <see cref="Volume"/> cannot be changed from here.</summary>
    bool VolumeLocked => false;
    void Seek(double seconds);
    /// <summary>Play the entry at this 0-based position of the playlist. False when there is none.</summary>
    bool Jump(int index);
    /// <summary>Re-order the not yet played entries randomly.</summary>
    void Shuffle();
    /// <summary>The playlist starts again when it reaches its end.</summary>
    bool Loop { get; set; }

    // ---- queue (entries are addressed by <see cref="RemoteQueueItem.Id"/>)
    RemoteQueue GetQueue();
    bool PlayEntry(int id);
    /// <summary>Move the entry so that it plays right after the one on air.</summary>
    bool PlayEntryNext(int id);
    bool RemoveEntry(int id);
    /// <summary>to = "up", "down", "top" (first upcoming slot) or "bottom".</summary>
    bool MoveEntry(int id, string to);
    /// <summary>Remove everything except the track on air.</summary>
    void ClearQueue();

    // ---- library
    /// <summary>Tracks whose title, artist, album or genre contain every word of <paramref name="text"/> (nothing for blank text).</summary>
    IReadOnlyList<RemoteLibraryTrack> LibrarySearch(string text, int limit);
    /// <summary>Add a library track at the end of the playlist, or right after the one on air. Returns the new entry's id, -1 when the track is not in the library.</summary>
    int EnqueueLibraryTrack(string trackId, bool playNext);

    // ---- auto mode
    bool AutoMode { get; set; }

    // ---- YouTube (BK Audio Player's phone YouTube pane)

    /// <summary>
    /// YouTube links pasted on the phone (videos, Shorts, playlists, a channel's live page): <paramref name="mode"/> play | download,
    /// <paramref name="where"/> end | next. The links are read in the background; the answer says what is happening, and how it went comes
    /// later as a <see cref="Message"/>. Not every player has YouTube: the default says so.
    /// </summary>
    (bool Ok, string Message) AddYouTube(string text, string mode, string where) => (false, "YouTube is not available from the remote on this player");

    // ---- state
    RemoteStatus GetStatus();

    /// <summary>Something changed that the phones should see now (otherwise they are updated every second).</summary>
    event Action? Changed;
    /// <summary>A message for the operator ("Auto mode on", "Cannot play ..."): shown as a toast on every connected phone.</summary>
    event Action<string>? Message;
}
