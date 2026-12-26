using System.Collections.ObjectModel;
using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>
/// The on-air playlist. Owns the item list and drives the <see cref="PlayerEngine"/>:
/// picks the next track ahead of time so the engine can crossfade, handles repeat / queue mode,
/// and skips files that cannot be opened.
/// All public members must be called on the UI thread; engine callbacks are marshalled onto it.
/// </summary>
public sealed class PlaylistController
{
    private readonly PlayerEngine _engine;
    private readonly AppSettings _settings;
    private readonly SynchronizationContext _ui;

    public ObservableCollection<PlaylistItem> Items { get; } = new();
    public PlaylistItem? CurrentItem { get; private set; }

    /// <summary>A track went on air.</summary>
    public event Action<PlaylistItem>? NowPlayingChanged;
    /// <summary>Nothing is playing and nothing is queued.</summary>
    public event Action? Idle;
    /// <summary>A short message for the status line (the list was cleared at its end, the player stopped after a song…).</summary>
    public event Action<string>? Notice;
    /// <summary>A silence between two songs started or ended (see <see cref="GapUntil"/>).</summary>
    public event Action? GapChanged;
    /// <summary>"Stop after this song" (the sleep timer) did its job: the player stopped.</summary>
    public event Action? StoppedAfterSong;
    /// <summary>A song of the playlist left the air (for the songs log): the song, and how far into it it played.</summary>
    public event Action<PlaylistItem, TimeSpan>? SongFinished;

    /// <summary>Stop when the playing song ends (the sleep timer's "After this song"). Turns itself off when it has stopped.</summary>
    public bool StopAfterCurrent { get; private set; }

    /// <summary>While a silence between songs runs: when the next song starts. Null otherwise.</summary>
    public DateTime? GapUntil { get; private set; }
    /// <summary>The song the running silence waits for.</summary>
    public PlaylistItem? GapNext { get; private set; }

    /// <summary>The song that has just left the air ran to its end (for <see cref="SongFinished"/>).</summary>
    public bool EndedByItself => _lastEndNatural;
    private bool _lastEndNatural;            // the last track that left the air ran to its end (not stopped, not skipped)

    /// <summary>Folders in the playlist: chooses their songs and keeps their rounds (null: folder rows do not play).</summary>
    public FolderQueue? Folders { get; set; }
    private int _folderAttempt, _folderGroupN;

    /// <summary>Where the sound of each song begins and ends, for <see cref="AppSettings.SkipSilence"/> (null: silence is never skipped).</summary>
    public SilenceStore? Silence { get; set; }

    /// <summary>A folder's songs being chosen (one at a time per folder row: playing it and lining it up ahead share it).</summary>
    private sealed class FolderPick
    {
        public required Task<(FolderQueue.PickResult Result, List<TrackInfo> Songs)> Task { get; init; }
        public List<PlaylistItem>? Kids;
        public bool Failed;
    }
    private readonly Dictionary<PlaylistItem, FolderPick> _picking = new();
    private CancellationTokenSource? _gapCts;
    public event Action<string>? Error;

    public PlaylistController(PlayerEngine engine, AppSettings settings, SynchronizationContext ui)
    {
        _engine = engine;
        _settings = settings;
        _ui = ui;
        _engine.TrackStarted += v => _ui.Post(_ => OnTrackStarted(v), null);
        _engine.TrackEnded += (v, natural) => _ui.Post(_ => OnTrackEnded(v, natural), null);
        _engine.NextNeeded += v => _ui.Post(_ => PrepareNext(v), null);
        _engine.PlaybackIdle += () => _ui.Post(_ => OnIdle(), null);
    }

    /// <summary>
    /// The Scheduler's say in what follows a scheduled song (set by <see cref="ScheduleRunner"/>): null = the playlist goes on as
    /// usual; else <see cref="ScheduleFollow.Item"/> (null: the music stops). Asked only for songs a schedule put in.
    /// </summary>
    public Func<PlaylistItem, ScheduleFollow?>? ScheduledNext { get; set; }

    /// <summary>A scheduled song left the playlist after it played (or was taken out by the Scheduler).</summary>
    public event Action<PlaylistItem>? ScheduledSongLeft;

    /// <summary>
    /// Reads songs for the Scheduler (a folder: its songs; a playlist file: its songs, and some songs of each folder row in it, as when
    /// the playlist plays; a YouTube link stays a link), away from the UI thread. <paramref name="count"/>: those songs count as played.
    /// </summary>
    public async Task<List<TrackInfo>> ReadTracksAsync(IEnumerable<string> paths, bool count = true)
    {
        var list = paths.ToList();
        var folders = Folders;
        var defaults = (_settings.FolderDefaults ?? new FolderEntryOptions()).Clean();
        return await Task.Run(() => ExpandPaths(list, folderLines: true).SelectMany(p =>
            !FolderLine.IsLine(p) ? new[] { p }
            : folders != null && FolderLine.Parse(p) is { } d ? folders.Pick(d.Folder, d.Options ?? defaults, count).Paths
            : Array.Empty<string>()).Select(TrackInfo.Read).ToList());
    }

    /// <summary>
    /// Puts songs in at <paramref name="index"/> (the Scheduler: right after the song on air, or before the song waiting in a silence);
    /// <paramref name="each"/> marks each one before the next song is prepared.
    /// </summary>
    public IReadOnlyList<PlaylistItem> InsertTracksAt(int index, IEnumerable<TrackInfo> tracks, string source, Action<PlaylistItem>? each = null)
    {
        if (index < 0 || index > Items.Count) index = Items.Count;
        var added = new List<PlaylistItem>();
        foreach (var info in tracks)
        {
            var item = new PlaylistItem(info) { Source = source };
            each?.Invoke(item);
            Items.Insert(index++, item);
            added.Add(item);
        }
        DropNext();
        if (_engine.Current != null) PrepareNext(_engine.Current);
        RecalculateTimes();
        return added;
    }

    /// <summary>Takes a scheduled song out (the Scheduler: its time ended, or it was stopped).</summary>
    public void RemoveScheduled(PlaylistItem item)
    {
        if (!Items.Remove(item)) return;
        if (_engine.Next?.Tag == item) DropNext();
        if (_engine.Current != null) PrepareNext(_engine.Current);
        RecalculateTimes();
        ScheduledSongLeft?.Invoke(item);
    }

    /// <summary>The first song after <paramref name="after"/> that the playlist can go on to, passing over scheduled songs (no side effects).</summary>
    public PlaylistItem? FollowingAfter(PlaylistItem? after)
    {
        int idx = after == null ? -1 : Items.IndexOf(after);
        for (int i = idx + 1; i < Items.Count; i++)
            if (Playable(Items[i]) && Items[i].Sched == null) return Items[i];
        return _settings.RepeatPlaylist ? Items.FirstOrDefault(i => Playable(i) && i.Sched == null) : null;
    }

    /// <summary>Starts <paramref name="item"/>; the playing song fades out over <paramref name="fadeSeconds"/>.</summary>
    public void PlayItemWithFade(PlaylistItem item, double fadeSeconds) => PlayItem(item, (double?)Math.Max(0, fadeSeconds));

    // ---------------------------------------------------------------- list editing

