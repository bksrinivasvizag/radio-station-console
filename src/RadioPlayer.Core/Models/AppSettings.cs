using System.Text.Json;

namespace RadioPlayer.Core.Models;

public sealed class AppSettings
{
    /// <summary>The product name. The part in brackets after it is the user's own station name.</summary>
    public const string AppName = "Radio Station Console";

    /// <summary>Shown in brackets after the application name, e.g. "Radio Station Console (Brahmakumaris)". Each user sets their own.</summary>
    public string StationName { get; set; } = "Brahmakumaris";

    /// <summary>"Radio Station Console (Station name)", or just the application name when the station name is empty.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(StationName) ? AppName : $"{AppName} ({StationName.Trim()})";

    /// <summary>Phone/tablet remote control (see RemoteServer). Off until the user turns it on.</summary>
    public bool RemoteEnabled { get; set; }
    public int RemotePort { get; set; } = 8765;
    /// <summary>The secret in the remote link (?k=...). Made on first use; "New key" makes another one and so locks out old links.</summary>
    public string? RemoteKey { get; set; }
    /// <summary>Let other devices on the network connect (needed for a phone). Off = only this PC.</summary>
    public bool RemoteAllowLan { get; set; } = true;

    /// <summary>YouTube tab: browser whose cookies yt-dlp may use for age-restricted or signed-in-only videos (empty = none).</summary>
    public string? YouTubeCookiesBrowser { get; set; }
    /// <summary>MP3 quality in kbit/s for saved YouTube audio: 128, 192, 256 or 320.</summary>
    public int YouTubeQuality { get; set; } = 192;
    /// <summary>The YouTube download cache is trimmed (oldest first, never queued tracks) when it grows beyond this many MB.</summary>
    public int YouTubeCacheMaxMb { get; set; } = 2048;
    /// <summary>Where "Download" and "Save only" keep the sound ("" = Music\Radio Station Console YouTube). BK Audio Player's save folder.</summary>
    public string YouTubeFolder { get; set; } = "";
    /// <summary>The save folder is added to the library (BK Audio Player's "Add the save folder to the library").</summary>
    public bool YouTubeAddToLibrary { get; set; } = true;
    /// <summary>What "Add to playlist" / "Play next" do with a video: "play" (kept for a while in the downloads, then removed) or
    /// "download" (kept in the save folder). BK Audio Player's Stream / Download.</summary>
    public string YouTubeMode { get; set; } = "play";
    /// <summary>Links pasted or dropped on the player: "end" of the playlist or "next" (after the song on air). BK's "Add to".</summary>
    public string YouTubeWhere { get; set; } = "end";
    /// <summary>YouTube live channels (BK Audio Player's): kept by the channel's live page, so they play what is live now.</summary>
    public List<YouTubeChannel> YouTubeChannels { get; set; } = new();
    /// <summary>The names of YouTube live streams in the playlist (their address → "title\tchannel"), so they keep their name.</summary>
    public Dictionary<string, string> YouTubeTitles { get; set; } = new();
    /// <summary>When yt-dlp was installed or updated from Settings (YouTube changes often: an old one is pointed out).</summary>
    public DateTime? YouTubeToolUpdated { get; set; }

    /// <summary>Unattended stations: when the player starts, switch AUTO mode on (it joins the day log at the current time).</summary>
    public bool StartAutoOnLaunch { get; set; }

    /// <summary>When the player starts, begin playing the restored playlist.</summary>
    public bool StartPlayingOnLaunch { get; set; }

    /// <summary>Media keys and the Ctrl+Alt+Shift shortcuts work even when the player is not the window in front.</summary>
    public bool GlobalShortcuts { get; set; } = true;

    /// <summary>Id of the colour theme (see ThemePalette).</summary>
    public string Theme { get; set; } = "console";

    /// <summary>Look for a new version on the player's GitHub page by itself (when it starts, then every few hours).</summary>
    public bool UpdateCheck { get; set; } = true;
    /// <summary>Fetch a new version by itself and install it when the player is closed (never while it plays).</summary>
    public bool UpdateInstallOnClose { get; set; } = true;
    /// <summary>When a new version was last looked for.</summary>
    public DateTime? UpdateLastCheck { get; set; }

