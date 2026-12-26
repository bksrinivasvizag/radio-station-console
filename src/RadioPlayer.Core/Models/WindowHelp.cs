namespace RadioPlayer.Core.Models;

/// <summary>
/// The help words of each sub-window (the ⓘ in its corner): what can be done in the window, and how each of its options works.
/// One item per line, read by <see cref="HelpLine.Parse"/>: "# Heading", "**Name on screen** — what it does.", anything else is a
/// paragraph. The same words serve Windows and the Mac, so every name is the one both apps show, and shortcuts are written "Ctrl + X".
/// </summary>
public static class WindowHelp
{
    public const string AutoProgram = "autoprogram";
    public const string AutoBackup = "autobackup";
    public const string ChooseCategory = "choosecategory";
    public const string ChooseFolder = "choosefolder";
    public const string DatabaseFolder = "databasefolder";
    public const string AddSongs = "addsongs";
    public const string PutInCategory = "putincategory";
    public const string FromDatabase = "fromdatabase";
    public const string FromDatabaseLine = "fromdatabaseline";
    public const string Code = "code";
    public const string CodeSet = "codeset";
    public const string OperatorLock = "operatorlock";
    public const string Schedule = "schedule";
    public const string Import = "import";
    public const string EditTrack = "edittrack";
    public const string EditTracks = "edittracks";
    public const string SetList = "setlist";
    public const string FolderOptions = "folderoptions";
    public const string Settings = "settings";
    public const string Recorder = "recorder";
    public const string RecSchedules = "recschedules";
    public const string RecSchedule = "recschedule";
    public const string Recorders = "recorders";
    public const string RecorderSettings = "recordersettings";
    public const string RemoteQr = "remoteqr";
    public const string ScheduleLog = "schedulelog";
    public const string ScheduleCalendar = "schedulecalendar";
    public const string SongTiming = "songtiming";
    public const string StopAt = "stopat";
    public const string ShowHide = "showhide";
    public const string Prompt = "prompt";
    public const string Ads = "ads";
    public const string Ad = "ad";
    public const string AdSound = "adsound";
    public const string AdBreaks = "adbreaks";
    public const string AdReport = "adreport";
    public const string AdCompanies = "adcompanies";
    public const string AdSettings = "adsettings";

    /// <summary>The words of a window ("" for a key without words).</summary>
    public static string For(string key) => Texts.TryGetValue(key, out var t) ? t : "";

    public static IReadOnlyDictionary<string, string> All => Texts;