    /// <param name="source">Where the songs were picked from, in words (kept with each song for the logs).</param>
    public async Task AddAsync(IEnumerable<string> paths, int index = -1, string source = "")
    {
        var files = ExpandPaths(paths, folderLines: true).ToList();
        var made = await Task.Run(() => files.Select(f => MakeItem(f, source)).OfType<PlaylistItem>().ToList());
        if (index < 0 || index > Items.Count) index = Items.Count;
        foreach (var item in made) Items.Insert(index++, item);
        FollowAdded();
        RecalculateTimes();
        foreach (var f in made.Where(i => i.IsFolder)) RefreshFolderInfo(f);
    }

    /// <summary>A song, or a folder row for a folder line of a playlist file (null: a folder line that cannot be read).</summary>
    private static PlaylistItem? MakeItem(string path, string source)
    {
        if (FolderLine.IsLine(path)) return FolderLine.Parse(path) is { } d ? PlaylistItem.ForFolder(d.Folder, d.Options, source) : null;
        return new PlaylistItem(TrackInfo.Read(path)) { Source = source };
    }

    // ---------------------------------------------------------------- folders in the playlist (as BK Audio Player)

    /// <summary>The options a folder row plays with: its own, else the defaults of Settings › Folders.</summary>
    public FolderEntryOptions OptionsOf(PlaylistItem folder) => (folder.FolderOptions ?? _settings.FolderDefaults ?? new FolderEntryOptions()).Clean();

    /// <summary>"Add as a folder": one row that, when its turn comes, plays some of the folder's songs; then the playlist goes on.</summary>
    public PlaylistItem AddFolder(string folder, int index = -1, string source = "")
    {
        var item = PlaylistItem.ForFolder(folder, null, source);
        if (index < 0 || index > Items.Count) index = Items.Count;
        Items.Insert(index, item);
        RefreshNext();
        RefreshFolderInfo(item);
        return item;
    }

    /// <summary>A folder row's options changed (its own, or the defaults): it plays with them from its next turn.</summary>
    public void FolderChanged(PlaylistItem folder)
    {
        folder.FolderPassed = false;
        RefreshFolderInfo(folder);
        RefreshNext();
    }

    /// <summary>The defaults of Settings › Folders changed: the folder rows without options of their own follow them.</summary>
    public void FolderDefaultsChanged()
    {
        foreach (var f in Items.Where(i => i.IsFolder && i.FolderOptions == null)) { f.FolderPassed = false; RefreshFolderInfo(f); }
        RefreshNext();
    }

    /// <summary>A new round for the folder: every song of it can play again.</summary>
    public async Task FolderNewRoundAsync(PlaylistItem folder)
    {
        if (Folders is not { } fq || folder.FolderPath is not { } path) return;
        var o = OptionsOf(folder);
        await Task.Run(() => fq.Reset(path, o));
        foreach (var f in Items.Where(i => i.IsFolder && string.Equals(i.FolderPath, path, StringComparison.OrdinalIgnoreCase))) { f.FolderPassed = false; RefreshFolderInfo(f); }
        RefreshNext();
    }

    /// <summary>What a folder row says: its options, and how far its round is (read in the background).</summary>
    public void RefreshFolderInfo(PlaylistItem folder)
    {
        if (folder.FolderPath is not { } path) return;
        var o = OptionsOf(folder);
        string words = $"{folder.Artist} · " + o.Words() + (folder.FolderOptions == null ? " (default)" : "");          // ("Folder" or "Category")
        if (folder.FolderInfo.Length == 0 || !folder.FolderInfo.StartsWith(words, StringComparison.Ordinal)) folder.FolderInfo = words;
        if (Folders is not { } fq) return;
        Task.Run(() => fq.Info(path, o)).ContinueWith(t =>
        {
            if (t.IsFaulted) return;
            var r = t.Result;
            _ui.Post(_ =>
            {
                if (!Items.Contains(folder)) return;
                folder.FolderInfo = words + (!r.Ok ? $" · {r.Error}"
                    : r.Total == 0 ? " · no songs in it"
                    : r.Done ? " · every song has played"
                    : o.Rep == "round" ? $" · {r.Played} of {r.Total} played" : $" · {r.Total} songs");
            }, null);
        }, TaskScheduler.Default);
    }

    /// <summary>A folder row whose songs are in the list now (one is on air, or some are still to come).</summary>
    private bool InTurn(PlaylistItem folder) => Items.Any(i => i.FromFolder == folder && (i.IsCurrent || !i.IsPlayed));

    private static (FolderQueue.PickResult Result, List<TrackInfo> Songs) PickSongs(FolderQueue fq, string folder, FolderEntryOptions o)
    {
        var r = fq.Pick(folder, o);
        return (r, r.Ok ? r.Paths.Select(TrackInfo.Read).ToList() : new List<TrackInfo>());
    }

    private static (FolderQueue.PickResult Result, List<TrackInfo> Songs) PickOutcome(Task<(FolderQueue.PickResult, List<TrackInfo>)> t)
        => t.IsFaulted ? (FolderQueue.PickResult.Fail(t.Exception?.GetBaseException().Message ?? "The folder can’t be read now"), new List<TrackInfo>()) : t.Result;

    /// <summary>The songs of the folder's turn are chosen in the background (or the choice already under way).</summary>
    private FolderPick StartPick(PlaylistItem folder, FolderQueue fq, string path)
    {
        if (_picking.TryGetValue(folder, out var p)) return p;
        var o = OptionsOf(folder);
        p = new FolderPick { Task = Task.Run(() => PickSongs(fq, path, o)) };
        _picking[folder] = p;
        return p;
    }

    /// <summary>The chosen songs go in under the folder, once (null: nothing to play — the folder is passed over).</summary>
    private List<PlaylistItem>? TakePick(PlaylistItem folder, FolderPick p)
    {
        if (_picking.TryGetValue(folder, out var cur) && cur == p) _picking.Remove(folder);
        if (p.Kids != null || p.Failed) return p.Kids;
        var (r, songs) = PickOutcome(p.Task);
        if (!r.Ok || songs.Count == 0) { p.Failed = true; FolderNothing(folder, r); return null; }
        return p.Kids = InsertFolderSongs(folder, r, songs);
    }

    /// <summary>A folder row's turn when nothing is lined up: its songs go in under it and the first plays. Nothing to play: the playlist goes on after it.</summary>
    private void PlayFolder(PlaylistItem folder, double? fadeSeconds, int tries = 0)
    {
        if (Folders is not { } fq || folder.FolderPath is not { } path) return;
        int attempt = ++_folderAttempt;
        var p = StartPick(folder, fq, path);
        p.Task.ContinueWith(_ => _ui.Post(_ =>
        {
            if (!Items.Contains(folder)) { if (_picking.TryGetValue(folder, out var c) && c == p) _picking.Remove(folder); return; }
            var kids = TakePick(folder, p);
            if (attempt != _folderAttempt) return;                                // (stopped, or something else played, meanwhile: its songs wait under it)
            var first = kids?.FirstOrDefault(k => Items.Contains(k) && !k.IsPlayed && !k.IsCurrent);
            if (first != null) { PlayItem(first, fadeSeconds); return; }
            if (_engine.HasTrack || tries >= Items.Count) return;                // (the music plays on: nothing else is started)
            var next = PickNext(folder);
            if (next == null || next == folder) return;
            if (next.IsFolder) PlayFolder(next, fadeSeconds, tries + 1);
            else PlayItem(next, fadeSeconds);
        }, null), TaskScheduler.Default);
    }