    public string? OutputDeviceId { get; set; }

    /// <summary>Sound card for pre-listening (headphones). Null = pre-listen is off. It never falls back to the main card.</summary>
    public string? CueDeviceId { get; set; }
    public double CueVolume { get; set; } = 0.8;
    /// <summary>Pre-listen speed, 0.5 – 2 (the pre-listen bar's own; kept between sessions).</summary>
    public double CueSpeed { get; set; } = 1.0;
    public double CrossfadeSeconds { get; set; } = 4;
    public double MasterVolume { get; set; } = 1.0;

    public bool DuckPlaylistForCarts { get; set; } = true;
    public double DuckLevel { get; set; } = 0.3;

    /// <summary>When the playlist reaches its end, start again from the top.</summary>
    public bool RepeatPlaylist { get; set; } = true;
    /// <summary>Queue mode: remove tracks from the playlist once they have played.</summary>
    public bool QueueMode { get; set; }
    /// <summary>Loop one: the playing song starts again when it ends (Next still moves on). Loop all and loop one are never both on.</summary>
    public bool LoopOne { get; set; }
    /// <summary>Shuffle: the songs not played yet are mixed, and mixed again at the start of every new round.</summary>
    public bool ShuffleMode { get; set; }
    /// <summary>Cue mode: stop after each song; Play starts the next one.</summary>
    public bool StopAfterEach { get; set; }
    /// <summary>Clear the playlist when its last song has finished.</summary>
    public bool ClearAtEnd { get; set; }
    /// <summary>A song starts at its first sound and ends after its last one: the silence some recordings have at either end is passed over.</summary>
    public bool SkipSilence { get; set; }
    /// <summary>Seconds of silence between songs (0 = none: the songs crossfade as <see cref="CrossfadeSeconds"/> says).</summary>
    public double GapSeconds { get; set; }
    /// <summary>How long the Fade button fades out, in seconds. The small box beside the button can choose another time for the moment.</summary>
    public int FadeOutSeconds { get; set; } = 3;
    /// <summary>How the player shows the times: "left" (played, time left), "both" (played / length, time left) or "total" (played, length).</summary>
    public string TimeMode { get; set; } = "left";
    /// <summary>Playback speed of the playlist, 0.5 to 2 (the pitch stays the same). Jingles always play at normal speed.</summary>
    public double Speed { get; set; } = 1;
    /// <summary>The Announcement button beside the volume: lowers the music while someone speaks. Off until it is turned on.</summary>
    public bool AnnouncementEnabled { get; set; }
    /// <summary>How far the Announcement button lowers the music, in percent of its volume (10 to 50).</summary>
    public int AnnouncementLevel { get; set; } = 20;
    /// <summary>Times of day the music fades out and stops ("Stop at…" in the player). Several can be set.</summary>
    public List<StopAtTime> StopAts { get; set; } = new();

    /// <summary>Text file rewritten on every track change (for stream encoders / overlays). Empty = off.</summary>
    public string? NowPlayingFile { get; set; }
    public string NowPlayingFormat { get; set; } = "{artist} - {title}";

    public List<string> LibraryFolders { get; set; } = new();
    public string? LastPlaylistPath { get; set; }

    /// <summary>Keys of the controls the user chose to hide (see ControlVisibility).</summary>
    public List<string> HiddenControls { get; set; } = new();
    /// <summary>The widths and order of list columns the user changed (key: list.column), kept between sessions.</summary>
    public Dictionary<string, ColumnState> ColumnStates { get; set; } = new();
    /// <summary>The Recorder: what is recorded from, the format, the file's name, the folder, the recording schedules (Settings › Recording).</summary>
    public RadioPlayer.Core.Recording.RecordingOptions Recording { get; set; } = new();
    /// <summary>The recorders 1, 2 and 3 beside it (RecorderRack): each with its own times, sound, format and folder.</summary>
    public List<RadioPlayer.Core.Recording.RecorderUnitSettings> Recorders { get; set; } = new();

