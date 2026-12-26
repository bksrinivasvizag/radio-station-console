using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Recording;
using Xunit;

namespace RadioPlayer.Core.Tests;

/// <summary>"Record from": the player's own output, what a sound card plays, or a sound input.</summary>
[Collection("recording backend")]
public sealed class RecordingSourceTests : IDisposable
{
    private sealed class Cards : IRecordingBackend
    {
        public sealed class Capture(Cards owner, string id) : IAudioCapture
        {
            public int SampleRate => 8000;
            public event Action<float[], int, int>? Samples;
            public event Action<Exception?>? Stopped;
            public void Start() => owner.Opened.Add(id);
            public void Dispose() { }
            public void Push(float level) => Samples?.Invoke(Enumerable.Repeat(level, 16000).ToArray(), 0, 8000);
            public void Unplug() => Stopped?.Invoke(null);
        }

        public readonly List<string> Opened = new();
        public Capture? Last;
        public List<AudioDevice> Outputs = new() { new("spk", "Speakers"), new("usb", "USB mixer") };
        public List<AudioDevice> Inputs = new() { new("usb", "USB mixer") };          // (one card with both: the same id and name)
        public string OutputName = "Default card";

        public string DefaultInputName => "Default input";
        public string? DefaultInputDevice() => null;
        public IReadOnlyList<AudioDevice> GetInputDevices() => Inputs;
        public IAudioCapture OpenInput(string? id) => Last = new Capture(this, "in " + id);
        public string DefaultOutputName => OutputName;
        public string? DefaultOutputDevice() => "Speakers";
        public IReadOnlyList<AudioDevice> GetOutputDevices() => Outputs;
        public IAudioCapture OpenOutput(string? id) => Last = new Capture(this, "out " + id);
        public string OutputPermission => "the system must allow it";
        public bool CanEncode(string format) => format == "wav";
        public IRecordingEncoder CreateEncoder(string format, string path, int rate, int channels, int kbps) => throw new NotSupportedException();
    }

    private readonly Cards _cards = new();
    private readonly IRecordingBackend _before = RecordingBackend.Current;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "source-" + Guid.NewGuid().ToString("N"));

    public RecordingSourceTests() => RecordingBackend.Current = _cards;

    public void Dispose()
    {
        RecordingBackend.Current = _before;
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private static RecordingOptions From(string source) => new() { Source = source, SourceName = RecordingChoices.NameOf(source) };

    [Fact]
    public void The_list_has_the_player_what_the_cards_play_and_their_inputs()
    {
        Assert.Equal(new[]
        {
            ("player", "What the player plays"),
            ("out:", "Default card (Speakers): what it plays"), ("out:spk", "Speakers: what it plays"), ("out:usb", "USB mixer: what it plays"),
            ("", "Default input"), ("usb", "USB mixer: input"),
        }, RecordingChoices.Sources(From("player")));
        Assert.DoesNotContain(RecordingChoices.Cards(From("player")), c => c.Id == "player");
        Assert.Equal("out:", RecordingChoices.FirstCard);
    }

    [Fact]
    public void Where_the_cards_cant_be_recorded_only_the_inputs_are_offered()
    {
        _cards.OutputName = "";
        Assert.Equal(new[] { "", "usb" }, RecordingChoices.Cards(From("player")).Select(c => c.Id));
        Assert.Equal("", RecordingChoices.FirstCard);
        IRecordingBackend plain = new ManagedRecordingBackend();
        Assert.Equal("", plain.DefaultOutputName);
        Assert.Empty(plain.GetOutputDevices());
        Assert.Throws<AudioDeviceUnavailableException>(() => plain.OpenOutput(null));
    }

    [Theory]
    [InlineData("out:usb", "out usb")]
    [InlineData("out:", "out ")]
    [InlineData("usb", "in usb")]
    [InlineData("", "in ")]
    public void The_recorder_opens_what_was_chosen(string source, string opened)
    {
        using var r = new Recorder(() => null);
        r.Listen(source);
        Assert.Equal(opened, Assert.Single(_cards.Opened));
        Assert.Equal(source, r.Source);
    }

    [Fact]
    public void A_card_with_a_new_id_is_found_by_its_name_as_a_card_not_as_an_input()
    {
        var o = From("out:usb");
        Assert.Equal("USB mixer", o.SourceName);
        _cards.Outputs = new() { new("spk", "Speakers"), new("usb-7", "USB mixer") };
        Assert.Equal("out:usb-7", RecordingChoices.Resolve(o));
        _cards.Outputs = new() { new("spk", "Speakers") };
        Assert.Equal("out:usb", RecordingChoices.Resolve(o));                      // (gone: not swapped for its input)
        Assert.Contains(("out:usb", "USB mixer (not connected)"), RecordingChoices.Cards(o));
    }

    [Fact]
    public void The_words_say_what_is_recorded()
    {
        Assert.Equal("what the player plays", RecordingChoices.SourceWords(From("player")));
        Assert.Equal("what the default sound card plays (Speakers)", RecordingChoices.SourceWords(From("out:")));
        Assert.Equal("what USB mixer plays", RecordingChoices.SourceWords(From("out:usb")));
        Assert.Equal("USB mixer", RecordingChoices.SourceWords(From("usb")));
        Assert.Equal(" (the system must allow it)", RecordingChoices.PermissionHint(From("out:usb")));
        Assert.Equal("", RecordingChoices.PermissionHint(From("usb")));
    }

    [Fact]
    public async Task What_a_card_plays_is_written_and_a_lost_card_is_named()
    {
        var o = From("out:usb");
        o.Folder = _dir;
        o.Format = "wav";
        using var r = new Recorder(() => null);
        var ended = new TaskCompletionSource<(RecordingResult Result, string Why)>();
        r.EndedByItself += (x, why) => ended.TrySetResult((x, why));
        Assert.Null(r.Start("card", o));
        for (int i = 0; i < 3; i++) _cards.Last!.Push(0.5f);
        _cards.Last!.Unplug();
        var (result, why) = await ended.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("The sound card went away", why);
        Assert.True(new FileInfo(Path.Combine(_dir, "card.wav")).Length > 3 * 8000 * 4, result.ToString());
    }
}