    /// <summary>The next row is a folder: its songs are chosen now, ahead, so the first one crossfades in as usual.</summary>
    private void PrepareFolder(TrackVoice current, PlaylistItem folder)
    {
        if (Folders is not { } fq || folder.FolderPath is not { } path) return;
        bool started = _picking.ContainsKey(folder);
        var p = StartPick(folder, fq, path);
        if (started) return;                                                     // (already being chosen: that choice lines it up)
        p.Task.ContinueWith(_ => _ui.Post(_ =>
        {
            if (!Items.Contains(folder)) { if (_picking.TryGetValue(folder, out var c) && c == p) _picking.Remove(folder); return; }
            TakePick(folder, p);                                                 // (nothing to play: passed over — the row after it comes next)
            if (_engine.Current is { } now && _engine.Next == null) PrepareNext(now);
        }, null), TaskScheduler.Default);
    }

    private void FolderNothing(PlaylistItem folder, FolderQueue.PickResult r)
    {
        folder.FolderPassed = true;
        Notice?.Invoke(r.Error.Length > 0 ? r.Error : $"Nothing to play in “{folder.Title}”");
        RefreshFolderInfo(folder);
    }

    /// <summary>The songs a folder chose go in right under it (or right after its song on air, when it plays again).</summary>
    private List<PlaylistItem> InsertFolderSongs(PlaylistItem folder, FolderQueue.PickResult r, List<TrackInfo> songs)
    {
        foreach (var old in Items.Where(i => i.FromFolder == folder && i != CurrentItem).ToList()) Items.Remove(old);     // (its songs from before)
        int index = CurrentItem is { } cur && cur.FromFolder == folder && Items.Contains(cur) ? Items.IndexOf(cur) + 1 : Items.IndexOf(folder) + 1;
        var o = OptionsOf(folder);
        int g = ++_folderGroupN;
        var kids = new List<PlaylistItem>();
        foreach (var info in songs)
        {
            var kid = new PlaylistItem(info) { Source = $"{folder.Artist} “{folder.Title}” in the playlist", FromFolder = folder, FolderGroup = g };
            if (o.Cut == "cut" && (info.Duration <= TimeSpan.Zero || info.Duration.TotalSeconds > o.CutMin * 60 + 1)) kid.CutSeconds = o.CutMin * 60;
            Items.Insert(index++, kid);
            kids.Add(kid);
        }
        if (o.Then == "stop" && kids.Count > 0) kids[^1].StopAfter = true;
        folder.IsPlayed = true;
        folder.FolderPassed = false;
        folder.FolderInfo = $"{folder.Artist} · " + o.Words() + (folder.FolderOptions == null ? " (default)" : "") + (o.Rep == "round" ? $" · {r.Played} of {r.Total} played" : "");
        string count = kids.Count == 1 ? "1 song" : $"{kids.Count} songs";
        Notice?.Invoke($"“{folder.Title}”: {count}{(r.Secs > 0 ? $" ({ClockText(r.Secs)})" : "")}"
                       + (o.Rep == "round" ? $" · {r.Played} of {r.Total} played this round" : ""));
        if (_engine.Next?.Tag is PlaylistItem n && !Items.Contains(n)) DropNext();
        RecalculateTimes();
        return kids;
    }

    /// <summary>The songs of one turn of a folder leave the list (the music moved on from them).</summary>
    private void DropFolderGroup(PlaylistItem folder, int group, PlaylistItem? keep = null)
    {
        foreach (var k in Items.Where(i => i.FromFolder == folder && i.FolderGroup == group && i != keep).ToList()) Items.Remove(k);
        if (_engine.Next?.Tag is PlaylistItem n && !Items.Contains(n)) DropNext();
    }

