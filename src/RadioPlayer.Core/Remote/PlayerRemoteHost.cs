using System.Collections.Specialized;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer.Core.Remote;

/// <summary>
/// <see cref="IRemoteHost"/> on top of the real player: <see cref="PlaylistController"/>, <see cref="PlayerEngine"/>,
/// <see cref="LibraryService"/> and <see cref="AutoProgramRunner"/>. Those are UI-thread objects, so every call is posted
/// to the <see cref="SynchronizationContext"/> given here (the UI's) and waited for (at most <see cref="UiTimeout"/>).
/// Never call the members of this class from the UI thread itself while waiting for the web server (use the player directly).
/// </summary>
public sealed class PlayerRemoteHost : IRemoteHost, IDisposable
{
    private readonly PlaylistController _playlist;
    private readonly PlayerEngine _engine;
    private readonly LibraryService _library;
    private readonly AutoProgramRunner _auto;
    private readonly AppSettings _settings;
    private readonly SynchronizationContext? _ui;
    private readonly ConditionalWeakTable<PlaylistItem, object> _ids = new();
    private int _nextId;
    private int _queueVersion;

    /// <param name="ui">The UI thread's context (<c>SynchronizationContext.Current</c> captured at startup); null runs calls on the calling thread.</param>
    public PlayerRemoteHost(PlaylistController playlist, PlayerEngine engine, LibraryService library, AutoProgramRunner auto,
                            AppSettings settings, SynchronizationContext? ui)
    {
        _playlist = playlist;
        _engine = engine;
        _library = library;
        _auto = auto;
        _settings = settings;
        _ui = ui;
        _playlist.NowPlayingChanged += OnNowPlaying;
        _playlist.Idle += OnPlaylistChanged;
        _playlist.Error += OnMessage;
        _playlist.Items.CollectionChanged += OnItemsChanged;
        _auto.Message += OnMessage;
    }

    /// <summary>How long a call waits for the UI thread before it fails.</summary>
    public TimeSpan UiTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Stop and Fade from the phone switch auto mode off, like the Stop button on the PC does (otherwise auto mode would start the next track).</summary>
    public bool StopDisablesAuto { get; set; } = true;

    // The remote changed something the PC's own controls show: let them follow (all raised on the UI thread).
    public event Action<int>? VolumeChanged;
    public event Action<bool>? LoopChanged;
    public event Action<bool>? AutoModeChanged;

    public event Action? Changed;
    public event Action<string>? Message;

    public string StationName => (_settings.StationName ?? "").Trim();

    public void Dispose()
    {
        _playlist.NowPlayingChanged -= OnNowPlaying;
        _playlist.Idle -= OnPlaylistChanged;
        _playlist.Error -= OnMessage;
        _playlist.Items.CollectionChanged -= OnItemsChanged;
        _auto.Message -= OnMessage;
    }

    // ------------------------------------------------------------------ player events (UI thread)

    private void OnNowPlaying(PlaylistItem _) => OnPlaylistChanged();

