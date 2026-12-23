## What's new in 1.1.4

More of your songs and schedules on the screen, for Windows and Mac. Players with 1.1.1 or later find this version by themselves
(Settings › Updates) and install it when they are closed.

**Library folders**
- The folders are a tree now, with the folders inside them and the number of songs in each, as in BK Audio Player.
- A folder you add shows its subfolders as soon as its files are found, and its songs are read at once; the first songs appear while
  the rest is still being read. A folder taken out stops being read.
- **Mac:** a folder is no longer listed twice because of a "/" at its end, and the player says so when macOS does not let it read a folder.

**More room**
- The number of songs, with their average length, stands beside "Library folders", and "Colour by" beside "Add to playlist": the
  song list gets those rows.
- Help lines are behind a small ⓘ beside the title: point at it, or click it. Warnings and counts stay on the screen.
- The playlist's buttons fit in one row, the jingle pads fill their box, and Favourites, Recent and Most played have their search box
  beside the title. Settings pages are shorter.
- Without a day log, the list of schedules has the whole Scheduler tab.

**Easier to read**
- Small letters are brighter in every theme, and counts have a light colour of their own.

**Scheduler list**
- Play, Edit and Delete show in each row without scrolling sideways in a full-size window. "Next" says "18:30" for today and
  "Thu 07:00" for another day.
- **Windows:** the small arrow that opens a schedule's details is visible again, and text boxes are no longer higher than needed.

## New in 1.1.3

A large round of fixes, for Windows and Mac. Players with 1.1.0 did not start; those with 1.1.1 or 1.1.2 find this version by
themselves (Settings › Updates) and install it when they are closed.

**On air**
- If the sound card is unplugged or switched off, the player says so in red, the song waits where it was, and the card is used again
  when it is back. A chosen card that is missing when the player starts stays chosen; the default card is used meanwhile.
- Songs started at the moment another one ends can no longer freeze the player.
- A song started by hand is followed by the song after it, and a song taken out of the playlist is no longer played next.
- Dragging the seek bar no longer stops a live stream.
- Start times count fades, silences, parts of songs, stops and the playing speed.

**Scheduler and Auto program**
- A schedule plays even if an earlier one was stopped by hand; "fade before" works for times just after midnight and never plays the
  scheduled song twice.
- Songs that must rest several days really rest that long, songs still to play today count when tomorrow is made, and tomorrow's
  program does not start before midnight.

**Your data**
- A damaged schedule, clock, jingle or settings file is kept aside, the last good copy is used where there is one, and the player tells you.
- A damaged backup is refused, and a restore that fails half way puts the old data back.
- The library can be scanned without holding up the songs on air.

**Windows and lists**
- The calendar, the jingle pads, buttons under the mouse and small labels are readable in the light and dark themes.
- Long tick-box texts go on in the next line, and narrow playlists keep their start times and lengths.
- **Mac:** the start times in the playlist are shown again, and playlists written on Windows with songs in subfolders are read.

## Fixed in 1.1.2