    private static string ClockText(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Round(seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    /// <summary>Append tracks whose tags are already known (no file reads). Used by the auto program.</summary>
    public void AddTracks(IEnumerable<TrackInfo> tracks, string source = "")
    {
        foreach (var t in tracks) Items.Add(new PlaylistItem(t) { Source = source });
        FollowAdded();
        RecalculateTimes();
    }

    /// <summary>The songs that had played when "loop all" lined up the start of the list, because nothing followed the song on air.</summary>
    private List<PlaylistItem>? _beforeLoop;

    /// <summary>Songs were added at the end while "loop all" was about to begin the list again: they follow now, not the start of the list.</summary>
    private void FollowAdded()
    {
        if (_beforeLoop is not { } played || _engine.Current == null || CurrentItem is not { } cur) return;
        if (!Items.Skip(Items.IndexOf(cur) + 1).Any(Playable)) return;
        _beforeLoop = null;
        foreach (var i in played) i.IsPlayed = true;
        DropNext();
        PrepareNext(_engine.Current);
    }

    /// <summary>
    /// Seconds from now until a track appended to the end of the list would start: what is left of the current track
    /// plus every unplayed item after it, each shortened by the crossfade overlap (same spacing the day log uses).
    /// </summary>
    public double AheadSeconds()
    {
        double cf = _engine.CrossfadeSeconds;
        double total = _engine.Current != null ? Math.Max(0, _engine.Current.RealRemaining.TotalSeconds - cf) : 0;
        int start = CurrentItem != null && _engine.Current != null ? Items.IndexOf(CurrentItem) + 1 : 0;
        for (int i = Math.Max(0, start); i < Items.Count; i++)
        {
            var it = Items[i];
            if (it.IsPlayed || it.IsMissing || it.PlayAt != null) continue;
            double d = RealLength(it).TotalSeconds;
            total += Math.Max(0, d - Math.Min(cf, d / 3));
        }
        return total;
    }

    /// <summary>Drop old played items so a 24/7 playlist doesn't grow forever, keeping the last <paramref name="keep"/>.</summary>
    public void TrimPlayed(int keep = 5)
    {
        var played = Items.Where(i => i.IsPlayed && !i.IsCurrent).ToList();
        for (int n = 0; n < played.Count - keep; n++) Items.Remove(played[n]);
    }

    /// <summary>Insert tracks right after the one on air (used by the scheduler and "play next").</summary>
    public async Task<IReadOnlyList<PlaylistItem>> InsertAfterCurrentAsync(IEnumerable<string> paths, string source = "")
    {
        var files = ExpandPaths(paths).ToList();
        var infos = await Task.Run(() => files.Select(TrackInfo.Read).ToList());
        return InsertInfosAfterCurrent(infos, source);
    }

    /// <summary>Like <see cref="InsertAfterCurrentAsync"/> for tracks whose tags are already known (no file reads), in the given order.</summary>
    public IReadOnlyList<PlaylistItem> InsertTracksAfterCurrent(IEnumerable<TrackInfo> tracks, string source = "")
        => InsertInfosAfterCurrent(tracks.ToList(), source);

    /// <summary>Inserts right after <paramref name="anchor"/> (or after the one on air when it is no longer in the list): songs of one
    /// "play next" batch that arrive one by one (YouTube downloads) stay in their order.</summary>
    public IReadOnlyList<PlaylistItem> InsertTracksAfter(PlaylistItem? anchor, IEnumerable<TrackInfo> tracks, string source = "")
        => InsertInfosAfterCurrent(tracks.ToList(), source, anchor);

    private IReadOnlyList<PlaylistItem> InsertInfosAfterCurrent(List<TrackInfo> infos, string source, PlaylistItem? anchor = null)
    {
        int index = anchor != null && Items.Contains(anchor) ? Items.IndexOf(anchor) + 1
                  : CurrentItem != null ? Items.IndexOf(CurrentItem) + 1 : 0;
        if (index < 0) index = Items.Count;
        var added = new List<PlaylistItem>();
        foreach (var info in infos)
        {
            var item = new PlaylistItem(info) { Source = source };
            Items.Insert(index++, item);
            added.Add(item);
        }
        // The track that was prepared as "next" is now stale.
        DropNext();
        if (_engine.Current != null) PrepareNext(_engine.Current);
        RecalculateTimes();
        return added;
    }

    public void Remove(IEnumerable<PlaylistItem> items)
    {
        foreach (var i in items.ToList()) Items.Remove(i);
        if (_engine.Next?.Tag is PlaylistItem n && !Items.Contains(n))
        {
            DropNext();
            if (_engine.Current is { } now) PrepareNext(now);       // (the one after it is lined up, so it still crossfades)
        }
        RecalculateTimes();
    }

    public void Clear()
    {
        _folderAttempt++;
        CancelGap();
        Items.Clear();
        DropNext();
        RecalculateTimes();
    }

    /// <summary>Turns the shuffle mode on or off. On: the songs not played yet are mixed now, and again at the start of every new round.</summary>
    public void SetShuffle(bool on)
    {
        _settings.ShuffleMode = on;
        if (on) Shuffle();
    }

    /// <summary>
    /// Works out again what plays after the current song. Call after a change to a mode that decides it
    /// (loop one, stop after each, silence between songs, stop after this song).
    /// </summary>
    public void RefreshNext()
    {
        DropNext();
        if (_engine.Current != null) PrepareNext(_engine.Current);
        RecalculateTimes();
    }

    /// <summary>The sleep timer's "After this song": stop when the playing song ends (false: carry on as usual).</summary>
    public void SetStopAfterCurrent(bool on)
    {
        if (StopAfterCurrent == on) return;
        StopAfterCurrent = on;
        RefreshNext();
    }

    public void Shuffle()
    {
        ShuffleUnplayed();
        DropNext();
        if (_engine.Current != null) PrepareNext(_engine.Current);
        RecalculateTimes();
    }

    /// <summary>Mixes the order of the tracks that have not played (the list only; the engine is left alone).</summary>
    private void ShuffleUnplayed()
    {
        // Only unplayed tracks that are not on air are shuffled; played ones and the current track keep their slot.
        var snapshot = Items.ToArray();
        var slots = Enumerable.Range(0, snapshot.Length)
                              .Where(i => snapshot[i] != CurrentItem && !snapshot[i].IsPlayed && snapshot[i].FromFolder == null)   // (a folder's songs stay under it)
                              .ToList();
        var shuffled = slots.Select(i => snapshot[i]).ToList();
        var rnd = Random.Shared;
        for (int n = shuffled.Count - 1; n > 0; n--)
        {
            int k = rnd.Next(n + 1);
            (shuffled[n], shuffled[k]) = (shuffled[k], shuffled[n]);
        }
        for (int n = 0; n < slots.Count; n++) snapshot[slots[n]] = shuffled[n];

        Items.Clear();
        foreach (var item in snapshot) Items.Add(item);
    }

    public void ResetPlayed()
    {
        foreach (var i in Items) { i.IsPlayed = false; i.IsMissing = false; i.FolderPassed = false; }
    }

    public void Move(int from, int to)
    {
        if (from < 0 || from >= Items.Count || to < 0 || to >= Items.Count || from == to) return;
        Items.Move(from, to);
        DropNext();
        if (_engine.Current != null) PrepareNext(_engine.Current);
        RecalculateTimes();
    }

    /// <summary>
    /// Moves the songs so that they sit, in the list's order, at <paramref name="to"/> (an index in the list as it is now,
    /// so a drop between two rows lands between them). As BK Audio Player's drag and drop.
    /// </summary>
    public bool MoveItems(IEnumerable<PlaylistItem> items, int to)
    {
        var set = items.Where(Items.Contains).ToHashSet();
        if (set.Count == 0) return false;
        var moving = Items.Where(set.Contains).ToList();
        int at = Items.Take(Math.Clamp(to, 0, Items.Count)).Count(i => !set.Contains(i));
        var rest = Items.Where(i => !set.Contains(i)).ToList();
        rest.InsertRange(at, moving);
        return SetOrder(rest);
    }

    /// <summary>Puts the songs of the playlist in this order (the same songs; for sorting, reversing and mixing once).</summary>
    public bool SetOrder(IReadOnlyList<PlaylistItem> order)
    {
        if (order.Count != Items.Count || order.SequenceEqual(Items)) return false;
        // Move (not clear and add): the rows keep their selection and the grid does not jump
        for (int k = 0; k < order.Count; k++)
        {
            int from = Items.IndexOf(order[k]);
            if (from >= 0 && from != k) Items.Move(from, k);
        }
        RefreshNext();
        return true;
    }

    /// <summary>
    /// Undo of a removal: <paramref name="before"/> is the list as it was. The songs that were removed go back to their places
    /// (call only while the playlist is still as the removal left it).
    /// </summary>
    public void Restore(IReadOnlyList<PlaylistItem> before)
    {
        for (int k = 0; k < before.Count; k++)
        {
            int at = Items.IndexOf(before[k]);
            if (at < 0) Items.Insert(Math.Min(k, Items.Count), before[k]);
            else if (at != k) Items.Move(at, k);
        }
        RefreshNext();
    }

    /// <summary>Where "Play next" puts songs: right after the one playing (or at the top when nothing plays).</summary>
    public int NextSlot => CurrentItem != null && Items.Contains(CurrentItem) ? Items.IndexOf(CurrentItem) + 1 : 0;

    /// <summary>Puts the songs right after the one playing (the playing one itself stays where it is).</summary>
    public int PlayNext(IEnumerable<PlaylistItem> items)
    {
        var list = items.Where(i => i != CurrentItem && Items.Contains(i)).ToList();
        if (list.Count == 0) return 0;
        foreach (var i in list) i.IsPlayed = false;
        MoveItems(list, NextSlot);
        return list.Count;
    }

    /// <summary>
    /// Call after a song's own settings changed (a set time, a part, a wait or a stop after it):
    /// the playing song gets its new end point and what plays next is worked out again.
    /// </summary>
    public void TimingChanged()
    {
        if (_engine.Current is { Tag: PlaylistItem cur } voice && Items.Contains(cur)) ApplyCut(voice, cur, playing: true);
        RefreshNext();
    }

    /// <summary>
    /// A song set to play only part of it: where it starts (a song opened just now goes there and fades in; the playing song
    /// is not moved), where it ends, and its fade-out (as BK: up to a quarter of the part).
    /// </summary>
    private void ApplyCut(TrackVoice voice, PlaylistItem item, bool playing = false)
    {
        voice.NoMix = item.IsAd;
        voice.Level = item.VolumeDb == 0 ? 1f : (float)Math.Pow(10, Math.Clamp(item.VolumeDb, -40, 12) / 20);
        var sound = item.Sound = SkipsSilence(item) && Silence!.TryGet(item.Path, out var known) ? known : default;
        double start = item.PlayFrom;
        if (item.ResumeSeconds > 0 && !playing && (voice.Length <= TimeSpan.Zero || item.ResumeSeconds < voice.Length.TotalSeconds - 2))
            start = Math.Max(start, item.ResumeSeconds);              // (a song a schedule interrupted: on from where it was)
        if (start < 0 || (voice.Length > TimeSpan.Zero && start >= voice.Length.TotalSeconds - 1)) start = 0;   // (past its end: from its start)
        if (start > 0 && !playing)
        {
            voice.Seek(TimeSpan.FromSeconds(start));
            if (start != sound.From)                                  // (from its first sound on: nothing to fade in)
            {
                voice.FadeTo(0f, TimeSpan.Zero);
                voice.FadeTo(1f, TimeSpan.FromSeconds(item.IsAd ? AdEdge : PartFadeIn), FadeShape.EqualPower);
            }
        }
        double cut = item.CutSeconds;
        if (cut <= 0 || cut <= start + 1 || (voice.Length > TimeSpan.Zero && cut >= voice.Length.TotalSeconds) || (sound.To > start + 1 && cut >= sound.To))
        {
            voice.SetEnd(sound.To > start + 1 ? TimeSpan.FromSeconds(sound.To) : null, 0);        // (only silence is left: the song has ended)
            return;
        }
        double fade = item.IsAd ? AdEdge : Math.Max(0.5, Math.Min(Math.Max(1, _settings.FadeOutSeconds), (cut - start) / 4));
        double end = cut;
        // the playing song is already past the part: it fades out from where it is
        if (playing && voice.Position.TotalSeconds > end - fade) end = voice.Position.TotalSeconds + fade * voice.Speed;
        voice.SetEnd(TimeSpan.FromSeconds(end), fade);
    }

    // ---------------------------------------------------------------- the silence at the start and the end of songs

    /// <summary>The silence around this song is passed over (never an ad's: it is paid for as it is; a live stream has no ends).</summary>
    private bool SkipsSilence(PlaylistItem item)
        => _settings.SkipSilence && Silence != null && !item.IsAd && !item.IsFolder && !AudioBackend.IsStream(item.Path);

    /// <summary>Call after <see cref="AppSettings.SkipSilence"/> changed: it counts from now on, for the playing song too.</summary>
    public void SkipSilenceChanged()
    {
        foreach (var i in Items) i.Sound = default;
        TimingChanged();
        if (_engine.Current is { Tag: PlaylistItem } voice) FindSilence(voice);
    }

    /// <summary>
    /// A song went on air: when it was not measured yet, that is done now, and as soon as it is known the song goes to its first sound.
    /// The song after it is measured ahead of its turn.
    /// </summary>
    private void FindSilence(TrackVoice voice)
    {
        if (voice.Tag is not PlaylistItem item) return;
        var ahead = PeekNext() is { } n && n != item && SkipsSilence(n) ? n.Path : null;
        if (SkipsSilence(item) && !Silence!.TryGet(item.Path, out _))
            Silence.MeasureAsync(item.Path).ContinueWith(t => _ui.Post(_ =>
            {
                if (t.Result is not { } sound || _engine.Current != voice || !SkipsSilence(item)) return;
                double at = voice.Position.TotalSeconds;
                if (item.StartSeconds <= 0 && at < sound.From - 0.2 && at < 4) voice.Seek(TimeSpan.FromSeconds(sound.From));       // (not a song that goes on from further in)
                ApplyCut(voice, item, playing: true);
                RecalculateTimes();
            }, null), TaskScheduler.Default);
        if (ahead != null && !Silence!.TryGet(ahead, out _)) _ = Silence.MeasureAsync(ahead);
    }

    /// <summary>A song that is lined up is measured first, when there is time for it before the song on air ends (not on the UI thread).</summary>
    private void MeasureAhead(PlaylistItem item, TrackVoice current)
    {
        if (!SkipsSilence(item) || Silence!.TryGet(item.Path, out _)) return;
        double time = Math.Min(8, current.RealRemaining.TotalSeconds - _engine.CrossfadeSeconds - 2);
        var task = Silence.MeasureAsync(item.Path);
        if (time > 0) task.Wait(TimeSpan.FromSeconds(time));
    }

    /// <summary>A song set to start part-way in ("From 1:02 to 3:00") fades in over this many seconds.</summary>
    public const double PartFadeIn = 1.0;
    /// <summary>An ad that is a part of its file starts and ends there at once (only no click).</summary>
    private const double AdEdge = 0.03;

    /// <summary>
    /// Songs with a set time (as BK Audio Player's "Play at a specific time"): call about once a second.
    /// At the time, the playing song fades out and that song plays (also when nothing plays); the playlist goes on after it.
    /// </summary>
    public void Tick(DateTime now)
    {
        var due = Items.Where(i => i.PlayAt is { } at && at <= now && !i.IsMissing && !i.AutoTimed).OrderBy(i => i.PlayAt).FirstOrDefault();
        if (due == null) return;
        var at = due.PlayAt!.Value;
        due.PlayAt = null;
        if (now - at > TimeSpan.FromMinutes(10))
        {
            // (the console was closed or busy at the time: it plays in its turn instead)
            Notice?.Invoke($"“{due.Title}” was set for {at:HH:mm}, which has passed — it plays in its turn.");
            RefreshNext();
            return;
        }
        if (due == CurrentItem && _engine.Current != null) { RefreshNext(); return; }
        Notice?.Invoke($"“{due.Title}” plays now — its set time ({at:HH:mm}).");
        PlayAtItsTime(due);
    }

    /// <summary>The time of <paramref name="item"/> has come: the playing song fades out and it plays; the playlist goes on after it.</summary>
    public void PlayAtItsTime(PlaylistItem item)
    {
        item.PlayAt = null;
        CancelGap(raise: false);
        item.IsPlayed = false;
        // (nothing plays: after the songs that have played, or they would play again after it)
        MoveItems(new[] { item }, CurrentItem != null ? NextSlot : Items.ToList().FindLastIndex(i => i.IsPlayed) + 1);
        PlayItem(item, _engine.HasTrack ? Math.Max(0.5, Math.Min(_settings.FadeOutSeconds, 5)) : 0);
        GapChanged?.Invoke();
    }

    // ---------------------------------------------------------------- transport

    /// <summary>Start / resume playback. If <paramref name="start"/> is given, begin with that item.</summary>
    public void Play(PlaylistItem? start = null)
    {
        if (start == null && GapUntil != null) { EndGap(); return; }        // in a silence between songs: the next one starts now
        CancelGap();
        if (start == null && _engine.IsPaused) { _engine.Resume(); return; }
        if (start == null && _engine.IsPlaying) return;

        // (songs waiting for their set time are passed over)
        start ??= Items.FirstOrDefault(i => !i.IsPlayed && Playable(i)) ?? Items.FirstOrDefault(Playable) ?? Items.FirstOrDefault(i => !i.IsMissing);
        if (start == null) return;
        PlayItem(start);
    }

    public void PlayItem(PlaylistItem item) => PlayItem(item, null);

    /// <summary>Starts <paramref name="item"/>; the playing song fades out over <paramref name="fadeSeconds"/> (null: the short manual fade).</summary>
    private void PlayItem(PlaylistItem item, double? fadeSeconds)
    {
        if (item.IsFolder) { PlayFolder(item, fadeSeconds); return; }
        _folderAttempt++;                          // (a folder still choosing its songs does not start them now)
        for (int attempt = 0; attempt < Items.Count + 1; attempt++)
        {
            try
            {
                var voice = _engine.OpenVoice(item.Path, item);
                ApplyCut(voice, item);
                DropNext();                        // (lined up to follow the song that is left now, not this one)
                _engine.Play(voice, fadeSeconds ?? ManualFadeSeconds);
                return;
            }
            catch (Exception ex)
            {
                item.IsMissing = true;
                Error?.Invoke($"Cannot play {System.IO.Path.GetFileName(item.Path)}: {ex.Message}");
                var next = PickNext(item);
                if (next == null || next == item) return;
                if (next.IsFolder) { PlayFolder(next, fadeSeconds); return; }
                item = next;
            }
        }
    }

    public void Pause() => _engine.Pause();

    public void Stop()
    {
        _folderAttempt++;
        CancelGap();
        _engine.Stop();
    }

    /// <summary>Stops with a fade-out of <paramref name="seconds"/> (the Fade button, the sleep timer, "Stop at").</summary>
    public void FadeOutAndStop(double seconds)
    {
        _folderAttempt++;
        CancelGap();
        _engine.Stop(seconds);
    }

    public void Next()
    {
        if (GapUntil != null) { EndGap(); return; }
        if (CurrentItem == null) { Play(); return; }
        var prepared = _engine.Next;
        // (with loop one the prepared track is the same song again: Next moves on all the same)
        if (prepared?.Tag is PlaylistItem pi && Items.Contains(pi) && pi != CurrentItem)
        {
            _engine.Play(prepared, ManualFadeSeconds);
            return;
        }
        var next = PickNext(CurrentItem, manual: true);
        if (next != null) PlayItem(next);
        else Stop();
    }

    public void Previous()
    {
        var cur = _engine.Current;
        var begin = TimeSpan.FromSeconds(CurrentItem?.Sound.From ?? 0);           // (its first sound, when silence is skipped)
        if (cur is { IsLive: false } && cur.Position > begin + TimeSpan.FromSeconds(3)) { _engine.Seek(begin); return; }
        if (CurrentItem == null) return;
        int idx = Items.IndexOf(CurrentItem);
        // (a folder row is passed over: going back into it would choose new songs)
        var before = Items.Take(Math.Max(idx, 0)).LastOrDefault(i => !i.IsFolder);
        if (before != null) PlayItem(before);
        else _engine.Seek(begin);
    }

    private double ManualFadeSeconds => Math.Min(_engine.CrossfadeSeconds, 2.0);

    /// <summary>An ad break comes right after this song (or goes on after it): it follows straight on, whatever the settings say about loop one, silences and stopping after each song.</summary>
    private bool AdFollows(PlaylistItem? after)
    {
        int i = after == null ? -1 : Items.IndexOf(after);
        return i >= 0 && i + 1 < Items.Count && Items[i + 1] is { IsPlayed: false, IsMissing: false, IsAd: true };
    }

    // ---------------------------------------------------------------- next-track selection

    private PlaylistItem? PickNext(PlaylistItem? after, bool manual = false)
    {
        // a scheduled song: the Scheduler says what follows it (the next scheduled song, back to the interrupted song, or stop)
        if (after?.Sched != null && ScheduledNext?.Invoke(after) is { } follow) return follow.Item;
        // loop one: the same song again (unless Next was pressed)
        if (_settings.LoopOne && !manual && after != null && after.Sched == null && !after.IsMissing && Items.Contains(after) && !AdFollows(after)) return after;
        // the last song of a folder that plays again after its songs: the folder again
        if (!manual && FolderAgain(after) is { } again) return again;

        int idx = after == null ? -1 : Items.IndexOf(after);
        for (int i = idx + 1; i < Items.Count; i++)
            if (Playable(Items[i])) return Items[i];

        if (_settings.RepeatPlaylist && Items.Count > 0)
        {
            // wrapped around: new pass through the list (mixed again when shuffle is on)
            _beforeLoop ??= Items.Where(i => i.IsPlayed).ToList();
            foreach (var it in Items) { it.IsPlayed = false; it.FolderPassed = false; }
            if (_settings.ShuffleMode)
            {
                ShuffleUnplayed();
                return Items.FirstOrDefault(i => Playable(i) && i != after) ?? Items.FirstOrDefault(Playable);
            }
            for (int i = 0; i <= Math.Min(idx, Items.Count - 1); i++)
                if (Playable(Items[i])) return Items[i];
        }
        return null;
    }

    /// <summary>A song the playlist can go on to (not missing, not waiting for a set time; a folder: not passed over, not in its turn).</summary>
    private bool Playable(PlaylistItem i)
        => !i.IsMissing && i.PlayAt == null && !(i.IsFolder && (i.FolderPassed || Folders == null || InTurn(i)));

    /// <summary>The folder to play again after <paramref name="after"/>: its last song, when the folder says "Play this folder again".</summary>
    private PlaylistItem? FolderAgain(PlaylistItem? after)
    {
        if (after?.FromFolder is not { } fe || !Items.Contains(fe) || fe.FolderPassed || Folders == null || OptionsOf(fe).Then != "again") return null;
        return Items.Any(i => i.FromFolder == fe && i != after && !i.IsPlayed) ? null : fe;
    }

    /// <summary>Whether anything would play after <paramref name="after"/> (no side effects).</summary>
    private bool HasNextAfter(PlaylistItem? after)
    {
        if (_settings.LoopOne && after != null && !after.IsMissing && Items.Contains(after)) return true;
        if (FolderAgain(after) != null) return true;
        int idx = after == null ? -1 : Items.IndexOf(after);
        for (int i = idx + 1; i < Items.Count; i++)
            if (Playable(Items[i])) return true;
        return _settings.RepeatPlaylist && Items.Any(Playable);
    }

    /// <summary>What will play after the current track (no side effects; for display).</summary>
    public PlaylistItem? PeekNext()
    {
        if (_engine.Next?.Tag is PlaylistItem prepared && Items.Contains(prepared)) return prepared;
        if (GapNext != null && Items.Contains(GapNext)) return GapNext;
        if (CurrentItem == null) return null;
        bool ad = AdFollows(CurrentItem);
        if ((_settings.StopAfterEach && !ad) || StopAfterCurrent || CurrentItem.StopAfter) return null;
        if (_settings.LoopOne && !CurrentItem.IsMissing && !ad && CurrentItem.Sched == null) return CurrentItem;
        if (FolderAgain(CurrentItem) is { } again) return again;
        int idx = Items.IndexOf(CurrentItem);
        for (int i = idx + 1; i < Items.Count; i++)
            if (Playable(Items[i])) return Items[i];
        // (an ad or a scheduled song plays once: it leaves the playlist)
        return _settings.RepeatPlaylist ? Items.FirstOrDefault(i => Playable(i) && (CurrentItem.Sched == null || i.Sched == null)) : null;
    }

    /// <summary>Counts what was lined up: a song still being opened for an earlier choice is not used any more.</summary>
    private int _nextN;

    /// <summary>What was lined up as next (or is being opened for it) no longer counts.</summary>
    private void DropNext()
    {
        _nextN++;
        _engine.SetNext(null);
    }

    private void PrepareNext(TrackVoice current)
    {
        if (_engine.Current != current || _engine.Next != null) return;
        int n = ++_nextN;
        // nothing follows straight on: stop after each song, stop after this one, or a silence between the songs
        var after = current.Tag as PlaylistItem;
        if (StopAfterCurrent || ((_settings.StopAfterEach || _settings.GapSeconds > 0) && !AdFollows(after))) return;
        if (after != null && (after.StopAfter || after.HasWait)) return;     // its own "stop after it" or "wait after it"
        var candidate = PickNext(after);
        if (candidate == null) return;
        if (candidate.IsFolder) { PrepareFolder(current, candidate); return; }

        Task.Run(() =>
        {
            TrackVoice? voice = null;
            try
            {
                MeasureAhead(candidate, current);
                voice = _engine.OpenVoice(candidate.Path, candidate);
                ApplyCut(voice, candidate);
            }
            catch (Exception ex)
            {
                _ui.Post(_ =>
                {
                    candidate.IsMissing = true;
                    Error?.Invoke($"Cannot open {System.IO.Path.GetFileName(candidate.Path)}: {ex.Message}");
                    if (_engine.Current == current && n == _nextN) PrepareNext(current); // try the one after it
                }, null);
                return;
            }
            _ui.Post(_ =>
            {
                if (_engine.Current == current && _engine.Next == null && n == _nextN && Items.Contains(candidate)) { _engine.SetNext(voice); return; }
                voice.Dispose();
                if (_engine.Current == current && n == _nextN) PrepareNext(current);      // (it was taken out of the list meanwhile)
            }, null);
        });
    }

    // ---------------------------------------------------------------- engine events

    private void OnTrackStarted(TrackVoice voice)
    {
        if (voice.Tag is not PlaylistItem item) return;
        _lastEndNatural = false;
        if (GapUntil != null) CancelGap();
        var previous = CurrentItem;
        _beforeLoop = null;
        CurrentItem = item;
        item.IsCurrent = true;
        item.IsPlayed = true;
        item.StartedAt = DateTime.Now;
        item.PlayAt = null;                   // (a song with a set time that was started by hand: its time is used up)
        item.ResumeSeconds = 0;
        if (previous != null && previous != item)
        {
            previous.IsCurrent = false;
            // a scheduled song that played leaves the playlist
            if (previous.Sched != null && Items.Remove(previous)) ScheduledSongLeft?.Invoke(previous);
            // the music moved on from a folder's songs: they leave the list
            if (previous.FromFolder is { } pf && (item.FromFolder != pf || item.FolderGroup != previous.FolderGroup))
            {
                DropFolderGroup(pf, previous.FolderGroup, keep: item);
                // remove played: the folder row has had its turn too (unless it plays again)
                if (_settings.QueueMode && item.FromFolder != pf && OptionsOf(pf).Then != "again") Items.Remove(pf);
            }
            if (_settings.QueueMode) Items.Remove(previous);
        }
        RecalculateTimes();
        NowPlayingChanged?.Invoke(item);
        FindSilence(voice);
    }

    private void OnTrackEnded(TrackVoice voice, bool natural)
    {
        if (voice.Tag is PlaylistItem item && item != CurrentItem) item.IsCurrent = false;
        _lastEndNatural = natural && voice.Tag is PlaylistItem;
        if (voice.Tag is PlaylistItem done && done.StartedAt != null)
        {
            try { SongFinished?.Invoke(done, voice.Position); } catch { /* logging must never stop the music */ }
        }
    }

    private void OnIdle()
    {
        var finished = CurrentItem;
        if (CurrentItem != null && _engine.Current == null)
        {
            CurrentItem.IsCurrent = false;
            CurrentItem = null;
        }
        bool natural = _lastEndNatural;
        _lastEndNatural = false;
        if (natural && finished != null && _engine.Current == null) AfterLastSong(finished);
        Idle?.Invoke();
    }

    /// <summary>A song ran to its end and nothing was lined up to follow it straight on.</summary>
    private void AfterLastSong(PlaylistItem finished)
    {
        bool ad = AdFollows(finished);
        bool stopHere = (_settings.StopAfterEach && !ad) || StopAfterCurrent || finished.StopAfter;
        bool more = HasNextAfter(finished);
        var next = stopHere || !more ? null : PickNext(finished);
        if (finished.StopAfter)
            Notice?.Invoke(finished.FromFolder is { } sf && OptionsOf(sf).Then == "stop"
                ? $"The songs of the {sf.FolderCalled} have played — the music stopped, as set. Press Play for the next one."
                : $"The music stopped after “{finished.Title}”, as set — press Play for the next song.");
        // the music stops after a folder's songs: they leave the list
        if (finished.FromFolder is { } ff && (stopHere || next == null)) DropFolderGroup(ff, finished.FolderGroup);

        // remove played: the song leaves the list now that it has played (a scheduled song always)
        if (finished.Sched != null && finished != next) { if (Items.Remove(finished)) ScheduledSongLeft?.Invoke(finished); }
        else if (_settings.QueueMode && finished != next) Items.Remove(finished);

        if (StopAfterCurrent)
        {
            StopAfterCurrent = false;
            Notice?.Invoke("Sleep timer: the player stopped after the song.");
            StoppedAfterSong?.Invoke();
        }

        // its own wait after it (as BK: for a time, until a time of day, or until the next song's set time)
        if (!stopHere && finished.HasWait && WaitEnd(finished, DateTime.Now) is { } wait)
        {
            if (next != null || wait.Next != null) StartGap(wait.Next ?? next!, wait.Until);
        }
        else if (next != null)
        {
            if (_settings.GapSeconds > 0 && !ad) StartGap(next, DateTime.Now.AddSeconds(Math.Max(0.5, _settings.GapSeconds)));
            else PlayItem(next);                         // (it was not ready in time: start it now)
        }
        else if (!more && _settings.ClearAtEnd && Items.Count > 0)
        {
            Items.Clear();
            DropNext();
            Notice?.Invoke("Playlist finished — the list was cleared.");
        }
        RecalculateTimes();
    }

    // ---------------------------------------------------------------- silence between songs

    /// <summary>
    /// When the silence after <paramref name="item"/> (its own "wait after it") ends, and the song it waits for when that is
    /// a song with a set time. Null: no wait (a time of day that has passed, or no song with a set time).
    /// </summary>
    private (DateTime Until, PlaylistItem? Next)? WaitEnd(PlaylistItem item, DateTime now)
    {
        if (item.WaitSeconds > 0) return (now.AddSeconds(item.WaitSeconds), null);
        if (item.WaitUntil is { } hm && TimeSpan.TryParse(hm, out var tod))
        {
            var at = now.Date + tod;
            var diff = at - now;
            if (diff < TimeSpan.FromHours(-12)) at = at.AddDays(1);
            else if (diff > TimeSpan.FromHours(12)) at = at.AddDays(-1);
            return at > now ? (at, null) : null;        // (it ended after that time: the next song plays at once)
        }
        if (item.WaitNext && Items.Where(i => i.PlayAt is { } t && t > now && !i.IsMissing).OrderBy(i => i.PlayAt).FirstOrDefault() is { } timed)
            return (timed.PlayAt!.Value, timed);
        return null;
    }

    private void StartGap(PlaylistItem next, DateTime until)
    {
        CancelGap(raise: false);
        var cts = new CancellationTokenSource();
        _gapCts = cts;
        GapNext = next;
        double secs = Math.Max(0.2, (until - DateTime.Now).TotalSeconds);
        GapUntil = until;
        GapChanged?.Invoke();
        Task.Delay(TimeSpan.FromSeconds(secs), cts.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled) _ui.Post(_ => { if (_gapCts == cts) EndGap(); }, null);
        }, TaskScheduler.Default);
    }