    /// <summary>Show / hide profiles: each person's own choice of what is on screen, kept under their name (Settings › Show / hide).</summary>
    public List<ViewProfile> ViewProfiles { get; set; } = new();
    /// <summary>The profile picked last (empty: none). What is hidden now may differ from it until it is saved again.</summary>
    public string ActiveViewProfile { get; set; } = "";

    // ------------------------------------------------------------ main window layout

    /// <summary>Left-to-right order of the three boxes of the main window: "box1", "player" and "box2".</summary>
    public List<string> LayoutOrder { get; set; } = new() { "box1", "player", "box2" };
    /// <summary>
    /// Tabs shown in box 1 and box 2, in order. Ids: jingles, scheduler, timeline, log, library, youtube.
    /// A tab can be in one box only; a tab in neither list is hidden.
    /// </summary>
    public List<string> Box1Tabs { get; set; } = new() { "jingles", "scheduler", "ads", "timeline", "log" };
    public List<string> Box2Tabs { get; set; } = new() { "library", "favourites", "recent", "most", "youtube" };
    /// <summary>The tabs this settings file already knows: a newer tab that is not in it is shown once (in box 2); a known tab missing from both boxes stays hidden.</summary>
    public List<string> KnownTabs { get; set; } = new();
    /// <summary>How a folder in the playlist plays when it has no options of its own (Settings › Folders; null: BK's defaults).</summary>
    public FolderEntryOptions? FolderDefaults { get; set; }
    public string? Box1Active { get; set; } = "jingles";
    public string? Box2Active { get; set; } = "library";
    /// <summary>Width of box 1 and box 2 as a percentage of the window; the player box takes the rest.</summary>
    public double Box1Width { get; set; } = 24;
    public double Box2Width { get; set; } = 30;
    /// <summary>Boxes and tabs cannot be dragged or resized (so nothing moves by accident while on air).</summary>
    public bool LayoutLocked { get; set; }
    /// <summary>Top strip: the shares of the clock, last track, on air and next cards, then the width of the AUTO / Settings part in pixels (empty = as at first).</summary>
    public List<double> TopStripSizes { get; set; } = new();
    /// <summary>Top strip height in pixels.</summary>
    public double TopStripHeight { get; set; } = 118;
    /// <summary>The station logo at the top left, in percent of its normal size (0: automatic, it fills the strip). See LogoSize.</summary>
    public double StationLogoSize { get; set; }
    /// <summary>Where the level meters are: "side" (standing tall beside the playlist) or "player" (in the player bar).</summary>
    public string MetersPlace { get; set; } = "side";
    /// <summary>Where the on-air volume is: "side" (an upright fader beside the playlist) or "player" (in the player bar).</summary>
    public string VolumePlace { get; set; } = "side";

    /// <summary>Library folders the user unticked in the Library tab: their songs are left out of the song list and the search.</summary>
    public List<string> LibraryUntickedFolders { get; set; } = new();
    /// <summary>The Library's folder tree: the folders that are open ("root|sub/folder").</summary>
    public List<string> LibraryExpanded { get; set; } = new();
    /// <summary>What the Library's song list shows: "" = all songs, "folder:" + a folder's full path, or "coll:fav|recent|most".</summary>
    public string LibraryScope { get; set; } = "";
    /// <summary>Songs played this many minutes ago or less show red in the Library (0 = never).</summary>
    public int LibraryRecentMinutes { get; set; } = 60;
    /// <summary>"Colour rows by": the category list whose value colours each row's dot (0 = none).</summary>
    public int LibraryColorBy { get; set; } = 2;

    /// <summary>Salted hash of the exit code (see ExitLock). Empty = the player can be closed freely.</summary>
    public string? ExitCodeHash { get; set; }
    /// <summary>While the exit lock is on, also refuse Windows log off / shutdown requests (Windows can still force them). On a Mac: log out / restart requests.</summary>
    public bool ExitLockBlocksShutdown { get; set; } = true;