- The big clock at the top left now gets smaller when its card is narrow, instead of being cut off (for example "15:30:" without the
  seconds, next to the station's name and logo). At its normal width it stays as it was.

## Fixed in 1.1.1

- **Fixed: version 1.1.0 did not start.** No window appeared: on Windows the player stayed running out of sight, on the Mac it
  closed at once. If you installed 1.1.0 on Windows, first end every **RadioPlayer** in Task Manager (or restart Windows), then run
  this Setup. Your settings, library, playlists, schedules and logs were not touched.
- If the player ever cannot start, it now says why and closes, instead of running on without a window.

## New in 1.1.0

- **A new Scheduler**, with every option of BK Audio Player's:
  - A schedule plays songs you choose, songs from a folder in turn (none repeats until the whole folder has played), or stops the music.
  - Add songs from the library, a playlist, a YouTube video, playlist or live channel, the song playing now, or files. Songs on a
    network drive or USB stick are copied to this computer, so they play even when that drive is away.
  - As many start times as you like, each with an optional "until" time: every day, today only, one date, or chosen days of the week.
  - Play on another sound card with its own volume. Start at its time (fading the music out, optionally a few seconds early), when the
    playing song ends, or over the music. Afterwards go back to the interrupted song, go to the next song, or stop; or replace the playlist.
  - A warning when two schedules overlap.
  - "Coming up — next hour" above the playlist shows what is about to play, in amber. Skip one time, all of today or a single song, and
    undo it; for a folder, ask for different songs. Scheduled songs show in amber in the playlist and on the Timeline.
  - Each schedule opens into a plain-words description, with Play now, Edit, Delete and an on/off tick. "Scheduler on" turns them all
    off at once. A "Playing scheduled … Stop" box shows while a schedule plays.
  - History: every schedule that played and each song it played, with Find and export for Excel.
  - Settings › Scheduler: on or off, a summary, the overlap warning, and the folder of copied songs.
- **Your station's logo and name:** choose a picture in **Settings › Station & look › Station logo**. The logo and the station name show
  at the top left of the player and at the top of the Log tab. **Log › Save as report…** turns the day's Player log or Songs log into a
  page with your logo and name, ready to print or save as a PDF.
- **Updates by themselves:** the player looks for a new version on this page when it starts and every 6 hours, downloads it, and
  installs it **when you close the player**. It never interrupts the broadcast on its own. **Settings › Updates › Install now** closes the
  player, installs, and opens it again. Both can be turned off in Settings › Updates. (This works from 1.1.0 on: install 1.1.0 itself
  by hand.)
- **Operator lock:** a PIN of 4 to 8 digits for Settings and, as you tick, the Scheduler, Auto program, recording schedules and moving
  boxes. Everything that plays the station stays free. The padlock in the top bar locks it again at once.
- **New "Console" theme:** near-black, with bright green for what is on and playing. It is the theme of new installs; pick it in
  Settings › Station & look › Theme.
- **On-air box as a player deck:** a big elapsed-time clock, the time remaining in amber, and the waveform with a playhead between
  the elapsed and total time.
- The recording sign in the top bar no longer squeezes the AUTO button.

## Downloads

- **Windows (64-bit), installer:** `RadioStationConsole-…-windows-x64-setup.exe` — run it and follow the steps. It installs for your
  Windows user only (no administrator rights needed) into `%LOCALAPPDATA%\Programs\Radio Station Console`, adds a Start menu shortcut
  (and a desktop shortcut if you tick it), and puts **Radio Station Console** in **Settings › Apps**, where Uninstall removes it.
  To update by hand, run the new Setup over the old one. Close the player first: Setup will not replace a player that is running.
- **Windows (64-bit), no install:** `RadioStationConsole-…-windows-x64.zip` — unzip it anywhere and run `RadioPlayer.exe`.
- **Mac (Apple Silicon: M1 and newer):** `RadioStationConsole-…-mac-arm64.dmg` — open it and drag **Radio Station Console** onto **Applications**.

### Running Setup the first time on Windows

Setup is not signed with a code-signing certificate, so Windows may show **“Windows protected your PC”**. Press **More info**, then
**Run anyway**. (If the browser marks the download as unusual, choose **Keep**.)

### Opening the Mac app the first time

The Mac app is not signed with an Apple Developer ID, so macOS stops it the first time with a warning that it cannot check the developer.

1. Open **Radio Station Console** from Applications once (macOS shows the warning; press **Done** / **Cancel**).
2. Open **System Settings › Privacy & Security**, scroll down to the message about Radio Station Console and press **Open Anyway**, then confirm.

From then on it opens normally. (Alternatively, in Terminal: `xattr -dr com.apple.quarantine "/Applications/Radio Station Console.app"`.)

The first time you record, macOS asks to allow the microphone; allow it for the Recorder to work.

### Your data

- Windows: `%APPDATA%\RadioPlayer`
- Mac: `~/Library/Application Support/RadioPlayer`

Settings, the library, clocks and logs stay there when you update; a new version just replaces the program.
