using System.Text.Json;
using System.Text.Json.Serialization;
using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Recording;
using Xunit;

namespace RadioPlayer.Core.Tests;

/// <summary>The recorders 1, 2 and 3: each with its own times, sound, format and folder, all able to record at the same time.</summary>
[Collection("recording backend")]              // (they set the backend of the whole app)
public sealed class RecorderRackTests : IDisposable
{
    /// <summary>Sound inputs made by the test: what is pushed in comes out of every recorder that listens to it.</summary>
    private sealed class Inputs : IRecordingBackend
    {
        public sealed class Capture(Inputs owner, string id) : IAudioCapture
        {
            public string Id => id;
            public int SampleRate => 8000;
            public event Action<float[], int, int>? Samples;
            public event Action<Exception?>? Stopped;
            public void Start() => owner.Open.Add(this);
            public void Dispose() => owner.Open.Remove(this);
            public void Push(float[] b) => Samples?.Invoke(b, 0, b.Length / 2);
            public void Unplug() => Stopped?.Invoke(null);
        }

        public readonly List<Capture> Open = new();
        public List<AudioDevice> Devices = new() { new("mic", "Microphone"), new("line", "Line input") };
        public string DefaultInputName => "Default input";
        public string? DefaultInputDevice() => null;
        public IReadOnlyList<AudioDevice> GetInputDevices() => Devices;
        public IAudioCapture OpenInput(string? id)
            => id == null || Devices.Any(d => d.Id == id) ? new Capture(this, id ?? "") : throw new AudioDeviceUnavailableException("The input is not connected.");
        public bool CanEncode(string format) => format == "wav";
        public IRecordingEncoder CreateEncoder(string format, string path, int rate, int channels, int kbps) => throw new NotSupportedException();

        /// <summary>So many seconds of a tone into every open input.</summary>
        public void Push(int seconds, string? id = null)
        {
            var b = Enumerable.Repeat(0.25f, 16000).ToArray();
            foreach (var c in Open.Where(c => id == null || c.Id == id).ToList())
                for (int i = 0; i < seconds; i++) c.Push(b);
        }
    }

    private static readonly DateTime Day = new(2026, 12, 21);          // a Monday
    private static DateTime At(string hm, int days = 0) => Day.AddDays(days) + TimeSpan.Parse(hm.Length == 5 ? hm + ":00" : hm);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rack-" + Guid.NewGuid().ToString("N"));
    private readonly Inputs _in = new();
    private readonly List<(string Text, bool Bad)> _said = new();
    private readonly List<RecorderRack> _racks = new();
    private readonly IRecordingBackend _before = RecordingBackend.Current;

    public RecorderRackTests() => RecordingBackend.Current = _in;

    public void Dispose()
    {
        foreach (var r in _racks) r.Dispose();
        RecordingBackend.Current = _before;
        try { Directory.Delete(_dir, true); } catch { /* the system clears it */ }
    }

    private RecorderUnitSettings Set(string name, string source, string repeat = "daily", params string[] times)
    {
        var s = new RecorderUnitSettings { Name = name };
        s.Options.Source = source;
        s.Options.SourceName = _in.Devices.FirstOrDefault(d => d.Id == source)?.Name ?? "";
        s.Options.Format = "wav";
        s.Options.Folder = Path.Combine(_dir, name);
        s.Options.SilenceAlarmSeconds = 0;                               // (the tests' clock is not the real one)
        s.Options.MinFreeMb = 0;
        s.Plan.Repeat = repeat;
        s.Plan.Times = times.Select(t => t.Split('-')).Select(t => new RecordingTime { T = t[0], Stop = "time", Until = t[1] }).ToList();
        return s;
    }

    private RecorderRack Rack(List<RecorderUnitSettings> list)
    {
        var rack = new RecorderRack(list, () => null, a => a());
        foreach (var u in rack.Units) u.Said += (t, bad) => { lock (_said) _said.Add((t, bad)); };
        _racks.Add(rack);
        return rack;
    }

    private string[] Files(string name) => Directory.Exists(Path.Combine(_dir, name)) ? Directory.GetFiles(Path.Combine(_dir, name)).OrderBy(f => f, StringComparer.Ordinal).ToArray() : Array.Empty<string>();
    private static double Seconds(string wav) => (new FileInfo(wav).Length - 44) / (8000.0 * 4);
    private static async Task Until(Func<bool> ok) { for (int i = 0; i < 200 && !ok(); i++) await Task.Delay(20); Assert.True(ok()); }