    /// <summary>Salted hash of the operator lock's PIN (see OperatorLock). Empty = no operator lock.</summary>
    public string? OperatorPinHash { get; set; }
    /// <summary>The operator lock also closes the Scheduler (adding, changing, deleting, turning off timed events).</summary>
    public bool OperatorLocksScheduler { get; set; } = true;
    /// <summary>The operator lock also closes Auto program (clocks, the week, day logs).</summary>
    public bool OperatorLocksAuto { get; set; } = true;
    /// <summary>The operator lock also closes the Recorder's recording schedules.</summary>
    public bool OperatorLocksRecordings { get; set; } = true;
    /// <summary>The operator lock also freezes the layout (moving boxes and tabs, widths).</summary>
    public bool OperatorLocksLayout { get; set; } = true;
    /// <summary>After the right PIN the lock stays open this many minutes after the last locked part was closed.</summary>
    public int OperatorOpenMinutes { get; set; } = 2;
    /// <summary>The on-air volume is locked with the operator PIN (the small padlock beside the speaker; see OperatorLock.VolumeLocked).</summary>
    public bool VolumeLocked { get; set; }

    /// <summary>The Scheduler is on: schedules play at their times (Settings › Scheduler; off: none plays).</summary>
    public bool SchedulerOn { get; set; } = true;
    /// <summary>Warn when a schedule being saved overlaps another one on the same sound card.</summary>
    public bool SchedulerWarnOverlap { get; set; } = true;
    /// <summary>The schedule calendar opens with the month (else the week): as it was last.</summary>
    public bool ScheduleCalendarMonth { get; set; }

    // ------------------------------------------------------------ storage

    /// <summary>Per-user data folder. Set the RADIOPLAYER_DATA environment variable to use another one (portable / testing).</summary>
    public static string DataDir { get; } =
        Environment.GetEnvironmentVariable("RADIOPLAYER_DATA") is { Length: > 0 } custom
            ? custom
            : Path.Combine(PerUserDataRoot(), "RadioPlayer");

    /// <summary>%APPDATA% on Windows; ~/Library/Application Support on a Mac (where .NET would otherwise answer ~/.config).</summary>
    private static string PerUserDataRoot()
        => OperatingSystem.IsMacOS()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support")
            : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    public static string LogDir => Path.Combine(DataDir, "Logs");
    private static string FilePath => Path.Combine(DataDir, "settings.json");

    /// <summary>
    /// (A number that is "not set" — the Recorder window's place before it was first opened is NaN — is written as "NaN" and read
    /// back: without this every save failed until that window had been opened once.)
    /// </summary>
    private static readonly object SaveLock = new();

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public static AppSettings Load()
    {
        var s = RadioPlayer.Core.Services.SafeFile.Load(FilePath, "The settings", s => JsonSerializer.Deserialize<AppSettings>(s, Json)) ?? new AppSettings();
        s.TidyFolders();
        return s;
    }

    /// <summary>
    /// Library folders without a "/" at their end: the Mac's folder window gives one ("/Volumes/Music/"), so the same folder could be
    /// in the list twice. What is remembered about them (unticked, open in the tree, shown in the list) follows.
    /// </summary>
    public void TidyFolders()
    {
        static string Tidy(string f) => Path.TrimEndingDirectorySeparator(f);
        LibraryFolders = LibraryFolders.Select(Tidy).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        LibraryUntickedFolders = LibraryUntickedFolders.Select(Tidy).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        LibraryExpanded = LibraryExpanded.Select(x => x.LastIndexOf('|') is >= 0 and var at ? Tidy(x[..at]) + x[at..] : x)
                                         .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (LibraryScope.StartsWith("folder:", StringComparison.Ordinal)) LibraryScope = "folder:" + Tidy(LibraryScope[7..]);
    }

    public void Save()
    {
        // written whole to a side file first, then put in place: a save cut off half-way never leaves a broken settings file
        var text = JsonSerializer.Serialize(this, Json);
        lock (SaveLock)
        {
            RadioPlayer.Core.Services.SafeFile.Write(FilePath, text);
        }
    }
}

/// <summary>A YouTube live channel (Settings › YouTube): its live page and the name it is listed by.</summary>
public sealed class YouTubeChannel
{
    /// <summary>https://www.youtube.com/@name/live (or /channel/UC…/live): rebuilt from the checked parts.</summary>
    public string Url { get; set; } = "";
    public string Name { get; set; } = "";
}
