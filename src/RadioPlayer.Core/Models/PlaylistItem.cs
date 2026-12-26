using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace RadioPlayer.Core.Models;

public sealed class PlaylistItem : INotifyPropertyChanged
{
    private bool _isPlayed;
    private bool _isCurrent;
    private bool _isMissing;
    private DateTime? _estimatedStart;

    public PlaylistItem(TrackInfo info) { Info = info; }

    public TrackInfo Info { get; }
    public string Path => Info.Path;
    public string Title => Info.Title;
    public string Artist => Info.Artist;
    public string Album => Info.Album;
    public string Genre => Info.Genre;
    public TimeSpan Duration => Info.Duration;

    public bool IsPlayed { get => _isPlayed; set => Set(ref _isPlayed, value); }
    public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }
    /// <summary>File could not be opened (missing/corrupt); the automation skips it.</summary>
    public bool IsMissing { get => _isMissing; set => Set(ref _isMissing, value); }
    public DateTime? EstimatedStart { get => _estimatedStart; set => Set(ref _estimatedStart, value); }

    /// <summary>Where the song was picked from, in words for the logs and the On-air card ("Library", "AUTO · clock “Morning” · Songs"…).</summary>
    public string Source { get; set; } = "";

    private string? _autoClock;
    /// <summary>Auto mode queued it: the name of its clock ("" when the day log names none); null: it came in another way.</summary>
    public string? AutoClock { get => _autoClock; set { if (Set(ref _autoClock, value)) Changed(nameof(Marks)); } }

    // ---- a folder in the playlist (as BK Audio Player): one row stands for a folder; when its turn comes some of its songs
    //      go in right under it and play, then the playlist goes on. Those songs leave the list when the music moves on.

    private string _folderInfo = "";
    private bool _folderPassed;

    /// <summary>This row is a folder (its path); null: a song.</summary>
    public string? FolderPath { get; init; }
    public bool IsFolder => FolderPath != null;
    /// <summary>The folder's own options (null: the defaults of Settings › Folders).</summary>
    public FolderEntryOptions? FolderOptions { get; set; }
    /// <summary>What the folder row says: its options and how far its round is ("4 songs at random (default) · 3 of 20 played").</summary>
    public string FolderInfo { get => _folderInfo; set { if (Set(ref _folderInfo, value)) Changed(nameof(Marks)); } }
    /// <summary>The folder had nothing to play last time (it can't be read, or every song has played): it is passed over until something changes.</summary>
    public bool FolderPassed { get => _folderPassed; set => Set(ref _folderPassed, value); }
    /// <summary>A song a folder row put in (and which time: its group).</summary>
    public PlaylistItem? FromFolder { get; init; }
    public int FolderGroup { get; init; }

    /// <summary>A folder row for <paramref name="folder"/>.</summary>
    public static PlaylistItem ForFolder(string folder, FolderEntryOptions? options, string source = "")
    {
        string name = Services.CategorySource.NameOf(folder);
        bool category = Services.CategorySource.Is(folder);
        var info = new TrackInfo { Path = folder, Title = name, Artist = category ? "Category" : "Folder", Album = category ? name : folder };
        return new PlaylistItem(info) { FolderPath = folder, FolderOptions = options, Source = source };
    }

    /// <summary>A folder row that plays the songs of a category of the database.</summary>
    public bool IsCategory => Services.CategorySource.Is(FolderPath);
    /// <summary>"folder “Bhajans”" or "category “Telugu › Old”", for the texts about a folder row.</summary>
    public string FolderCalled => $"{Services.CategorySource.Word(FolderPath)} “{Title}”";
    // ---- a scheduled song (the Scheduler put it in): shown in amber, it leaves the playlist when it has played

    private ScheduleMark? _sched;
    /// <summary>The schedule and time this song plays for; null: an ordinary song.</summary>
    public ScheduleMark? Sched { get => _sched; set { if (Set(ref _sched, value)) { Changed(nameof(IsScheduled)); Changed(nameof(Marks)); } } }
    public bool IsScheduled => _sched != null;
    /// <summary>An ad, or a sound that opens or closes an ad break.</summary>
    public bool IsAd => _sched?.Ad != null;
    /// <summary>Where it starts next time it is opened (a song a schedule interrupted goes on where it was), in seconds; 0: as usual.</summary>
    public double ResumeSeconds { get; set; }
    /// <summary>Louder or softer than its file, in decibels (an ad).</summary>
    public double VolumeDb { get; set; }

    /// <summary>When it last went on air (for the songs log: from what time to what time).</summary>
    public DateTime? StartedAt { get; set; }

    // ---- set for this song only (right-click in the playlist, as in BK Audio Player)

    private DateTime? _playAt;
    private double _cutSeconds, _startSeconds, _waitSeconds;
    private string? _waitUntil;
    private bool _waitNext, _stopAfter;

    /// <summary>Plays at this time: until then the playlist passes it over; at the time the playing song fades out and it plays.</summary>
    public DateTime? PlayAt { get => _playAt; set { if (Set(ref _playAt, value)) Changed(nameof(Marks)); } }
    /// <summary>The set time is of a program that starts exactly on time: auto mode starts it, not the playlist by itself.</summary>
    public bool AutoTimed { get; set; }
    /// <summary>Plays only up to this point (seconds from the start of the song), then fades out (0: to its end).</summary>
    public double CutSeconds { get => _cutSeconds; set { if (Set(ref _cutSeconds, value)) { Changed(nameof(Marks)); Changed(nameof(ListLength)); } } }
    /// <summary>Starts this far into the song, fading in ("From 1:02 to 3:00"; 0: from its start).</summary>
    public double StartSeconds { get => _startSeconds; set { if (Set(ref _startSeconds, value)) { Changed(nameof(Marks)); Changed(nameof(ListLength)); } } }

    /// <summary>Only part of it plays: its first so many seconds, or from one point to another.</summary>
    public bool HasPart => CutSeconds > 0 || StartSeconds > 0;

    /// <summary>"the first 3:00" or "1:02 – 3:00" (the right-click menu, the status line).</summary>
    public string PartWords => StartSeconds > 0 ? $"{Clock(StartSeconds)} – {(CutSeconds > StartSeconds ? Clock(CutSeconds) : "the end")}" : $"the first {Clock(CutSeconds)}";
    /// <summary>After it: so many seconds of silence before the next song (0: none).</summary>
    public double WaitSeconds { get => _waitSeconds; set { if (Set(ref _waitSeconds, value)) Changed(nameof(Marks)); } }
    /// <summary>After it: silence until this time of day ("HH:mm"), then the next song.</summary>
    public string? WaitUntil { get => _waitUntil; set { if (Set(ref _waitUntil, value)) Changed(nameof(Marks)); } }
    /// <summary>After it: silence until the next song that has a set time plays at its time.</summary>
    public bool WaitNext { get => _waitNext; set { if (Set(ref _waitNext, value)) Changed(nameof(Marks)); } }
    /// <summary>After it the music stops (the next song is ready: Play starts it).</summary>
    public bool StopAfter { get => _stopAfter; set { if (Set(ref _stopAfter, value)) Changed(nameof(Marks)); } }

    public bool HasWait => WaitSeconds > 0 || WaitUntil != null || WaitNext;

    /// <summary>Where its sound begins and ends, when the silence around it is skipped (else empty). Known once it plays or is lined up.</summary>
    public Audio.SoundSpan Sound { get; set; }

    /// <summary>Where it starts in its file, in seconds (0: at its beginning).</summary>
    public double PlayFrom => StartSeconds > 0 ? StartSeconds : Sound.From;

    /// <summary>How long it plays: its length, or the part set for it (without the silence that is skipped).</summary>
    public TimeSpan PlayLength
    {
        get
        {
            var end = CutSeconds > 0 && (Duration <= TimeSpan.Zero || CutSeconds < Duration.TotalSeconds) ? TimeSpan.FromSeconds(CutSeconds) : Duration;
            double from = PlayFrom, to = Sound.To;
            if (to > from && to < end.TotalSeconds) end = TimeSpan.FromSeconds(to);
            if (from <= 0 || end <= TimeSpan.Zero) return end;
            var part = end - TimeSpan.FromSeconds(from);
            return part > TimeSpan.Zero ? part : end;      // (a start past its end: it plays from its start)
        }
    }

    /// <summary>The length the playlist shows: of the song, or of the part set for it (an ad, "play only part").</summary>
    public TimeSpan ListLength => HasPart ? PlayLength : Duration;

    /// <summary>What is set for this song, in a few words (the playlist's "Timing" column).</summary>
    public string Marks
    {
        get
        {
            if (IsFolder) return FolderInfo;
            var parts = new List<string>();
            if (IsAd) parts.Add(Sched!.Ad!.Slot != null ? $"ad · {Sched.Name}" : $"ad jingle · {Sched.Name}");
            else if (Sched != null) parts.Add($"scheduled · {Sched.Name} at {Sched.Label}");
            if (FromFolder != null) parts.Add($"from the folder “{FromFolder.Title}”");
            if (Sched == null && !string.IsNullOrWhiteSpace(AutoClock)) parts.Add(AutoClock == ProgramData.DefaultClockName ? "default folder" : $"clock “{AutoClock}”");
            if (PlayAt is { } at) parts.Add($"at {at:HH:mm}");
            if (StartSeconds > 0) parts.Add($"{Clock(StartSeconds)} – {(CutSeconds > StartSeconds ? Clock(CutSeconds) : "end")}");
            else if (CutSeconds > 0) parts.Add($"first {Clock(CutSeconds)}");
            if (WaitSeconds > 0) parts.Add($"then {Clock(WaitSeconds)} silence");
            else if (WaitUntil != null) parts.Add($"then silence until {WaitUntil}");
            else if (WaitNext) parts.Add("then waits for the set time");
            if (StopAfter) parts.Add("then stops");
            return string.Join(" · ", parts);
        }
    }

    private static string Clock(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Round(seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