    [Fact]
    public async Task The_whole_programme_and_a_talk_show_record_at_the_same_time_each_in_its_own_folder()
    {
        var rack = Rack(new() { Set("Full programme", "line", "daily", "06:00-22:00"), Set("Talk show", "mic", "daily", "18:00-18:30") });
        Assert.Equal(3, rack.Units.Count);
        var (full, talk) = (rack.Units[0], rack.Units[1]);

        await rack.TickAsync(At("05:59:59"));
        Assert.False(rack.AnyRecording);
        await rack.TickAsync(At("06:00"));
        Assert.True(full.IsRecording);
        Assert.False(talk.IsRecording);
        _in.Push(5);

        await rack.TickAsync(At("18:00"));
        Assert.True(full.IsRecording && talk.IsRecording);
        _in.Push(3);
        await rack.TickAsync(At("18:30"));
        Assert.True(full.IsRecording);
        Assert.False(talk.IsRecording);
        _in.Push(2);
        await rack.TickAsync(At("22:00"));
        Assert.False(rack.AnyRecording);
        Assert.Empty(_in.Open);                                          // (the inputs are let go)

        Assert.Equal("Full programme 2026-12-21 06-00-00.wav", Path.GetFileName(Assert.Single(Files("Full programme"))));
        Assert.Equal("Talk show 2026-12-21 18-00-00.wav", Path.GetFileName(Assert.Single(Files("Talk show"))));
        Assert.Equal(10, Seconds(Files("Full programme")[0]), 2);
        Assert.Equal(3, Seconds(Files("Talk show")[0]), 2);
        Assert.DoesNotContain(_said, s => s.Bad);

        await rack.TickAsync(At("22:00:01"));
        Assert.False(rack.AnyRecording);                                 // (once for each time)
        await rack.TickAsync(At("06:00", 1));
        Assert.True(full.IsRecording);
    }

    [Fact]
    public async Task Two_recorders_can_record_from_the_same_input()
    {
        var rack = Rack(new() { Set("A", "mic"), Set("B", "mic") });
        Assert.Null(await rack.Units[0].StartAsync(At("10:00")));
        Assert.Null(await rack.Units[1].StartAsync(At("10:00")));
        _in.Push(2);
        await rack.Units[0].StopAsync();
        _in.Push(2);
        await rack.Units[1].StopAsync();
        Assert.Equal(2, Seconds(Files("A")[0]), 2);
        Assert.Equal(4, Seconds(Files("B")[0]), 2);
    }

    [Fact]
    public async Task A_time_that_begins_where_another_ends_goes_on_without_a_gap_in_its_own_file()
    {
        var rack = Rack(new() { Set("News", "mic", "daily", "08:00-09:00", "09:00-10:00") });
        await rack.TickAsync(At("08:00"));
        _in.Push(4);
        await rack.TickAsync(At("09:00"));
        Assert.True(rack.Units[0].IsRecording);
        Assert.Equal(At("10:00"), rack.Units[0].EndsAt);
        _in.Push(3);
        await rack.TickAsync(At("10:00"));
        await Until(() => Files("News").Length == 2 && Seconds(Files("News")[1]) > 2.9);
        Assert.Equal(new[] { 4.0, 3.0 }, Files("News").Select(Seconds).Select(s => Math.Round(s, 2)));
        await rack.TickAsync(At("10:00:01"));
        Assert.False(rack.AnyRecording);
    }

    [Fact]
    public async Task A_recording_started_by_hand_is_saved_when_the_planned_one_begins()
    {
        var rack = Rack(new() { Set("Talk", "mic", "daily", "18:00-18:30") });
        var u = rack.Units[0];
        await u.StartAsync(At("17:50"));
        Assert.Null(u.EndsAt);
        Assert.Equal("Until you press Stop", u.State(At("17:50")).Words);
        _in.Push(2);
        await rack.TickAsync(At("18:00"));
        Assert.Equal(At("18:30"), u.EndsAt);
        Assert.Equal("Until 18:30", u.State(At("18:00")).Words);
        _in.Push(1);
        await rack.TickAsync(At("18:30"));
        await Until(() => Files("Talk").Length == 2);
        Assert.False(u.IsRecording);
        Assert.Equal("Next: tomorrow 18:00 – 18:30", u.State(At("18:31")).Words);
    }

    [Fact]
    public async Task Stopped_by_hand_a_planned_recording_does_not_start_again_that_day()
    {
        var rack = Rack(new() { Set("Talk", "mic", "daily", "18:00-18:30") });
        await rack.TickAsync(At("18:00"));
        await rack.Units[0].StopAsync();
        await rack.TickAsync(At("18:10"));
        Assert.False(rack.AnyRecording);
        await rack.TickAsync(At("18:00", 1));
        Assert.True(rack.AnyRecording);
    }