    private void OnPlaylistChanged()
    {
        Interlocked.Increment(ref _queueVersion);
        Changed?.Invoke();
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnPlaylistChanged();

    private void OnMessage(string text) => Message?.Invoke(text);

    /// <summary>A message for every connected phone (a toast): how a YouTube add went, for example.</summary>
    public void Say(string text) => Message?.Invoke(text);

    /// <summary>The player's YouTube (set by the front end, which has the tools): (text, mode, where) → the first answer. Runs on the UI thread.</summary>
    public Func<string, string, string, (bool Ok, string Message)>? YouTube { get; set; }

    public (bool Ok, string Message) AddYouTube(string text, string mode, string where)
        => YouTube is { } yt ? Ui(() => yt(text, mode, where)) : (false, "YouTube is not available from the remote on this player");

    // ------------------------------------------------------------------ marshalling

    private T Ui<T>(Func<T> work)
    {
        var ui = _ui;
        if (ui == null) return work();
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        ui.Post(_ =>
        {
            try { done.SetResult(work()); }
            catch (Exception ex) { done.SetException(ex); }
        }, null);
        try
        {
            if (!done.Task.Wait(UiTimeout)) throw new TimeoutException("The player did not answer in time.");
            return done.Task.Result;
        }
        catch (AggregateException ae) when (ae.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(ae.InnerException).Throw();
            throw;
        }
    }

    private void Ui(Action work) => Ui<object?>(() => { work(); return null; });

    // ------------------------------------------------------------------ transport

    public void Play() => Ui(() => _playlist.Play());

    public void Pause() => Ui(() => _playlist.Pause());

    public void Toggle() => Ui(() =>
    {
        if (_engine.IsPlaying) _playlist.Pause();
        else _playlist.Play();
    });

    public void Next() => Ui(() => _playlist.Next());

    public void Previous() => Ui(() => _playlist.Previous());

    public void Stop() => Ui(() =>
    {
        _playlist.Stop();
        SwitchAutoOffForStop();
    });

    public void Fade() => Ui(() =>
    {
        _playlist.FadeOutAndStop(Math.Clamp(_engine.CrossfadeSeconds, 1.0, 10.0));     // (also ends a silence between songs)
        SwitchAutoOffForStop();
    });

    private void SwitchAutoOffForStop()
    {
        if (!StopDisablesAuto || !_auto.Enabled) return;
        _auto.Disable();
        AutoModeChanged?.Invoke(false);
    }

    public int Volume
    {
        get => Ui(() => (int)Math.Round(Math.Min(1f, _engine.MasterVolume) * 100));
        set => Ui(() =>
        {
            if (OperatorLock.IsVolumeLocked(_settings)) return;     // (the padlock beside the speaker)
            int v = Math.Clamp(value, 0, 100);
            _engine.MasterVolume = v / 100f;
            _settings.MasterVolume = v / 100.0;
            VolumeChanged?.Invoke(v);
        });
    }

    public bool VolumeLocked => Ui(() => OperatorLock.IsVolumeLocked(_settings));

    public void Seek(double seconds) => Ui(() =>
    {
        var cur = _engine.Current;
        if (cur == null) return;
        _engine.Seek(TimeSpan.FromSeconds(Math.Clamp(seconds, 0, Math.Max(0, cur.PlayLength.TotalSeconds))));
    });

    public bool Jump(int index) => Ui(() =>
    {
        if (index < 0 || index >= _playlist.Items.Count) return false;
        _playlist.PlayItem(_playlist.Items[index]);
        return true;
    });

    public void Shuffle() => Ui(() => _playlist.Shuffle());

    public bool Loop
    {
        get => Ui(() => _settings.RepeatPlaylist);
        set => Ui(() =>
        {
            _settings.RepeatPlaylist = value;
            LoopChanged?.Invoke(value);
        });
    }

    // ------------------------------------------------------------------ queue

    private int IdOf(PlaylistItem item) => (int)_ids.GetValue(item, _ => Interlocked.Increment(ref _nextId));

    private PlaylistItem? Find(int id)
    {
        foreach (var item in _playlist.Items)
            if (_ids.TryGetValue(item, out var v) && (int)v == id) return item;
        return null;
    }

    /// <summary>The entry on air: the engine's current track is the authority (the controller's own field follows a moment later).</summary>
    private PlaylistItem? OnAir() => (_engine.Current?.Tag as PlaylistItem) ?? _playlist.CurrentItem;

    private RemoteQueueItem ToQueueItem(PlaylistItem it, PlaylistItem? onAir) => new(
        IdOf(it), it.Title, it.Artist, it.Album, it.Duration.TotalSeconds,
        IsCurrent: it == onAir, IsPlayed: it.IsPlayed && it != onAir, IsMissing: it.IsMissing,
        Start: it.IsPlayed && it != onAir ? null : it.EstimatedStart);

    public RemoteQueue GetQueue() => Ui(() =>
    {
        var onAir = OnAir();
        var items = _playlist.Items.Select(i => ToQueueItem(i, onAir)).ToList();
        int index = onAir == null ? -1 : _playlist.Items.IndexOf(onAir);
        return new RemoteQueue(_queueVersion, index, index >= 0 ? IdOf(onAir!) : 0, items);
    });

    public bool PlayEntry(int id) => Ui(() =>
    {
        var item = Find(id);
        if (item == null) return false;
        _playlist.PlayItem(item);
        return true;
    });

    public bool PlayEntryNext(int id) => Ui(() =>
    {
        var item = Find(id);
        return item != null && item != OnAir() && MoveAfterOnAir(item);
    });

    public bool RemoveEntry(int id) => Ui(() =>
    {
        var item = Find(id);
        if (item == null || item == OnAir()) return false;
        _playlist.Remove(new[] { item });
        return true;
    });

    public bool MoveEntry(int id, string to) => Ui(() =>
    {
        var item = Find(id);
        var onAir = OnAir();
        if (item == null || item == onAir || item.IsPlayed) return false;

        var items = _playlist.Items;
        int from = items.IndexOf(item);
        int cur = onAir == null ? -1 : items.IndexOf(onAir);
        // An entry stays on its side of the track on air: the upcoming ones below it, the ones skipped over above it.
        int lo, hi;
        if (cur >= 0 && from < cur) { lo = 0; hi = cur - 1; }
        else
        {
            lo = cur >= 0 ? cur + 1 : Math.Max(0, FirstUnplayedIndex(items));
            hi = items.Count - 1;
        }
        string dir = (to ?? "").ToLowerInvariant();
        if (dir is not ("up" or "down" or "top" or "bottom")) return false;
        int target = dir switch { "up" => from - 1, "down" => from + 1, "top" => lo, _ => hi };
        target = Math.Clamp(target, lo, Math.Max(lo, hi));
        if (target != from) _playlist.Move(from, target);
        return true;
    });

    public void ClearQueue() => Ui(() =>
    {
        var keep = OnAir();
        var drop = _playlist.Items.Where(i => i != keep).ToList();
        if (drop.Count > 0) _playlist.Remove(drop);
    });

    private static int FirstUnplayedIndex(IList<PlaylistItem> items)
    {
        for (int i = 0; i < items.Count; i++)
            if (!items[i].IsPlayed && !items[i].IsMissing) return i;
        return -1;
    }

    /// <summary>Put an entry right behind the track on air (or in front of the first unplayed entry when nothing is on air).</summary>
    private bool MoveAfterOnAir(PlaylistItem item)
    {
        var items = _playlist.Items;
        int from = items.IndexOf(item);
        if (from < 0) return false;
        var others = items.Where(i => i != item).ToList();
        var onAir = OnAir();
        int at = onAir == null ? -1 : others.IndexOf(onAir);
        int to;
        if (at >= 0) to = at + 1;
        else
        {
            int first = FirstUnplayedIndex(others);
            to = first >= 0 ? first : others.Count;
        }
        if (to != from) _playlist.Move(from, Math.Min(to, items.Count - 1));
        return true;
    }

    // ------------------------------------------------------------------ library

    public IReadOnlyList<RemoteLibraryTrack> LibrarySearch(string text, int limit)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<RemoteLibraryTrack>();
        // the library opens its own database connection per call: no need for the UI thread
        return _library.Search(new LibraryQuery { Text = text, Limit = Math.Clamp(limit, 1, 500) })
            .Select(t => new RemoteLibraryTrack(t.Path, t.Title, t.Artist, t.Album, t.Genre, t.CategoryName,
                                                t.Kind.ToString().ToLowerInvariant(), t.Duration.TotalSeconds, t.Enabled))
            .ToList();
    }