    private static readonly Dictionary<string, string> Texts = new()
    {
        [AutoProgram] = """
            Auto program chooses the music for you. You describe a plan once, say when to use it, and it makes a list of songs for the whole day.
            # What you can do
            1. In Database, make your own categories and put songs, jingles, sweepers and voice tracks into them.
            2. In Clocks, make a clock: a plan of what plays, line by line. Each line chooses from the database or from a folder.
            3. In Week, say when each clock plays: in whole hours, half hours, or from any time to any time.
            4. In Day log, press Create day and look at the result.
            5. Switch AUTO on in the main window: it plays the log of today. If today has no log yet, AUTO makes it.
            Changes are saved by themselves. The line at the bottom of the window says what was done.
            Auto program can also stand in the main window, beside the playlist: press ⋯ at the top of a box and choose Auto program. The arrow in the corner of that tab opens it in its big window. When you close the big window, it is back in the tab.
            # Day log
            The day log is the list of songs for one day, each with its time. Type a date as yyyy-mm-dd and press Enter. A wrong date becomes today.
            The arrows beside the date go one day back or one day on.
            **Today** — shows the log of today.
            **Create day** — makes the log of this day from the clocks of the week, only for the times you gave a clock. The other times stay empty. It asks before it replaces a log. You need at least one clock.
            At a time without a clock, AUTO plays from the default folder (page Week). It chooses those songs while it is on, so they are not in the day log.
            **Re-create from this hour** — only for today. It keeps the songs before the current hour and makes the rest again. Press it when you want other songs.
            When you change the week or a clock while AUTO is on, the hours still to come are planned again by themselves, some seconds later. The hour or program that runs already stays as it is.
            **Load into playlist…** — puts the songs of this log into the playlist. For today, only songs that are not over yet. Missing files are left out.
            **Replace the playlist** — asked after Load into playlist: the playlist is emptied first.
            **Add to the end** — asked after Load into playlist: the songs go after what is there.
            **Delete log** — deletes the log of this day. It asks first.
            **Clean up old logs…** — deletes logs older than a number of days. It offers 30. An empty box or 0 deletes nothing.
            **Note** — “on time”: a program starts here exactly at its time. “cut”: this song fades out because the next program starts. “relaxed”: no song kept every rule, so a rule was loosened.
            **Creation log** — how the log was made, step by step.
            **Problems** — what did not work well, and how many such lines there are.
            # Database
            You make the categories, and you give them their names. A category can have subcategories, and they can have their own, as deep as you need. Clocks, the playlist and schedules can use them. A category always counts with everything under it.
            1. Press + Category and type a name, for example Telugu.
            2. Press + Subcategory to make one inside it, for example Old, and again for one inside Old.
            3. Press Add songs… to put songs of your library into the chosen category by hand.
            **Songs, Jingles, Sweepers, Voice tracks** — four separate parts, each with its own categories. The number says how many tracks it has.
            **List** — songs only. Songs can be sorted in four ways: by type, language, mood and voice. One list is enough to begin with.
            The categories are on the left. The arrow opens a category. Click one to see its tracks on the right. Right-click it for a colour and to move it.
            **In no category** — tracks that are in no category of this list yet.
            **+ Category** — makes a main category. You type its name.
            **+ Subcategory** — makes a category inside the chosen one. You type its name.
            **Rename** — gives the chosen category another name. The clocks keep it.
            **Delete** — deletes the chosen category with its subcategories. It asks first. The tracks stay in the library, and no file is deleted.
            **Add songs…** — opens the songs of your library. Select some and add them to the chosen category. The window stays open for more.
            **Add a folder…** — fills a category with whole folders. The folders inside can become subcategories. Songs become jingles, sweepers or voice tracks when you add them there.
            **Add files…** — puts single audio files from the disk into the chosen category.
            **Look for new files** — reads the folder of this category again. A rescan in the Library does this too.
            **✕ beside a folder** — new files of this folder no longer come into this category. What is there stays.
            **Put in…** — puts the selected tracks into one or more categories, also new ones. Hold Ctrl or Shift to select several.
            **Take out** — takes the selected tracks out of the category. They stay in the library.
            **Back to songs** — for All jingles, sweepers or voice tracks: the selected ones count as songs again.
            **Add to playlist…** — puts the selected songs, or the chosen category, into the playlist of the main window. A category can be one row that plays some songs each time.
            # Clocks
            A clock is a plan of what plays, for an hour or for a program of any length. The list of clocks is on the left. The clock you click opens on the right.
            **New** — makes an empty clock.
            **Duplicate** — makes a copy of the clock, with its lines and with the category rules made only for it.
            **Delete** — deletes the clock. It asks first. Its hours in the week become empty, and its programs and its own rules are deleted too.
            **Name** — the name you see in the week and in the logs.
            **Colour** — the colour in the week grid, for example #3A6EA5.
            **Repeat the lines until the time is full** — ticked: after the last line it starts again at the first, until the hour or the program is over. Not ticked: each line plays once.
            **Lines, played in this order** — what plays. Click a line to change it below.
            **Add line** — adds a line at the end, of the same kind as the chosen line. It plays any track until you choose more below.
            **Duplicate line** — copies the chosen line with all its options and puts the copy right under it. Press it three times for three more.
            **Remove** — takes the chosen line out. The arrows beside it move the line up or down.
            **Kind** — songs, jingles, sweepers or voice tracks. Another kind clears the categories and the backup of the line.
            **Play** — what this line plays: a track from the database or a folder, any track, a track by an artist, one chosen track, or a playlist.
            **Choose from** — which tracks may play. There is a row for the categories and a row for the folders. A song has a row for each list you use.
            **Choose…** — opens the categories or the folders with their subfolders. Tick one or more. ✕ takes one off again.
            **Any** — this row does not matter. A row where nothing is chosen also means any.
            **One of** — the track must be in one of those you choose, or in something under it.
            **Not** — the track must be in none of those you choose.
            When you choose in more than one row, a track must fit all of them.
            Under the rows you read the choice as a sentence, how many tracks match, and how many can play when the clock runs next.
            **Artist** — type the name of the artist. Only for a line that plays an artist.
            **File** — the track that always plays on this line. Type its place or press Browse.
            **Playlist** — a playlist file (.m3u or .m3u8). Type its place or press Browse.
            **If none fits** — what to do when no track keeps all the rules.
            **Relax the rules step by step, then the backup** — the usual choice: it loosens the rules one by one, and uses the backup last.
            **Use the backup first, then relax the rules** — tries the backup before it loosens any rule.
            **Use the backup, never relax (else the line stays empty)** — the rules always hold. If the backup does not fit either, nothing plays on this line.
            **Backup** — what plays when nothing matches. Change opens a small window to choose it.
            **No backup** — takes the backup away.
            **Check** — tells you what is wrong with this clock.
            Rules are loosened in this order: the next-day distance, the artist distance, the category rules, then the rest time of the track.
            Never loosened: tracks that are not enabled, tracks AUTO may not pick, and tracks outside their dates or allowed hours.
            # Category rules
            Rules keep the music varied. They are for songs only.
            **+ Add a rule** — choose one of the two kinds of rule.
            **Never more than … in a row** — for example, never more than 2 slow songs in a row. Type a number from 1 to 50 and choose the value.
            **Never … right after …** — for example, never a sad song right after a festival song. Choose both values.
            **A jingle in between cancels it** — ticked: a jingle, sweeper or voice track between two songs starts the count again.
            **Unbreakable** — this rule is never loosened. If no song keeps it, the backup of the line plays, or nothing.
            **Applies to** — all clocks, or only one clock.
            The ✕ at the right of a rule deletes it.
            # Week
            Click a clock at the top, then click or drag over the hours. Click an hour number to fill that hour on every day.
            Click the name of a day to fill the whole day. Where there is no clock, the day log stays empty. While AUTO is on, the default folder plays there; without one there is silence.
            **When no clock runs, play from** — the default folder. AUTO plays its songs whenever no clock is planned, and when a clock has nothing more to play, until the next clock starts. So AUTO is never silent. These songs are not in the day log. ✕ takes it off.
            **Empty** — choose this instead of a clock to clear what you paint over.
            **Paint by: 1 hour, 30 min, 15 min** — how finely you paint. For a program from 8:00 to 8:30, choose 30 min and drag over that half, also over several days at once.
            **Programs at any time** — a clock from any minute to any minute, for example 8:05 to 8:25. A program wins over the hours under it. Of two programs at the same time, the one that started last plays, then the other goes on.
            Choose the days, type the two times, choose the clock and press Add program. An end before the start means the next day.
            **Exactly on time** — ticked: the program starts at its time, and the song before it fades out if it is not over. Not ticked: it starts when that song ends.
            **A schedule at the same time** — the schedule plays first. Then the clock begins with its first song. This is so for every clock.
            **Add program** — adds it to the list and to the grid.
            **Change** — click a program in the list or in the grid, change its days, times or clock below, then press Change.
            **Remove** — takes the chosen program or date out. Right-click a program in the grid to remove it on one day only.
            **Specific dates** — another clock for one date, for example a festival. It wins over the week. If two lines cover the same time, the later one in the list wins.
            Type the date as yyyy-mm-dd and the times as 8:05 or 17:30. 0:00 to 24:00 is the whole day.
            **(no programming)** — choose this instead of a clock to plan nothing in that time. With a default folder, its songs play then.
            **Add override** — adds the date to the list.
            While AUTO is on, a change counts for the hours still to come. For the hour that runs already, press Re-create from this hour on the Day log page.
            # Settings
            Each number is saved when you leave its box. A wrong number keeps the old one. Logs that are already made do not change.
            **Selection randomness** — 0 to 500, usual 0. 0 always takes the track that has rested longest. 5 takes any of the 5 that have rested longest.
            **Same artist apart (minutes)** — 0 to 1440, usual 45. Songs of one artist stay at least this far apart.
            **Linked artists apart (minutes)** — 0 to 1440, usual 20. The same, for artists you linked in the Edit track window.
            **Next-day separation (days)** — 0 to 14, usual 1. A song does not play near the same time on the next days. 0 is off.
            **Next-day window (± minutes)** — 1 to 720, usual 30. How near counts as “the same time”.
            **Automatic rest (fraction)** — 0 to 10, usual 0.5. Tracks without a rest time of their own rest for this part of the length of their category.
            The automatic rest is never less than half an hour and never more than 48 hours.
            **Keep this much queued (minutes)** — 1 to 240, usual 20. AUTO keeps the playlist filled this far ahead.
            **Gap action: skip when behind (minutes)** — 1 to 240, usual 5. If the playlist is later than the log by this much, AUTO skips songs to catch up.
            **Reshuffle the library order** — gives tracks with the same rest time a new random order.
            """,

        [AutoBackup] = """
            Choose what plays on this line when no track matches it.
            # The options
            There is a row for the categories of the database and a row for the folders. A song has a row for each list you use.
            **Choose…** — opens the categories or the folders. Tick one or more. ✕ takes one off again.
            **Any** — this row does not matter. If every row says Any, any track of the kind may play.
            **One of** — the track must be in one of those you choose, or in something under it.
            **Not** — the track must be in none of those you choose.
            The sentence at the bottom says what you have chosen.
            **OK** — keeps the backup.
            **Cancel** — closes the window. Nothing changes.
            """,

        [ChooseCategory] = """
            Choose the categories of the database that this row uses.
            # What you can do
            Tick one or more. The arrow opens a category and shows its subcategories. A ticked category counts with everything under it.
            The number at the right says how many tracks it has.
            **Search box** — type a part of a name. Two words find “Telugu › Old” with “tel old”.
            On the keyboard: the up and down arrows move, the right and left arrows open and close, Space ticks.
            **Open the database…** — closes this window and shows the Database tab, where you make categories and fill them.
            **OK** — uses what is ticked. With nothing ticked, the row does not matter.
            **Cancel** — closes the window. Nothing changes.
            """,

        [ChooseFolder] = """
            Choose the folders this row uses. Only files that are in the library can play.
            # What you can do
            Tick one or more. The arrow opens a folder and shows the folders in it. A ticked folder counts with everything under it.
            The number at the right says how many tracks of the library are in it.
            **Search box** — type a part of a name. Two words find “Telugu › Old” with “tel old”.
            On the keyboard: the up and down arrows move, the right and left arrows open and close, Space ticks.
            **Another folder…** — a folder that is not in the list. It also becomes a folder of the library, and its files are read.
            **OK** — uses what is ticked. With nothing ticked, the row does not matter.
            **Cancel** — closes the window. Nothing changes.
            """,

        [AddSongs] = """
            Put songs of your library into one category of the database by hand.
            # What you can do
            1. Choose a folder on the left, or search at the top.
            2. Select songs on the right. Hold Ctrl for several, or Shift for a whole block.
            3. Press the green button. The window stays open, so you can go on with the next songs.
            A double-click on a song adds it at once. A song can be in several categories.
            # The options
            **Search box** — type a part of a title or an artist. It looks only in the chosen folder.
            **Only songs in no … category yet** — hides the songs that already have a category in this list.
            **Close** — closes the window. The songs you added stay in the category.
            """,

        [PutInCategory] = """
            Put the selected tracks into one or more categories.
            # What you can do
            Tick the categories and press OK. The arrow opens a category and shows its subcategories.
            **Search box** — type a part of a name. Two words find “Telugu › Old” with “tel old”.
            **+ Category** — makes a main category. You type its name.
            **+ Subcategory** — makes a category inside the chosen one.
            **OK** — puts the tracks in. They stay in their other categories too.
            **Cancel** — closes the window. The tracks stay as they are.
            """,

        [FromDatabase] = """
            Put categories of the database into the playlist.
            # What you can do
            Tick one or more categories. A category counts with its subcategories. Each one becomes a row of the playlist.
            When the turn of a row comes, it plays some of its songs, and the playlist goes on. No song plays again before all the others have played.
            # The options
            **The first box** — which part of the database: songs, jingles, sweepers or voice tracks. You see it when more than one part has categories.
            **Search box** — type a part of a name.
            **Play** — how many songs a row plays each time, or all of them. “Every song as a row of its own” puts the songs in one by one.
            **Order** — at random, or by the name of the file.
            **Open the database…** — closes this window and shows the Database tab of Auto program.
            **OK** — adds the rows at the end of the playlist. Right-click a row to change it later.
            **Cancel** — closes the window. Nothing changes.
            """,

        [FromDatabaseLine] = """
            Put categories of the database into the running order of this schedule.
            # What you can do
            Tick one or more categories. A category counts with its subcategories. Each one becomes a line of the running order, like a folder.
            How many songs a line plays, and in which order, you choose on the line itself.
            # The options
            **The first box** — which part of the database: songs, jingles, sweepers or voice tracks. You see it when more than one part has categories.
            **Search box** — type a part of a name.
            **OK** — adds the lines.
            **Cancel** — closes the window. Nothing changes.
            """,

        [DatabaseFolder] = """
            Choose the folders that fill the database. Their files stay where they are on the disk.
            # What you can do
            Tick one or more folders. The arrow opens a folder and shows the folders in it. A ticked folder counts with everything under it.
            **Search box** — type a part of a name.
            **Another folder…** — a folder that is not in the list. It also becomes a folder of the library.
            # The options
            **Put them in** — the category you have chosen, a new subcategory of it for each folder, or a new category for each folder. New ones get the name of the folder.
            **Their subfolders** — they become subcategories on every level, only on the first level, or not at all.
            Files that are added to the folder later go to the same place when the library is read again.
            For jingles, sweepers and voice tracks: files that count as songs now become that kind.
            **OK** — puts the folders into the database.
            **Cancel** — closes the window. Nothing changes.
            """,

        [Code] = """
            The player asks for the exit code here: to close the player, to change the code, or to turn the exit lock off.
            # The options
            Type the code and press Enter. The letters stay hidden while you type.
            **Cancel** — closes this window. The player goes on as before.
            After 3 wrong tries you must wait 30 seconds. More wrong tries make the wait longer, up to 5 minutes.
            Every wrong try is written in the log. You set the code in Settings › Exit protection.
            """,

        [CodeSet] = """
            Set a code that is needed to close the player. It stops people from closing it by mistake.
            # The options
            In the first box, type the new code. It needs at least 4 characters.
            **Type it again** — the same code once more. Both boxes must be the same.
            **Set code** — saves the code. The exit lock is on from now.
            **Cancel** — closes the window. Nothing changes.
            Keep the code in a safe place. Without it, the player cannot be closed in the normal way.
            """,

        [OperatorLock] = """
            This part of the player is locked. Type the PIN to open it.
            # The options
            The PIN has 4 to 8 digits. The digits stay hidden while you type.
            **Unlock** — checks the PIN and opens the locked part. Enter does the same.
            **Cancel** — closes this window. The part stays locked.
            After 5 wrong tries you must wait 30 seconds. More wrong tries make the wait longer, up to 5 minutes.
            After the right PIN it stays open while you work, and for some minutes after. You choose how long in Settings › Operator lock.
            The padlock in the top bar locks at once. Playing music is never locked.
            The volume has its own small padlock beside the speaker. It opens with the same PIN, and stays open until you click it again.
            If the PIN is forgotten: Settings › Operator lock says what to do. Ask the person who set it.
            """,

        [Schedule] = """
            A schedule plays songs by itself at set times, or stops the music at a set time.
            # What you can do
            Build a list of songs and folders in the order you want, for example: 2 songs of one folder, 1 of another, then one song.
            Then choose the times, the days, how the songs start, and what happens after them.
            # The options
            **Name** — a name for you, up to 80 letters. Empty: the name of the first song or folder is used.
            **Songs and folders** — this schedule plays the lines of the list below.
            **Stop the music** — at its time the music fades out and stops. No songs are needed.
            # Songs
            The list can have up to 200 lines. The same song or folder can be in it more than once.
            The arrows on a line move it up or down. The × takes it out.
            A folder line has its own choices: how much of it plays each time, and in which order.
            **songs** — that many songs of the folder each time. Type 1 to 20. A new folder starts with 1.
            **minutes** — as many whole songs as fit in that time. Type 1 to 600; it starts with 10. Songs that are too long are left out.
            **all its songs** — the whole folder, in order of name.
            **at random** — the songs come in mixed order.
            **by name** — 1, 2, 3 and so on. Next time it goes on from where it stopped.
            No song of a folder plays again until all its songs have played, also those in its subfolders. New songs join in by themselves.
            The round arrow on a folder line starts this again: every song can play from now. It asks first, and works at once.
            A folder that cannot be read is left out, and the other lines play.
            **Each time play** — you see this when the list has 2 or more lines. It says which lines play at each time.
            **all, in this order** — the usual choice: line 1, then line 2, and so on.
            **all, the songs shuffled** — all the lines, with the songs in a new mixed order each time. A playlist or a whole folder stays together.
            **one line, in turn** — line 1 at the first time, line 2 at the next time, and so on.
            **one line, at random** — any one line, never the same one twice in a row.
            **Search the library to add songs…** — type 2 or more letters, then click a song. Enter adds the first one found.
            **Add folders…** — choose one or more folders on this computer. Each becomes a line.
            **Add files…** — choose songs on this computer, a network drive or a USB drive. Files already in the list are not added again.
            **Add a playlist…** — a playlist file (.m3u). It plays as the playlist is at that time.
            **Add a YouTube live channel…** — a channel from Settings › YouTube. You see this button only when you have saved a channel there.
            **Add the playing song** — adds the song on air now. A live stream cannot be added this way.
            **Add** — adds the YouTube link you pasted: a video, a playlist, or the live page of a channel. The place of a song or folder works too.
            Songs on a network or USB drive are copied to this computer, so they play even when that drive is not there.
            # Times
            **Start** — the time it plays, with 24 hours: 7:00, 07:00:30, 0700 or 070030.
            **until** — you can leave it empty. At this time the scheduled songs stop. A time before the start means the next day.
            **Add this time** — adds the time to the list; Enter does the same. Add as many as you need. The × on a time takes it out.
            The same start again replaces the old one. A time you typed but did not add is added when you save.
            If the player was closed at the time, it still plays up to 2 minutes late.
            With an “until” time it can start later, up to 30 seconds before the end. A YouTube live always needs an “until” time.
            # Play on
            **Every day** — it plays each day.
            **Today only** — it plays today and never again.
            **A date** — one day that you choose, today or later.
            **Selected days** — tick the days of the week. At least one is needed.
            # Sound card
            **Sound card** — the player's own sound output, where the music fades out, or another card, where the songs play beside the music.
            **Volume** — only for another card: 0 to 100, usual 80.
            # How it starts
            You see these choices only when it plays on the player's own sound output.
            **At its time — the music fades out** — the usual choice. The playing song fades out and the scheduled songs start.
            **When the playing song ends** — it waits for the song to finish, so it may start a little late.
            **Over the music (it goes quieter)** — like a jingle: the music goes down while it plays, then comes back.
            **Before its time, fade the playing song out — starting** — the fade begins 1 to 300 seconds before the time. The box starts with 10. The songs then start exactly on time. It has no effect with Replace the playlist.
            # After the scheduled songs
            **Go back to the interrupted song** — the usual choice: the song goes on from where it stopped.
            **Next song in the playlist** — the playlist goes on with its next song.
            **Stop** — nothing plays after them.
            If no music was playing before, nothing starts after them.
            **With AUTO on** — the music never stays off: after Stop, or a schedule that stops the music, AUTO goes on with its clock. If a clock has the same time as the schedule, the schedule plays first and then the clock begins.
            **Replace the playlist: the scheduled songs become the new playlist** — at its time the playlist is emptied, and the scheduled songs are put in and play.
            # Saving
            **This schedule is on** — not ticked: it stays in the list but does not play.
            **This schedule overlaps another one** — a warning when two schedules want the same sound card at the same time. Change a time, or save anyway.
            **Save anyway** — saves it with the overlap. The later songs normally wait until the songs of the first schedule have played.
            **Save** — saves the schedule. If something is missing or wrong, a message says what.
            **Cancel** — closes the window without saving. Esc does the same.
            Some of these parts can be hidden in Settings › Show / hide.
            """,

        [Import] = """
            Add a whole folder of songs, jingles, sweepers or voice tracks to the library, in four steps.
            # Folder
            Type the place of the folder, or press Browse. Its subfolders are included.
            **What are these files?** — songs, jingles, sweepers or voice tracks. Everything in this import gets this kind.
            # Files
            You see the new files (the first 500) and how many are in the library already.
            # Categories
            For each category list you choose how the new tracks get their value.
            **From the subfolder name** — the name of the subfolder becomes the value. New names are added to the list. Files directly in the folder stay empty.
            **Same for all** — every track gets the value you choose. You must choose one.
            **+ New value…** — makes a new value for the list.
            **From the genre tag** — uses the genre written in the file, if the list has that value. The others stay empty.
            **Leave empty** — no value now. You can add it later in the library.
            **AUTO may pick them** — ticked: Auto program can choose these tracks. Usually ticked.
            **Bookmark the new tracks, to find them quickly** — marks them, so you find them again easily. Usually not ticked.
            **Skip files already in the library** — ticked: those tracks stay as they are. Not ticked: their tags are read again, and their categories stay.
            # Import
            Read the summary, then press Import. It works in the background, and the Library shows how far it is.
            The folder also becomes a library folder.
            **Back** — goes one step back.
            **Next** — goes to the next step. In the last step this button is called Import.
            **Cancel** — closes the window. Nothing is added.
            """,

        [EditTrack] = """
            Change what the library knows about one track: its names, its categories, and when it may play.
            # The options
            **Title** — the name of the song. The boxes Artist, Album and Genre work the same way.
            **Year** — a number up to 9999, or empty.
            # Categories
            **Kind** — song, jingle, sweeper or voice track. Each kind has its own categories.
            **+ Add** — adds a value from this list. The ✕ on a value takes it off. A note says when the list has a limit.
            # Who may play it
            **Enabled** — not ticked: the track is frozen. It is grey in the library and AUTO never picks it.
            **AUTO may pick it** — not ticked: it plays only when you add it by hand.
            **Bookmarked** — marks the track, so you find it quickly.
            # Rest and limits
            **Change…** — opens the options below. Hide closes them again.
            **Rest after playing** — hours and days before AUTO may play it again. Whole numbers. 0 and 0 means automatic.
            **Dates (yyyy-mm-dd)** — AUTO plays it only between these dates, for example for a festival. An empty box means no limit.
            **Never at these times** — hours when AUTO must not play it. The list shows what is blocked.
            **Block** — tick the days, type the hours (from 0–23, to 1–24), then press this. If the end is smaller, it goes past midnight.
            **Remove** — takes the chosen time out of the list.
            **Linked artists** — artists that must not play close to this one. Put a comma between the names. It counts for all songs of this artist.
            **Comment** — a note for you.
            **Save** — saves the changes.
            **Cancel** — closes the window. Nothing changes.
            """,

        [EditTracks] = """
            Change many tracks at the same time. Only the ticked items change; everything else stays as it is.
            # The options
            When you choose a value, its box is ticked for you. Take the tick away to leave that item alone.
            **Kind** — song, jingle, sweeper or voice track. If you chose tracks of different kinds, tick this too, or their categories do not change.
            Each category list has its own row. Ticked and empty: the value is cleared.
            **replace theirs** — the new values take the place of the old ones.
            **add to theirs** — the new values are added to the old ones. The old ones come first if the list is full.
            **Enabled** — yes, or no (frozen). AUTO never picks a frozen track.
            **AUTO may pick them** — yes, or no: they play only when you add them by hand.
            **Bookmarked** — yes or no.
            **Rest after playing** — hours and days before AUTO may play the track again. 0 and 0 means automatic.
            **Apply** — makes the changes.
            **Cancel** — closes the window. Nothing changes.
            """,

        [SetList] = """
            Give all the selected songs a value from one category list.
            # The options
            Choose the value or values. If you leave it empty, the songs lose their value in this list.
            **replace theirs** — the new values take the place of the old ones.
            **add to theirs** — the new values are added to the old ones. The old ones come first if the list is full.
            You see these two choices only when a song may have more than one value from the list.
            **Apply** — makes the change for all the selected songs.
            **Cancel** — closes the window. Nothing changes.
            """,

        [FolderOptions] = """
            Choose how this folder plays when its turn comes in the playlist. The box at the bottom says what will happen.
            # The options
            **Use the defaults (Settings › Folders)** — ticked: the folder plays like all the others. Take the tick away to give it its own options.
            **When its turn comes, it plays** — how much of the folder plays each time.
            **A number of songs** — 1 to 200, usual 4.
            **As many as fit in a time** — 1 to 600 minutes, usual 10.
            **All its songs** — the whole folder.
            **Song length** — whole songs, or only a part of each.
            **Each song to its end** — the usual choice.
            **Each song at most** — 1 to 600 minutes, usual 3. Then the song fades out.
            **Order** — in which order the songs play.
            **At random** — mixed. This is the usual choice.
            **By name (1, 2, 3…)** — in order of the file names.
            **Songs that have played** — whether a song may come again soon.
            **Each song once, round by round** — the usual choice: no song plays again until all have played.
            **Chosen afresh each time (a song may come again)** — each turn chooses from all the songs.
            The next two options work only with “round by round”.
            **Songs added to the folder later** — new songs join the others in this round, or play first.
            **When every song has played** — a new round starts, or the folder is passed over until you start its round again.
            **After its songs** — the playlist goes on (usual), this folder plays again, or the music stops.
            **With its subfolders** — ticked: songs in the folders inside it play too. Usually ticked.
            An empty or wrong number keeps the number from before. A number that is too big becomes the biggest one allowed.
            **Start the round again…** — every song can play again from now. It asks first, and works at once, without Save.
            **Change the defaults…** — closes this window without saving and opens Settings › Folders.
            **Save** — saves the options of this folder.
            **Cancel** — closes the window. Nothing changes.
            """,

        [Settings] = """
            All the settings of the player. Choose a page on the left. Changes are saved by themselves; there is no Save button.
            # What you can do
            **Find a setting…** — type a word: only the pages with that word stay. Enter goes to the next place, Shift + Enter goes back.
            Ctrl + F goes to this box. Esc empties it. If it is empty, Esc closes the window.
            The ⓘ icons on the pages explain the options.
            # The pages
            **Station & look** — the name and logo of your station, how big the logo is, and the colours of the player.
            **Sound cards** — where the music on air plays, and where you listen before (headphones).
            **Playback** — repeat, stop after each song, skip silence, fades, crossfade or silence, the announcement button, and the now playing file.
            **Folders** — how a folder in the playlist plays: how many songs, and in which order.
            **Jingles & carts** — how quiet the music goes while a jingle plays.
            **Scheduler** — turns all schedules on or off, warns about overlaps, and keeps copies of songs from network and USB drives.
            **Auto program** — opens the Auto program window with the clocks, the week and the day logs.
            **Library** — the music folders, and how long a song that has played stays red in the list.
            **Categories** — the four category lists for songs, and the groups for jingles.
            **YouTube** — the YouTube tool, downloads, the save folder, live channels and sign-in.
            **Recording** — what is recorded, the format, the file name, the folder, the warnings and the recording schedules.
            **Remote control** — control the player from a phone on the same Wi-Fi.
            **Keyboard** — media keys, and shortcuts that also work when the player is not in front.
            **Start-up & sleep** — what happens when the computer or the player starts, and the sleep timer.
            **Backup** — save everything in one file, or bring it back from a file.
            **Operator lock** — a PIN for Settings and the other parts you tick.
            **Exit protection** — a code that is needed to close the player.
            **Layout** — where the boxes and tabs sit, and where the level meters and the volume are.
            **Show / hide** — choose which buttons, parts and list columns you see.
            **Updates** — look for a new version of the player and install it.
            **About** — the version, and the folder where your data is kept.
            """,

        [Recorder] = """
            The Recorder records from a microphone, a line input or a mixer, or it records what the player or a sound card plays.
            # What you can do
            Press Record to start and Stop and save to finish. The big clock shows how long it has recorded.
            If you close this window, a recording goes on. The red time at the top right of the player opens the window again.
            # The options
            **Record** — starts recording at once.
            **Pause** — stops recording for a moment, in the same file. The button is then called Resume: press it to go on.
            **Marker** — puts a mark at this moment. The M key does the same in this window. Sound editors such as Adobe Audition show the marks.
            **Stop at…** — the recording stops and is saved by itself. When a time is set, the button shows it.
            **After a length of time** — so many hours (0 to 23) and minutes (0 to 59) from now. It starts with 1 hour.
            **At a time of day** — for example 21:30. A time that has passed today means tomorrow.
            **Set** — uses this time.
            **Turn it off** — the recording no longer stops by itself.
            **Stop and save** — ends the recording and saves the file. It asks first; you can turn the question off in Settings › Recording.
            **Keep recording** — the answer when you do not want to stop.
            Pause, Marker and the two stop buttons work only while it records.
            The two bars, L and R, show how loud the sound comes in. Green and yellow are good. Red is too loud: turn the volume down.
            **Recording volume** — 0 to 200%. 100% is the sound as it comes in. Double-click it for 100%.
            **Settings** — opens Settings › Recording: what is recorded, the format, the folder and more.
            # After saving
            **Show in folder** — opens the folder with the new file.
            **Pre-listen** — plays the file on the pre-listen sound card, not on air.
            **Add to playlist** — puts the recording into the playlist.
            """,

        [Ads] = """
            Ads are commercial spots: their sound, from which day to which day, on which days and at what times. The player plays them by itself, and writes down what really played.
            # What you can do
            **New ad…** — makes an ad. Everything of it is in one window: company, sound, dates, days and times.
            **Today's breaks** — what played today, what was missed and why, and what is to come. Skip a break there, or play it now.
            **Report…** — what was really broadcast, for the company or for the station. Print it, save it as a PDF, or open it in Excel.
            **Companies (the two people)** — advertisers and agencies, with phone, e-mail and address.
            **The gear** — how a break comes in, its jingles, what happens with a missed play, and the fields of an ad.
            **On** — take the tick out and no ad plays. The times that pass are written down as missed.
            # Breaks
            Ads with the same time make one break by themselves. It opens and closes with the jingles you choose at the gear.
            As a rule the break waits for the end of the song on air. When a schedule has the same time, the ads play first, then the schedule.
            Ads never play over a song, and a song never plays over an ad.
            Two ads of one line of business do not stand side by side when there is another ad to put between them.
            # The list
            **Dates** — the first and the last day.
            **Today** — how many plays are done, of those planned today.
            **In all** — how many plays are done, of all from the first day to the last.
            **Status** — “On”, “3 days left”, “Waiting” (its first day is still to come), “Ended · report”, “Paused” or “Draft”. Red: it cannot play, and the words say why.
            Double-click an ad to open it. Click “Ended · report” for its report. Right-click for more: play it now, pause it, make a new ad like this one, delete it.
            A red line above the list says when a play was missed today. Click it to see which, and why.
            """,

        [Ad] = """
            One ad: who it is for, its sounds, and when it plays.
            # The fields
            **Title** — the name of the ad in the lists and on the report.
            **On, Paused, Draft** — only an ad that is on plays.
            The other fields are for your own use, and for the report. ▾ beside a box shows the names you used before.
            **Fields** — opens a list at the right. Tick what this window shows, tick what the report shows, and add fields of your own.
            The bin beside a field deletes it. A deleted field of the player can be put back under the list. A field of your own is deleted with what was typed in it.
            # Sound files
            **Add a sound file…** — the sound of the ad. With two or more they are versions of the same ad and play in turn.
            The headphones play it on the pre-listen sound card, not on air. The scissors set its start, its end and its volume. The ✕ takes it out.
            # Dates and times
            **Starts, Last day** — both days count. No last day: it plays until you stop it.
            **Days** — click the days of the week on which it plays.
            **8 times a day between 07:00 and 21:00** — type how many times and between which times, then press Choose times for me. The times are spread evenly.
            The table has a small box for every quarter of an hour. Click one to put a time in or to take it out. An orange line under a box: other ads play then too. Hold the mouse on it to see which.
            **Another time** — any minute, for example 7:52. Type several with commas between them.
            **Other times on other days…** — a second set of days with its own times, for example for Saturday and Sunday.
            At the bottom you see what it comes to: times a day × days = plays. Orange words tell you when a break grows too long.
            A change counts from the next break on. What has played stays in the log.
            """,

        [AdSound] = """
            Play only a part of the sound file, or play it louder or softer. The file itself is not changed.
            **Play from … to …** — type times as 0:05, 1:30 or 12.5 (seconds). Empty means the start or the end of the file.
            **Volume** — in dB. 0 is the file as it is, 3 is a little louder, -6 is clearly softer. From -30 to 12.
            **Pre-listen** — plays the whole file on the pre-listen sound card, not on air.
            """,

        [AdBreaks] = """
            The ad breaks of one day, with every ad in them. The window opens on today and keeps itself up to date.
            **‹ and ›** — one day back, one day on. Today goes back to today.
            # What stands beside an ad
            Green tick — it played, and when.
            Red ✕ — it was missed or cut short, and why. Play now plays it after the song on air, and it counts for its time.
            Clock — it is still to come.
            # What you can do
            **Skip** — beside an ad: only this ad, only this time. Beside a break: the whole break. Undo takes it back.
            **Play now** — beside a break: it plays now, after the song on air, and not again at its time.
            Click the name of an ad to open it.
            An orange length: the break is longer than you allow in the Ads settings. It plays all the same.
            """,

        [AdReport] = """
            What was really broadcast. It is made from the ads log, which the player writes at every play.
            # Choose
            **Company and ad** — one ad, all ads of a company, or all ads.
            **From, to** — the days. Dates ▾ has the days of the ad, this month, the month before and more.
            **For the company** — how many times it played and when, with a line to sign at the foot.
            **For the station, with the misses** — also what was planned, what was missed or cut short and why, and what was played later or by hand.
            **A line for every play** — else there is a line for each day, with its times.
            # What you can do
            **Print / PDF** — opens the report in the browser with its print window. Print it there, or choose Save as PDF. The file stays in the folder Ad reports of the player's data.
            **Excel…** — saves a CSV file with a line for each play. Excel opens it.
            # Good to know
            The station name and the logo come from Settings › Station & look. The line to sign is in the Ads settings.
            Which fields the report shows is chosen with the second tick of each field (Fields).
            A play counts when it was heard to its end. One that was cut short stands in the report for the station.
            """,

        [AdCompanies] = """
            Your advertisers, ad agencies and media shops, with how to reach them. A company you type in an ad comes into this list by itself.
            **Find** — type a part of the name, the person or the phone number.
            **New company** — an empty form at the right. Type the name and what you know.
            **Name** — when you change it, the ads of that company get the new name too.
            **Delete** — takes the company out of this list. Its ads stay as they are.
            **Save** — keeps all changes. Cancel or Esc forgets them.
            """,

        [AdSettings] = """
            How the ads play. These settings are for all ads. A change counts at once.
            # How a break comes in
            **After the playing song** — the usual choice: the song plays to its end, then the ads. If the song is very long, the break waits only as many minutes as you type. 0 always waits.
            **Exactly at its time, then the next song** — the song fades out for the break and does not come back.
            **Exactly at its time, then the same song goes on** — the song fades out and goes on after the ads.
            **Ads also play while the player is stopped** — not ticked: a time that passes then counts as missed.
            # The sounds of a break
            **It opens with, It closes with** — a jingle before the first ad and after the last. ✕ takes it off.
            **Mark a break longer than** — such a break is shown in orange. It plays all the same.
            # When a play is missed
            **Play it later on the same day** — a missed play gets another time that day, away from the other plays of the same ad.
            **The same ad not again within** — when a break is late, the same ad does not play twice in a short time.
            # The ad window, the list and the report
            **Times to click from … to** — the hours of the table in the ad window. Other times can always be typed.
            **Mark an ad when no more than … days are left** — it then stands in orange in the list.
            **Under it** — the line to sign on the report for the company. Empty: no line.
            # The fields of an ad
            The first tick shows a field in the ad window. The second tick prints it on the report.
            **⋯** — move the field, change its name, change what can be chosen, or take a field of your own away.
            **Your own field** — type a name, choose its kind (text, number, date, yes or no, a list) and press Add.
            """,

        [Recorders] = """
            Three more recorders, beside the Recorder. Each has its own times, sound, format and folder, and all can record at the same time.
            For example: Recorder 1 records the whole programme, Recorder 2 a talk show, Recorder 3 a promo.
            # What you can do
            Press the gear of a recorder and give it a time. It then starts and ends by itself. The player must be running at that time.
            **Record** — starts this recorder at once. It goes on until you press Stop, or until its next planned time: that one gets its own file.
            **Stop** — ends the recording and saves the file. It asks first. A planned recording that you stop does not start again for that time.
            **Open its folder** — the folder button: shows the files it has saved.
            **Settings** — the gear: its name, times, days, sound, format and folder.
            # What you see
            Under the name: until when it records, or when it records next. Orange words tell what is wrong.
            The clock and the bar move while it records. Green and yellow are good. Red is too loud: turn its volume down in its settings.
            The button REC 1 2 3 beside AUTO opens this window. A number is red while that recorder records, and orange when something is wrong.
            # Good to know
            If you close this window, the recordings go on.
            If the player is closed and opened again before the end, the rest is recorded in a new file.
            If a sound input or a drive is missing, it is tried again until the end.
            It stops and saves when the disk has less than 500 MB free, and goes on when there is room again.
            """,

        [RecorderSettings] = """
            Choose when this recorder records by itself, what it records, and where the files go.
            # When
            **Name** — for example Talk show. The files start with it. Empty: they start with “Recorder 1”, 2 or 3.
            **Starts and ends** — a start and an end, for example 18:00 to 18:30. An end earlier than the start means the next day.
            **+ Time** — one more time of the day. The × takes a time out. Times of one recorder may not overlap: use another recorder for that.
            **Record by itself at these times** — ticked when you add a time. Take the tick out and the times stay, but it records only when you press Record. Tick it without a time, and a line for a time opens.
            **Days** — every day, chosen days of the week, or one date.
            # What
            **Record from** — the player or a sound card. The next lines tell what each one is.
            **Player output** — the music of this player as it goes on air, and nothing else.
            **Sound card** — choose one in the list. “What it plays” is all its sound, from every program: the player, a browser, a video call. “Input” is what comes in: a microphone, a line input or a mixer.
            On a Mac, macOS asks once if the player may record the sound of the Mac: press Allow. Without it the recording is silent.
            **Volume** — 0 to 200%. 100% is the sound as it comes in. Double-click it for 100%.
            **Format** — MP3 makes small files, and you choose its bitrate: 64 kbps for speech up to 320 kbps for the best music. WAV and FLAC lose nothing, but are large.
            **Mono** — one channel. It is enough for speech.
            # Where
            **Save in** — the folder for its files. The date and the time are always in the file name.
            **New file** — one file for the whole recording, or a new one every hour, every 30 minutes and so on.
            **No sound: warn after** — it tells you when no sound comes in for this long.
            # Saving
            **Save** — uses the settings. While it records, the volume and a new end count at once; the rest counts from the next recording.
            **Cancel** — closes the window. Nothing changes.
            """,

        [RecSchedules] = """
            Here you see the recordings that start by themselves at set times. The player must be running at that time.
            # What you can do
            **Add recording schedule…** — makes a new one.
            Take the tick off a line to turn it off without deleting it. Click a line to change it.
            At the right you see when it records next. It can also say off, recording or done.
            The pencil on a line changes it. The bin deletes it; it asks first, and recordings already made stay.
            **Close** — closes this window. The schedules go on working.
            What is recorded, the format and the folder are chosen in Settings › Recording.
            """,

        [RecSchedule] = """
            Choose when the Recorder starts by itself, and when it stops. The player must be running at that time.
            # The options
            **Name** — a name for you, up to 60 letters. Empty: it is called “Scheduled recording”.
            # File name
            **Automatic, with date and time** — the usual name of a recording, from Settings › Recording.
            **My own name, with date and time** — a name you type, with the date and the time after it.
            **Starts with** — that name, up to 60 letters. It cannot be empty.
            # Times
            **Start** — the time it begins, for example 07:00.
            **Stop after** — so many minutes, from 1 to 1440. The box starts with 60.
            **Stop at** — a time of day. It cannot be the same as the start. An earlier time means the next day.
            **I stop it myself** — it records until you press Stop and save.
            **Add this time** — adds the time to the list. Add as many as you need. The × on a time takes it out.
            The same start again replaces the old one. A start you typed but did not add is added when you save.
            # Record on
            **Every day** — it records each day.
            **Today only** — it records today and never again.
            **A date** — one day that you choose.
            **Selected days** — tick the days of the week. At least one is needed.
            # Saving
            **This recording schedule is on** — not ticked: it stays in the list but does not record.
            If something is already being recorded at that time, that recording goes on, and a marker is placed in it.
            If the player starts after the time, it records the part that is left.
            With “I stop it myself” it can start only up to 2 minutes late.
            What is recorded, the format and the folder are in Settings › Recording.
            **Save** — saves the schedule.
            **Cancel** — closes the window. Nothing changes.
            """,

        [RemoteQr] = """
            Open the remote control on a phone, without typing its address.
            # What you can do
            Connect the phone to the same Wi-Fi as this computer. Point its camera at the picture and open the link.
            The same link is written under the picture.
            Everyone who has this link can control the player, so do not share it widely.
            The remote control must be on. A new key in Settings › Remote control stops all old links and pictures.
            **Close** — closes this window. The remote control stays on.
            """,

        [ScheduleCalendar] = """
            All your schedules on a calendar: how many days they play, and at what hours. You can also make and change them here.
            # What you can do
            See a whole week with its hours, or a whole month with the times of each day in short.
            Double-click an empty place to make a schedule there. Double-click a schedule to change it.
            Point at a schedule to read its songs, its days and how long it plays.
            # The options
            **‹ and ›** — the week or month before, or after. The keys ← and → do the same.
            **Today** — goes back to this week or this month.
            **Week** — the hours go down the side. Each block is as high as its songs are long, and shows its start, end and length.
            **Month** — a box for each day, with lines like “07:00 News”. A schedule that plays more than twice a day has one line, like “06:00 ×16”.
            **+3 more** — the box is too small for all its lines. Click it, or the day’s number, to see that week.
            **New schedule…** — makes a schedule for today, or for the first day you see.
            The player opens the calendar as you left it: with the week, or with the month.
            # At the left side
            **The small months** — days with a schedule are bright. Click a day to see its week, or the month’s name to see that month.
            **The list of schedules** — on how many days and how many times each one plays. Click one to see only that one. Click it again to see all.
            In a narrow window this side is hidden.
            # The signs
            **↻** — it plays on more days than one: every day, or on chosen days.
            **about** — the length is a guess, because other songs of a folder come each time, or a file cannot be read now.
            **■** — this schedule stops the music.
            A crossed-out one is skipped. A pale one is over. The red line is the time now.
            Schedules that are off are not in the calendar. Past days show the schedules as they are now; what really played is in History.
            # Right click
            **New schedule at 07:30…** — on an empty place: opens the editor with this day and time filled in.
            A new schedule is first for that one date; on a day that is over, for that weekday. To repeat it, choose Every day or Selected days in the editor.
            **Edit…** — opens the schedule. A change counts for all its days.
            **Play now** — plays it now, to try it.
            **Skip this time** — it does not play that one time. The others stay.
            **Skip this day** — it does not play on that day at all.
            **Play it after all** — takes the skip away again.
            **Show only** — the calendar shows this schedule and hides the others.
            """,

        [ScheduleLog] = """
            What the schedules did in the last 2 months: what played, what was skipped, and why. The newest day is at the top.
            # The options
            **Find (a schedule's name, a song, a date…)** — type a word, a date like 2026-12-07, or a day like Monday. Only those lines stay.
            **Everything played** — opens the Log tab, with every song that played, scheduled or not.
            **Open the log file** — opens the file of this month in a text editor.
            **Open its folder** — opens the folder with the log files. There is one for each month, kept for 2 years.
            **Export for Excel…** — saves the lines you see now as a table file (CSV).
            **Close** — closes this window.
            The window shows up to 4000 lines.
            """,

        [SongTiming] = """
            Choose when a song in the playlist plays, how much of it plays, or how long to wait after it.
            It counts only for the chosen songs in this playlist. The files do not change.
            # Play at a specific time
            **Play at** — the time, with 24 hours: 14:30 or 1430. A time that has passed today means tomorrow.
            The quick buttons fill in a time from 5 minutes to 1 hour from now.
            Until then the playlist passes the song over. At its time the playing song fades out and this one plays.
            It also plays if nothing is playing at that time.
            **Set the time** — saves the time.
            **Cancel the set time** — the song plays in its normal turn again. You see this only when a time is set.
            # Play only part
            **How much of it plays** — the first part, or a part from one place to another.
            **The first** — so many minutes and seconds, then it fades out. It starts with 3 minutes; the least is 5 seconds. A shorter song plays to its end.
            **From** — it starts at this place and stops at the second one, with a fade in and a fade out. At least 5 seconds between them.
            **After it** — what happens when the part has played.
            **The next song** — the playlist goes on.
            **Stop** — the music stops. The next song is ready: press Play.
            **Wait** — the playlist waits in silence. You choose for how long, as below.
            # Wait after the song
            **For a time** — minutes and seconds, at least 1 second. It starts with 4 minutes.
            **Until a time of day** — up to 12 hours from now. If that time has passed, the next song plays at once.
            **Until the next set time** — until the next song that has a set time. You need such a song in the playlist.
            During the wait you see the time that is left. Press Play to end it.
            # Closing
            **Save** — saves what you chose.
            **Cancel** — closes the window. Nothing changes.
            """,

        [StopAt] = """
            The music fades out and stops by itself at a time you set. You can set more than one time.
            # What you can do
            The times already set are at the top. Click one to change it. The × takes it out.
            After the stop, the playlist does not go on, and AUTO is switched off. Press Play to start again. Schedules still play.
            # The options
            **Stop at** — the time, with 24 hours: 22:30, 2230 or 22.30.
            **How it stops** — when the fade-out begins.
            **Silent at the time** — the usual choice: the fade-out begins earlier, and at the time itself nothing plays.
            **The fade-out starts at the time** — the music plays until the time, then fades out.
            **Fade out over** — 1 to 300 seconds, usual 10. A wrong number becomes 10.
            **The next time only** — the usual choice: it stops the music once, then the time leaves the list.
            **Every day** — it stops the music each day at this time.
            **Set** — saves the time. When times are set already, this button is called Add this time.
            **Save the change** — saves the time you are changing.
            **Add a new time instead** — leaves that time as it is, and adds a new one.
            **Turn it off** — takes the set time out.
            **Turn all off** — takes all the set times out.
            **Close** — closes this window. The set times go on working.
            The same time with the same days replaces the old one.
            """,

        [ShowHide] = """
            Choose which buttons, parts and list columns you see in the player.
            # What you can do
            Take the tick off what you do not need: it goes at once. Tick it again to bring it back.
            You can also right-click a button in the player and choose Hide. Ctrl + Shift + H opens this list.
            The Settings button always stays.
            # The options
            **Show everything** — brings back all that was hidden.
            **Simple view** — shows only the playlist, the player buttons and the levels.
            **Close** — closes this window. Your choices are kept.
            """,

        [Prompt] = """
            Type your answer, then press OK or Enter.
            Press Cancel or Esc to close this window. Nothing changes.
            """,
    };
}