    [Fact]
    public async Task Closing_the_player_saves_and_the_rest_is_recorded_after_the_next_start()
    {
        var list = new List<RecorderUnitSettings> { Set("Full", "mic", "daily", "06:00-22:00") };
        var rack = Rack(list);
        await rack.TickAsync(At("06:00"));
        _in.Push(2);
        var saved = Assert.Single(await rack.CloseAsync());
        Assert.True(saved.Ok);
        rack.Dispose();
        Assert.Empty(_in.Open);

        var json = new JsonSerializerOptions { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };
        var again = Rack(JsonSerializer.Deserialize<List<RecorderUnitSettings>>(JsonSerializer.Serialize(list, json), json)!);
        await again.TickAsync(At("12:00"));
        Assert.True(again.Units[0].IsRecording);
        Assert.Equal(At("22:00"), again.Units[0].EndsAt);
        Assert.Equal(2, Files("Full").Length);
    }

    [Fact]
    public async Task An_input_that_is_missing_or_unplugged_is_tried_again_until_the_end()
    {
        var mic = _in.Devices[0];
        _in.Devices.RemoveAt(0);
        var s = Set("Talk", "mic", "daily", "18:00-18:30");
        s.Options.SourceName = "Microphone";
        var rack = Rack(new() { s });
        var u = rack.Units[0];
        await rack.TickAsync(At("18:00"));
        Assert.False(u.IsRecording);
        Assert.Equal(("The input is not connected", true), u.State(At("18:00")));
        await rack.TickAsync(At("18:00:05"));
        Assert.Single(_said);                                            // (told once, not at every try)

        _in.Devices.Add(new("mic-2", mic.Name));                         // plugged in again: another id, the same name
        await rack.TickAsync(At("18:00:10"));
        Assert.False(u.IsRecording);
        await rack.TickAsync(At("18:00:15"));
        Assert.True(u.IsRecording);
        _in.Push(2);

        _in.Open[0].Unplug();
        await Until(() => u.Problem.Length > 0);
        Assert.False(u.IsRecording);
        await rack.TickAsync(At("18:00:40"));
        Assert.True(u.IsRecording);
        Assert.Equal("", u.Problem);
        _in.Push(1);
        await rack.TickAsync(At("18:30"));
        Assert.False(u.IsRecording);
        Assert.Equal(2, Files("Talk").Length);
    }

    [Fact]
    public async Task A_folder_that_cannot_be_used_is_said_and_the_others_go_on()
    {
        Directory.CreateDirectory(_dir);
        string file = Path.Combine(_dir, "a file");
        File.WriteAllText(file, "x");
        var bad = Set("Bad", "mic", "daily", "18:00-18:30");
        bad.Options.Folder = Path.Combine(file, "inside");
        var rack = Rack(new() { bad, Set("Good", "line", "daily", "18:00-18:30") });
        await rack.TickAsync(At("18:00"));
        Assert.False(rack.Units[0].IsRecording);
        Assert.Contains("can’t be used", rack.Units[0].Problem);
        Assert.True(rack.Units[1].IsRecording);
    }

    [Fact]
    public async Task A_recording_past_midnight_ends_the_next_day_and_a_new_file_every_hour()
    {
        var s = Set("Night", "mic", "days", "23:30-01:10");
        s.Plan.Days = new() { 1 };
        s.Options.SplitMinutes = 60;
        var rack = Rack(new() { s });
        var u = rack.Units[0];
        await rack.TickAsync(At("23:30"));
        Assert.Equal("Until 01:10 tomorrow", u.State(At("23:30")).Words);
        foreach (var t in new[] { "00:00", "00:30", "01:00", "01:10" })
        {
            _in.Push(1);
            await rack.TickAsync(At(t, 1));
        }
        await Until(() => Files("Night").Length == 3);
        Assert.False(u.IsRecording);
        await rack.TickAsync(At("23:30", 1));                            // Tuesday is not one of its days
        Assert.False(u.IsRecording);
    }

    [Fact]
    public async Task A_new_end_counts_for_the_recording_that_runs()
    {
        var rack = Rack(new() { Set("Talk", "mic", "daily", "18:00-18:30") });
        var u = rack.Units[0];
        await rack.TickAsync(At("18:00"));
        var s = u.Settings.Copy();
        s.Plan.Times[0].Until = "19:00";
        s.Options.Gain = 150;
        u.Use(s);
        Assert.Equal(1.5f, u.Recorder.Gain);
        await rack.TickAsync(At("18:30"));
        Assert.True(u.IsRecording);
        await rack.TickAsync(At("19:00"));
        Assert.False(u.IsRecording);
        await rack.TickAsync(At("19:00:01"));
        Assert.False(u.IsRecording);
    }