    public int EnqueueLibraryTrack(string trackId, bool playNext)
    {
        if (string.IsNullOrWhiteSpace(trackId)) return -1;
        var track = _library.Get(trackId);             // only what is in the library can be queued: a phone can not name any file
        if (track == null || !File.Exists(track.Path)) return -1;
        return Ui(() =>
        {
            _playlist.AddTracks(new[] { track }, "Phone remote · Library");
            var item = _playlist.Items[^1];
            if (playNext) MoveAfterOnAir(item);
            return IdOf(item);
        });
    }

    // ------------------------------------------------------------------ auto mode

    public bool AutoMode
    {
        get => Ui(() => _auto.Enabled);
        set => Ui(() =>
        {
            if (_auto.Enabled == value) return;
            if (value) _auto.Enable(DateTime.Now, clearQueue: false);
            else _auto.Disable();
            AutoModeChanged?.Invoke(value);
        });
    }

    // ------------------------------------------------------------------ state

    public RemoteStatus GetStatus() => Ui(() =>
    {
        var voice = _engine.Current;
        var onAir = voice != null ? OnAir() : null;
        var items = _playlist.Items;
        string state = _engine.IsPlaying ? "playing" : _engine.IsPaused ? "paused" : "stopped";
        if (voice == null) state = "stopped";

        double duration = 0, position = 0;
        if (voice != null)
        {
            duration = voice.PlayLength.TotalSeconds;           // (a song set to play only part: up to where it ends)
            if (duration <= 0 && onAir != null) duration = onAir.Duration.TotalSeconds;
            position = voice.Position.TotalSeconds;
            if (duration > 0) position = Math.Min(position, duration);
        }

        int index = onAir == null ? -1 : items.IndexOf(onAir);
        var next = new List<RemoteQueueItem>(5);
        for (int i = index + 1; i < items.Count && next.Count < 5; i++)
        {
            var it = items[i];
            if (it.IsPlayed || it.IsMissing) continue;
            next.Add(ToQueueItem(it, onAir));
        }

        return new RemoteStatus
        {
            State = state,
            Title = onAir?.Title ?? "",
            Artist = onAir?.Artist ?? "",
            Album = onAir?.Album ?? "",
            Position = position,
            Duration = duration,
            Volume = (int)Math.Round(Math.Min(1f, _engine.MasterVolume) * 100),
            VolumeLocked = OperatorLock.IsVolumeLocked(_settings),
            Loop = _settings.RepeatPlaylist,
            AutoMode = _auto.Enabled,
            AutoStatus = _auto.Enabled ? _auto.Status : "",
            QueueCount = items.Count,
            QueueVersion = _queueVersion,
            CurrentIndex = index,
            CurrentId = onAir != null && index >= 0 ? IdOf(onAir) : 0,
            Next = next,
        };
    });
}