    /// <summary>The silence is over (or Play / Next was pressed during it): the song it waited for starts.</summary>
    private void EndGap()
    {
        var next = GapNext;
        CancelGap();
        if (next != null && Items.Contains(next) && !next.IsMissing) PlayItem(next);
        else Play();
    }

    /// <summary>Ends a running silence between songs without starting the next song.</summary>
    public void CancelGap() => CancelGap(raise: true);

    private void CancelGap(bool raise)
    {
        if (_gapCts == null && GapUntil == null) return;
        _gapCts?.Cancel();
        _gapCts = null;
        GapUntil = null;
        GapNext = null;
        if (raise) GapChanged?.Invoke();
    }

    // ---------------------------------------------------------------- timing

    /// <summary>Re-estimate when each upcoming track will start (assuming nothing is interrupted).</summary>
    public void RecalculateTimes() => RecalculateTimes(DateTime.Now);

    private void RecalculateTimes(DateTime now)
    {
        DateTime? cursor;
        int start;
        var cur = _engine.Current;
        if (CurrentItem != null && cur != null)
        {
            start = Items.IndexOf(CurrentItem) + 1;
            cursor = StartAfter(CurrentItem, now + cur.RealRemaining, now);
        }
        else if (GapUntil is { } gapEnd && GapNext != null && Items.Contains(GapNext))
        {
            start = Items.IndexOf(GapNext);
            cursor = gapEnd;
        }
        else
        {
            start = 0;
            cursor = now;
        }

        for (int i = 0; i < Items.Count; i++)
        {
            var item = Items[i];
            if (i < start || item.IsMissing) { if (i < start) item.EstimatedStart = null; continue; }
            if (item.IsPlayed && !item.IsCurrent) { item.EstimatedStart = null; continue; }
            if (item.PlayAt is { } at)
            {
                // a song with a set time starts then, whatever is playing; the others go on around it
                item.EstimatedStart = at;
                continue;
            }
            item.EstimatedStart = cursor;
            if (cursor is { } c) cursor = StartAfter(item, c + RealLength(item), now);
        }
    }

