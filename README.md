# Radio Station Console

A radio automation program for Windows and Mac. The window title reads **Radio Station Console (Your Station)**: the part in brackets is your own name for the station (Settings, Station & look).

Built with .NET 8: WPF and NAudio on Windows, Avalonia and CoreAudio on a Mac. All code here is original; RadioBOSS and Jazler SOHO were only studied for their feature set, and the remote control, themes and several settings follow the author's own BK Audio Player.

## Download

Ready-made copies are on the [Releases](../../releases) page:

- **Windows (64-bit):** `RadioStationConsole-<version>-windows-x64-setup.exe`. Run it: it installs for your Windows user (no administrator
  rights), adds Start menu and desktop shortcuts and an Uninstall entry in Settings › Apps. Setup is not code-signed, so Windows may say
  “Windows protected your PC”: press **More info › Run anyway**. Without installing: `RadioStationConsole-<version>-windows-x64.zip`,
  unzip it anywhere and run `RadioPlayer.exe`.
- **Mac (Apple Silicon, M1 and newer):** `RadioStationConsole-<version>-mac-arm64.dmg`. Open it and drag **Radio Station Console** onto **Applications**.
  The Mac app is not signed with an Apple Developer ID, so macOS stops it the first time: open it once, then go to
  **System Settings › Privacy & Security**, press **Open Anyway** and confirm. After that it opens normally.

From version 1.1.0 on, the player updates itself from that page: it looks for a new version when it starts and every 6 hours, downloads
it, and installs it when you close the player (never while it plays by itself). Settings › Updates has **Install now** and the switches.

## Run it (from the source)

```powershell
dotnet run --project src\RadioPlayer
```