    [Fact]
    public async Task Times_that_are_off_and_a_date_that_is_over_do_not_record()
    {
        var off = Set("Off", "mic", "daily", "18:00-18:30");
        off.Plan.Enabled = false;
        var date = Set("Date", "mic", "date", "18:00-18:30");
        date.Plan.Date = "2026-12-22";
        var rack = Rack(new() { off, date });
        await rack.TickAsync(At("18:00"));
        Assert.False(rack.AnyRecording);
        Assert.Equal("Its times are off", rack.Units[0].State(At("18:00")).Words);
        Assert.Equal("Next: tomorrow 18:00 – 18:30", rack.Units[1].State(At("18:00")).Words);
        Assert.Equal("Its date is over", rack.Units[1].State(At("18:00", 2)).Words);
        Assert.Equal("No times yet", rack.Units[2].State(At("18:00")).Words);
        Assert.Equal(3, rack.Words(At("18:00")).Split('\n').Length);
    }

    [Theory]
    [InlineData("daily", null, "06:00-22:00", "22:00-06:00")]
    [InlineData("daily", "overlap", "06:00-22:00", "18:00-18:30")]
    [InlineData("daily", "overlap", "22:00-06:30", "06:00-07:00")]
    [InlineData("days", null, "22:00-06:30", "06:00-07:00")]
    [InlineData("daily", "starts and ends", "06:00-06:00")]
    [InlineData("daily", "Two times", "06:00-07:00", "06:00-08:00")]
    [InlineData("daily", "ends, for example", "06:00-7")]
    [InlineData("daily", "starts, for example", "6-07:00")]
    public void Times_of_one_recorder_may_touch_but_not_overlap(string repeat, string? problem, params string[] times)
    {
        var plan = Set("X", "mic", repeat, times).Plan;
        plan.Days = new() { 1 };
        if (problem == null) Assert.Null(RecorderUnitSettings.Problem(plan));
        else Assert.Contains(problem, RecorderUnitSettings.Problem(plan));
    }

    [Fact]
    public void Days_and_a_date_must_be_chosen()
    {
        Assert.Contains("at least one day", RecorderUnitSettings.Problem(Set("X", "mic", "days", "06:00-07:00").Plan));
        Assert.Contains("date", RecorderUnitSettings.Problem(Set("X", "mic", "date", "06:00-07:00").Plan));
        Assert.Null(RecorderUnitSettings.Problem(Set("X", "mic", "days").Plan));                 // (only by hand)
    }

    [Fact]
    public void Old_settings_get_three_recorders_and_keep_the_present_Recorder_as_it_is()
    {
        var old = JsonSerializer.Deserialize<AppSettings>("""{ "Recording": { "Format": "wav", "Folder": "D:\\Rec", "Schedules": [ { "Id": "a", "Name": "Murli", "Times": [ { "T": "07:00" } ] } ] } }""")!;
        old.Recording.Clean();
        var rack = Rack(old.Recorders);
        Assert.Equal(3, old.Recorders.Count);
        Assert.All(rack.Units, u => Assert.Equal(RecordingOptions.PlayerSource, u.Settings.Options.Source));
        Assert.Equal(new[] { "Recorder 1", "Recorder 2", "Recorder 3" }, rack.Units.Select(u => u.Name));
        Assert.Equal("Murli", Assert.Single(old.Recording.Schedules).Name);
        Assert.Equal("D:\\Rec", old.Recording.Folder);
    }

    [Theory]
    [InlineData("7:05", "07:05")]
    [InlineData("07.05", "07:05")]
    [InlineData("705", "07:05")]
    [InlineData("2330", "23:30")]
    [InlineData(" 7 ", "07:00")]
    [InlineData("24:00", "00:00")]
    [InlineData("25:00", null)]
    [InlineData("7:5", null)]
    [InlineData("", null)]
    public void A_time_is_read_as_people_type_it(string typed, string? time) => Assert.Equal(time, RecordingSchedules.TypedTime(typed));

    [Fact]
    public void Only_formats_this_computer_can_write_are_offered()
    {
        Assert.Equal("wav", Assert.Single(RecordingChoices.Formats()).Id);
        var o = new RecordingOptions();                                  // (MP3, which this one can't write)
        Assert.Equal("wav", RecordingChoices.FormatId(o));
        Assert.Equal("WAV", RecordingChoices.FormatWords(o));
        RecordingChoices.SetFormat(o, "mp3 128");
        Assert.Equal(("mp3", 128), (o.Format, o.Kbps));
        o.Source = "gone";
        o.SourceName = "USB mixer";
        Assert.Contains(RecordingChoices.Sources(o), s => s.Text == "USB mixer (not connected)");
    }
}