    /// <summary>When the song after <paramref name="item"/> starts, if <paramref name="item"/> ends at <paramref name="end"/> (null: unknown, it stops).</summary>
    private DateTime? StartAfter(PlaylistItem item, DateTime end, DateTime now)
    {
        if (item.StopAfter) return null;
        if (item.IsAd || AdFollows(item)) return end;                       // (ads are never mixed into the song before or after them)
        if (_settings.StopAfterEach) return null;
        if (item.HasWait)
        {
            if (item.WaitSeconds > 0) return end.AddSeconds(item.WaitSeconds);
            if (item.WaitNext) return null;
            var w = WaitEnd(item, end);
            return w?.Until ?? end;
        }
        double gap = _settings.GapSeconds;
        if (gap > 0) return end.AddSeconds(gap);
        return end - TimeSpan.FromSeconds(Math.Min(_engine.CrossfadeSeconds, RealLength(item).TotalSeconds / 3));
    }

    /// <summary>How long a song takes by the clock: its part, at the speed the player plays at.</summary>
    private TimeSpan RealLength(PlaylistItem item)
        => _engine.Speed is var s && s > 0 && s != 1.0 ? item.PlayLength / s : item.PlayLength;

    /// <summary>When the song on air ends (null: nothing plays, or it has no end, as a live stream).</summary>
    public DateTime? CurrentEnds(DateTime now)
        => CurrentItem != null && _engine.Current is { } v && v.Length > TimeSpan.Zero ? now + v.RealRemaining : null;

