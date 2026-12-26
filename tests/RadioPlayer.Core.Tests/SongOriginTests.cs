using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;
using Xunit;

namespace RadioPlayer.Core.Tests;

/// <summary>What a song plays for (its clock, schedule or folder), as the playlist and the Timeline say it.</summary>
public class SongOriginTests
{
    private static readonly DateTime Day = Fx.Mon;

    private static PlaylistItem Song() => new(new TrackInfo { Path = @"x:\a.mp3", Title = "A", Duration = TimeSpan.FromMinutes(3) });

    [Fact]
    public void The_words_name_the_clock_the_schedule_or_the_folder()
    {
        Assert.Equal(SongOrigin.None, SongOrigin.Of(Song()));

        var item = Song();
        item.AutoClock = "Hindi Fillers";
        Assert.Equal(new SongOrigin(OriginKind.Clock, "Clock: Hindi Fillers"), SongOrigin.Of(item));
        Assert.Equal("clock “Hindi Fillers”", item.Marks);
        item.AutoClock = ProgramData.DefaultClockName;
        Assert.Equal("Default folder", SongOrigin.Of(item).Words);
        Assert.Equal("default folder", item.Marks);
        item.AutoClock = "";                                       // (an old day log names no clock)
        Assert.Equal("AUTO", SongOrigin.Of(item).Words);
        Assert.Equal("", item.Marks);

        item.Sched = new ScheduleMark { RunId = 1, Event = new ScheduledEvent { Name = "8am Time Announcement" }, Label = "08:00" };
        Assert.Equal(new SongOrigin(OriginKind.Schedule, "Schedule: 8am Time Announcement"), SongOrigin.Of(item));
        Assert.Equal("Schedule", SongOrigin.OfSchedule("  ").Words);

        var folder = PlaylistItem.ForFolder(@"x:\Bhajans", null);
        var song = new PlaylistItem(new TrackInfo { Path = @"x:\Bhajans\1.mp3", Title = "1" }) { FromFolder = folder };
        Assert.Equal(new SongOrigin(OriginKind.Folder, "Folder: Bhajans"), SongOrigin.Of(song));
    }

    [Fact]
    public void The_playlist_row_hears_of_its_clock()
    {
        var item = Song();
        var told = new List<string?>();
        item.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        item.AutoClock = "Morning";
        Assert.Contains(nameof(PlaylistItem.Marks), told);
    }

    [Fact]
    public async Task Every_song_to_come_says_its_clock_or_the_default_folder()
    {
        using var rig = new RunnerRig();
        string music = Path.Combine(rig.Dir.Path, "music"), spare = Path.Combine(rig.Dir.Path, "spare");
        for (int i = 1; i <= 40; i++) Fx.SilentWav(music, $"Artist{i} - Song {i}.wav", 300);
        for (int i = 1; i <= 12; i++) Fx.SilentWav(spare, $"Spare{i} - Spare {i}.wav", 240);
        var gold = rig.Lib.AddCategory("Gold", TrackKind.Song);
        await rig.Lib.ScanAsync(new[] { music }, new ImportOptions { Kind = TrackKind.Song, CategoryId = gold.Id });
        await rig.Lib.ScanAsync(new[] { spare }, new ImportOptions { Kind = TrackKind.Song });
        foreach (var (name, hour) in new[] { ("Morning", 8), ("Late morning", 10) })
        {
            var c = Fx.MakeClock(name, true, Fx.Song(gold.Id));
            rig.Program.Data.Clocks.Add(c);
            rig.Program.Data.Schedule.Set(0, hour, c.Id);
        }
        rig.Program.Data.Settings.DefaultFolders = new() { spare };
        rig.Runner.CreateLog(Day);
        var now = Day.AddHours(8.02);
        rig.Playlist.AddTracks(new[] { new TrackInfo { Path = Directory.GetFiles(spare)[0], Title = "By hand", Duration = TimeSpan.FromMinutes(4) } }, "Library");
        rig.Runner.Enable(now);
        if (rig.Runner.Pending is { } p) await p;
        rig.Runner.Tick(now);

        var coming = rig.Runner.Coming(now, Day.AddHours(11));
        Assert.Equal(SongOrigin.None, coming.Single(c => c.Title == "By hand").Origin);
        Assert.Contains(coming, c => c.Item is { AutoClock: "Morning" } && c.Origin.Words == "Clock: Morning");      // in the playlist
        Assert.Contains(coming, c => c.Item == null && c.Origin.Words == "Clock: Morning");                          // still in the day log
        Assert.Equal(new[] { "", "Clock: Morning", "Default folder", "Clock: Late morning" }, coming.Select(c => c.Origin.Words).Distinct());
        Assert.All(coming.Where(c => c.NewClock != null), c => Assert.EndsWith(c.NewClock!, c.Origin.Words));
    }
}