Update the copy installed on this PC (`%LOCALAPPDATA%\Programs\Radio Station Console`) after a change; close the player first. Your data is not touched:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "D:\Projects\Radio Player\tools\Update-Install.ps1"
```

Run the tests:

```powershell
dotnet test
```

## The main window

- **Top strip:** the clock with the next timed event, the last track, the **On-air card**, the track coming up next, the **AUTO** button (its tip says what auto mode is doing), the remote control button (green when it is on), show / hide, and the **Settings** button (Ctrl+,). The station name is in the window title. The strip is elastic: drag the gap between two cards to resize them, drag just under the strip to make it taller or lower, double-click a gap to put the sizes back (the sizes are saved; Lock the layout stops it).
- **On-air card:** a red dot and ON AIR (yellow PAUSED, grey STOPPED), where the song was picked from on the right ("AUTO · clock “Telugu Hits” · Songs", "Library · folder “…”", "Scheduler · …", "YouTube"…), the title with artist · album (year), the song's own waveform filling up as it plays (read from the file at low priority), and the times with the end time, file type and bit rate.
- **Three boxes:** box 1 and box 2 hold tabs (Jingles, Scheduler, Ads, Timeline, Log, Library, Favourites, Recent, Most played, YouTube); the player box holds the on-air playlist with the player buttons, a next-hour strip and the sound card row under it. Beside the playlist, on its right, the level meters stand tall (L and R, lit green, amber from -18 dB, red from -9 dB, with a dB scale and a peak mark) with an upright volume fader and mute button under them; Settings › Layout puts the meters, the volume or both back in the player bar instead.
  - Drag a box by its handle onto another box to swap them, and drag the gap between two boxes to make them wider or narrower.
  - Drag a tab into the other box to move it there.
  - The **⋯** button of each box lists its tabs (show, hide, or move a tab here), moves the box left or right, locks the layout (no dragging or resizing while on air) and resets it. In the player box it shows or hides the player parts.
  - Settings, Layout & show/hide has the same choices in one page. Everything is saved.
- **Player bar (under the playlist), as in BK Audio Player:** album-art colour, title, **Stop at…** (stop the music at one or more times of day, once or every day, silent at the time or fading from it), format tag, favourite heart, level meters (when placed in the player bar); the time bar drawn as the song's waveform, as on the On-air card (the played part bright, click or drag to jump; click the time left to switch: left / played and total / total); Shuffle, Loop all, Loop one, Stop after each song, Clear at end, Remove played; Previous, Stop, Play, **Fade** with its fade-time box beside it (the default in yellow), Next; **Between songs** (crossfade or seconds of silence), **Announcement** (lowers the music while someone speaks), mute and volume (when placed in the player bar); under them the playing sound card (with a refresh button) and, on the line below, the pre-listen sound card, with **speed** (0.5x-2x, the pitch stays) and the sleep timer (also "After this song") beside them. On a narrow player box the words beside the mode buttons go first, then the side groups take their own width, then the transport buttons get a line of their own (nothing wraps or overlaps). Keys: S shuffle, M mute, F favourite, A announcement, Shift+K clear at end. Every part can be hidden.
- **Playlist:** drag songs up and down to change the order (several at once: select them, then drag), and drop songs from the Library or Explorer between two rows. Right-click a song (or the selected songs) for BK Audio Player's menu: Play, Play next, Move to top / bottom, **Play at a specific time…**, **Play only part of it…**, **Wait after this song…** (for a time, until a time of day, or until the next set time; or stop after it), Pre-listen, favourites, Show in Explorer, Remove. The Timing column shows what is set. With several songs selected a bar offers Play next, Top, Bottom and Remove. Undo (Ctrl+Z) puts back songs just removed. The tools button: remove duplicates, remove played, shuffle once, sort by name or folder, reverse.
- **Column headers:** right-click the header of any list (playlist, Library, Scheduler, YouTube, the Auto program day log) to tick the columns you want.
- **Library tab:** the folder tree, as in BK Audio Player: each music folder with its subfolders (the arrow opens them) and how many songs each holds. Click a folder to see only its songs (click it again, or the "in … ✕" chip, for all). The tick leaves a folder's songs out. Drag a folder to the playlist; right-click for Play all, Add all, Play all next, Browse, Open in Explorer, Rescan and Remove from library. Under it the songs and the search box.
- **Favourites, Recent and Most played tabs:** each lists its songs (the favourites; the last played first; the most played first) with a box to find a song. Double-click or drag songs into the playlist, or use Add to playlist, Play next, Pre-listen and Add to / Remove from favourites (also on right-click, with Show in Explorer and, for favourites, Clear all). The lists follow along as songs play and favourites change. Like every tab they can be moved to the other box or hidden.
- **Settings window:** Station & look, Sound cards, Playback (loop, stop after each, clear at end, remove played, fade-out length, between songs, the Announcement button), Jingles & carts, Auto program, Library & YouTube, Remote control, Keyboard, Start-up & sleep, Backup, Exit protection, Layout, Show / hide (every control and every list column, with tick boxes).

## What it does

| Area | Features |
|---|---|
| Playlist | Add files / folders / M3U, drag to reorder (also several songs), drop between rows, shuffle, save and load M3U, auto-restore on start. Estimated start time for every upcoming track. Loop all / loop one, stop after each, clear at end, remove played. Per song: play at a set time, play only part, wait or stop after it. Undo of removals. |
| Playback | Equal-power **crossfade** (0-12 s) or seconds of silence between songs, gapless at 0 s, **Skip silence** (Settings › Playback: a song starts at its first sound and the next one starts when its last sound has ended; quieter than -50 dB counts as silence, each file is measured once, ads always play whole), pause with fade, seek, Fade (fade-out and stop, its length chosen beside it), mute, announcement ducking, speed 0.5x-2x with the pitch kept, stop at a time of day. MP3, WAV, FLAC, OGG, M4A/AAC, WMA. Choose the sound card. |
| Library (Jazler style) | Categories per kind of track (songs, jingles, sweepers, voice tracks), per-track scheduling properties (enabled, availability dates, time blocks, least repetition, linked artists, bookmark), mass import by folder / subfolder / genre tag, mass change, play history, search and filters. |
| Auto program (Jazler style) | **Clocks** (hourly templates of slots with rules), a **7 x 24 week grid** painted with clocks by the hour, half hour or 15 minutes, **programs from any minute to any minute** (8:05 to 8:25) that start exactly on time, date overrides, **day logs** created from them with artist separation, next-day separation and automatic rest times, a creation log and a list of every rule that had to be relaxed. **AUTO** mode plays the day log, keeps 20 minutes queued, joins the log at the current time after a restart and rolls over at midnight. When a clock or the week changes while AUTO is on, the hours to come are planned again by themselves. A day log holds only the times that were given a clock. A **default folder** plays whenever no clock runs, chosen live while AUTO is on and not written in the day log, so AUTO is never silent. The Timeline and the next-hour strip show AUTO's planned songs with their times. Beside each song the Timeline says what it plays for (“Clock: Morning”, “Schedule: News”, “Default folder”), and above the on-air playlist stands the clock or schedule that is on air now. |
| Cart wall | 24 instant-play pads (F1-F12, Shift+F1-F12) over the music with ducking. |
| Scheduler | Schedules that play chosen songs (from the library, playlists, YouTube, the song playing now or files), songs from a folder in turn, or stop the music; any number of start times with an optional "until", every day, today, one date or chosen weekdays. Start at the time (with a fade, optionally early), after the current song or over the music; afterwards resume, go on or stop, or replace the playlist; another sound card and volume per schedule. Songs on network or USB drives are copied locally. Overlap warning, "Coming up — next hour" with skip and undo, amber scheduled songs in the playlist and Timeline, and a History with export. **Calendar…** shows all schedules by **week** (hours down the side, each block as long as it plays) or by **month** (the times of each day in short), with how many days and times each one plays; a double-click on an empty place makes a schedule there, on a block changes it, a right-click plays, skips or shows only that one |
| Ads (commercial spots) | One window per ad: company and agency, sound files (several versions play in turn; a start, an end and a volume for each), first and last day, days of the week and times ("8 times a day between 07:00 and 21:00" chosen for you, or clicked in a table of quarter hours). Ads of the same time make one **break** by themselves, with an opening and a closing jingle; it waits for the end of the song (or plays exactly at its time), before a schedule of the same time, and nothing is mixed into an ad. A missed play is made up later the same day. **Today's breaks** shows what played, what was missed and why, and what is to come (skip, undo, play now). The **report** has a version for the company (plays, days and times, with your logo and a line to sign) and one for the station (also planned, missed, cut short, made up), to print, save as PDF or open in Excel. **Fields**: tick what the ad window and the report show, add fields of your own, delete the ones you don't need. |
| Pre-listen | A second sound card for headphones: audition a library track without putting it on air. If that card is unplugged it stays silent and never falls back to the on-air card. Test beep for both cards. |
| Remote control | Phone or tablet page over Wi-Fi (play, pause, next, volume, queue, library search, AUTO), with a key, a QR code and live updates. BK Audio Player compatible `/api` commands. Off until you turn it on. |
| YouTube | Search YouTube or paste a video or playlist link, then add songs to the playlist, play them next, or save them into the library. Each song is saved as an MP3 first (so it plays, crossfades and logs like any file), in a cache that trims itself and never deletes queued songs. Uses yt-dlp and ffmpeg. |
| Themes | Console (near-black with bright green, the default), Radio (dark green), Midnight, Studio, Serene (light), Serene dark. Switch live in Settings. |
| Station logo and name | A picture of your station's logo (Settings › Station & look) shows with the station name at the top left of the player and at the top of the Log tab, and on log reports. **Logo size** makes the box at the top left wider or narrower (up to 250%); you can also drag the line at the right of the box in the player, and a double-click on that line gives the automatic size again. The logo and the name fit themselves in the box: in a narrow box the name goes on two lines, and a wide box makes the logo bigger and the top strip taller. The logo is kept in the data folder and in backups. |
| Show / hide | Every button, slider, line and card can be hidden: right-click it and choose Hide, or Settings, Layout & show/hide. Tabs are hidden from the ⋯ menu of their box. Ctrl+Shift+H opens the list from anywhere. "Simple view" keeps only the essentials. |
| Operator lock | A PIN of 4 to 8 digits for Settings and, as ticked, the Scheduler, Auto program, recording schedules and the layout. The on-air volume has its own small padlock beside the speaker: locked, nobody can change or mute it (also not from the phone) until the PIN is typed. Everything that plays the station stays free; it stays open a few minutes after the PIN, and the padlock in the top bar locks it at once. |
| Exit protection | With an exit code set, the player cannot be closed (X, Alt+F4, taskbar, Windows shutdown) until the code is typed. Wrong codes lock out for a while. |
| Unattended station | Start with Windows, switch AUTO on at start, start playing at start. Sleep timer. |
| Keyboard | Media keys and Ctrl+Alt+Shift+Space / Left / Right / Up / Down work when the player is not in front; Ctrl+Space and friends inside the player, Ctrl+, opens Settings. |
| Backup | One file with settings, library, clocks, week, cart wall, events and day logs. A restore takes effect at the next start and keeps what it replaced. |
| Broadcast | Two daily logs in the Log tab (any earlier day can be picked; right-click a line to play it again, show it in Explorer or copy its path): the **Player log** (`yyyy-MM-dd.csv`: everything — songs with where they were picked from, jingles, buttons pressed, the system) and the **Songs log** (`yyyy-MM-dd songs.csv`, opens in Excel: start and end time, how long it played, title, artist, where it was picked from, the full path, and whether it played to the end). **Save as report…** makes the shown log a page with the station's logo and name, to print or save as a PDF. Now-playing text file with a custom format, level meters. |
| Updates | Looks for a new version on the GitHub releases page (at the start, then every 6 hours), downloads it and checks its size and SHA-256, and installs it when the player is closed, or at once with Install now (the player then opens again). Never while it plays by itself. Can be turned off in Settings › Updates. |

### About the exit code

The code is stored only as a salted hash. It stops the usual ways of closing the program, but nothing in a normal program can stop Task Manager from ending it, or a power cut. If the code is lost: end the task in Task Manager and delete the `ExitCodeHash` line from `settings.json` in the data folder.

### About the remote control

Anyone who has the link can control the player, so keep it private; "New key" makes a new link and locks out the old ones. The first time it is switched on with network access, Windows asks to allow the program: choose Private networks. The remote needs the ASP.NET Core 8 runtime (included with the .NET 8 SDK; a published, self-contained build carries it).

### About YouTube

The YouTube tab needs two free tools that are not shipped with the player. **yt-dlp**: Settings, Library & YouTube, Install yt-dlp downloads it from the official yt-dlp GitHub release page, checks it against the checksum published with that release, and saves it in the `tools` folder of the data folder; nothing is downloaded until you press the button and confirm. **ffmpeg** (needed to make MP3 files): install it yourself and put `ffmpeg.exe` in the same `tools` folder or on the PATH. Some videos also need a JavaScript runtime (deno or node) on the PATH. "Use cookies from" lets yt-dlp use a browser's YouTube sign-in for age-restricted videos; leave it on "Nobody" otherwise.
Save only material you have the right to broadcast. Live streams, premieres and private or removed videos are skipped. Downloaded songs live in `YouTubeCache` and are removed oldest first when the folder passes the size you choose (default 2 GB) or after 30 days unused; songs in the playlist are never removed. "Save to library…" copies the songs into a folder of your choice so they stay.

## Logo

The app's logo (a white microphone with sound waves and the star of light on a blue tile, drawn sharp at every size) is the program's icon: the window, the taskbar, Alt+Tab and the Start menu and desktop shortcuts. It is also on the phone remote page (beside the title, as the browser tab icon and as the home-screen icon on a phone) and on Settings › About, which also shows the version and opens the data folder. It is drawn from shapes by `tools/LogoMaker`, which writes `assets/app.ico` and the PNG sizes (see `assets/README.md`).
Your own station's logo is separate: Settings › Station & look › Station logo (see the table above).

## Where data lives

`%APPDATA%\RadioPlayer` on Windows, `~/Library/Application Support/RadioPlayer` on a Mac: settings, library database, clocks and week (`program.json`), day logs (`Schedules`), cart wall, timed events, ads (`ads.json`) and what was played of them (`Ads log`), play logs, last playlist, the station logo (`station-logo.png`), `tools` (yt-dlp), `YouTubeCache`,
`Updates` (a downloaded new version, until it is installed).
Set the `RADIOPLAYER_DATA` environment variable to use a different folder (portable use, demos, tests).

## Code layout

```
src/RadioPlayer.Core          audio engine, playlist, library, scheduler, remote server (no UI, tested)
src/RadioPlayer               Windows user interface (WPF)
src/RadioPlayer.WindowsAudio  Windows sound output and recording (NAudio / WASAPI)
src/RadioPlayer.Avalonia      Mac user interface (Avalonia): the same windows, options and wording as the WPF one
src/RadioPlayer.MacAudio      Mac sound output and recording (CoreAudio / AudioToolbox)
tools/Update-Install.ps1      build and copy over the installed copy (Windows)
tools/windows/                the Windows Setup.exe (Inno Setup script)
tools/mac/                    turn the published Mac app into a .app bundle and a .dmg
.github/workflows/release.yml builds the Windows Setup.exe and zip and the Mac dmg, and publishes a release when a v* tag is pushed
assets/                the logo: the icon and large PNGs (tools/LogoMaker draws them)
tests/                 xUnit tests; the engine is tested by pulling audio without a sound card
```

## Mac version

The Mac app is the same program as the Windows one: the same engine (`RadioPlayer.Core`), with its own window code (Avalonia) and its own
sound code (CoreAudio). It runs on Apple Silicon Macs (macOS 12 or newer). Differences:

- Shortcuts use ⌘ where Windows uses Ctrl.
- Recording writes MP3, WAV or FLAC. macOS has no MP3 encoder, so the player brings its own.
- Sound cards are chosen the same way; a card that is unplugged stops its output (it never moves to another card on its own).
- "Start with Windows" becomes "Open at login" (a Login Item in `~/Library/LaunchAgents`).
- Global media keys/hotkeys are not available.

Build it on a Mac (needs the .NET 8 SDK):

```bash
dotnet publish src/RadioPlayer.Avalonia -c Release -r osx-arm64 --self-contained true -o out/mac
bash tools/mac/make-app.sh out/mac 1.0.0 dist
```

On Windows, `src/RadioPlayer.Avalonia` compiles too (with the Windows sound code), which is how its code is checked without a Mac.

## Roadmap

1. Streaming: Icecast / Shoutcast encoder, microphone input with auto-ducking, now-playing metadata push.
2. Intro / outro / hook points and AutoCue, per-track mix points.
3. Voice tracks, time announcements, spots / ads scheduler with priorities.
4. Reports and exports, users and permissions.
5. DSP: equalizer, compressor, AGC, normalize / ReplayGain.