    /// <summary>When the next song starts by itself (null: not known, or the player stops before it).</summary>
    public DateTime? NextStarts(DateTime now)
    {
        if (GapUntil is { } gap && GapNext != null) return gap;
        if (CurrentItem is not { } cur || CurrentEnds(now) is not { } end) return null;
        var at = cur.WaitNext && !cur.StopAfter && !_settings.StopAfterEach ? WaitEnd(cur, end)?.Until ?? end : StartAfter(cur, end, now);
        return at < now ? now : at;
    }

    /// <summary>
    /// When each coming song plays, up to <paramref name="until"/>: the one on air first. Parts, silences, stops, set times and the
    /// speed count (the times of <see cref="PlaylistItem.EstimatedStart"/>). Empty when the player is stopped.
    /// </summary>
    public IReadOnlyList<(DateTime Start, DateTime End, PlaylistItem Item)> Planned(DateTime now, DateTime until)
    {
        var list = new List<(DateTime, DateTime, PlaylistItem)>();
        int first = 0;
        if (CurrentItem is { } cur && _engine.Current is { } voice)
        {
            if (CurrentEnds(now) is not { } end) return list;
            var played = voice.Position - TimeSpan.FromSeconds(cur.PlayFrom);
            if (played < TimeSpan.Zero) played = voice.Position;
            list.Add((now - played, end, cur));
            first = Items.IndexOf(cur) + 1;
        }
        else if (GapUntil == null) return list;

        RecalculateTimes(now);
        for (int i = Math.Max(0, first); i < Items.Count; i++)
        {
            var it = Items[i];
            if (it.IsPlayed || it.IsMissing || it.PlayLength <= TimeSpan.Zero) continue;
            if (it.EstimatedStart is { } at && at < until) list.Add((at, at + RealLength(it), it));
        }
        return list;
    }

    public TimeSpan TotalDuration => TimeSpan.FromSeconds(Items.Sum(i => i.ListLength.TotalSeconds));

    // ---------------------------------------------------------------- helpers

    private static IEnumerable<string> ExpandPaths(IEnumerable<string> paths, bool folderLines = false)
    {
        foreach (var p in paths)
        {
            if (FolderLine.IsLine(p)) { if (folderLines) yield return p; continue; }
            if (Directory.Exists(p))
            {
                foreach (var f in Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories)
                                           .Where(TrackInfo.IsAudioFile)
                                           .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                    yield return f;
            }
            else if (p.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var f in M3uPlaylist.Read(p).Where(f => File.Exists(f) || YouTube.YouTubeUrl.IsStreamPath(f) || (folderLines && FolderLine.IsLine(f)))) yield return f;
            }
            else if (File.Exists(p) && TrackInfo.IsAudioFile(p))
            {
                yield return p;
            }
            else if (YouTube.YouTubeUrl.IsStreamPath(p))      // a YouTube live stream (or a channel's live page): played from the internet
            {
                yield return p;
            }
        }
    }

    /// <summary>Saves the playlist (or only <paramref name="items"/>) as an M3U file.</summary>
    public void Save(string file, IEnumerable<PlaylistItem>? items = null)
        => M3uPlaylist.Write(file, (items ?? Items)
            .Where(i => i.FromFolder == null)                     // (a folder's songs are not saved: the folder row is)
            .Select(i => i.FolderPath is { } f ? (FolderLine.Make(f, i.FolderOptions), i.Title, TimeSpan.Zero) : (i.Path, i.Info.DisplayName, i.Duration)));
}

/// <summary>What follows a scheduled song (see <see cref="PlaylistController.ScheduledNext"/>): a song, or null = the music stops.</summary>
public sealed record ScheduleFollow(PlaylistItem? Item);
