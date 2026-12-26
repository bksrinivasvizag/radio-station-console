using System.Collections.Concurrent;
using NAudio.Wave;
using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer.Core.Tests;

/// <summary>Settings › Playback › "Skip silence at the start and the end of songs".</summary>
public sealed class SkipSilenceTests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    /// <summary>A sound file made of pieces: seconds, and how loud (0 = nothing at all).</summary>
    private string Sound(string name, params (double Seconds, double Amp)[] pieces) => Sound(name, 8000, pieces);

    private string Sound(string name, int rate, params (double Seconds, double Amp)[] pieces)
    {
        string path = _dir.File(name);
        using var w = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(rate, 1));
        long k = 0;
        foreach (var (seconds, amp) in pieces)
        {
            var buf = new float[(int)Math.Round(seconds * rate)];
            for (int i = 0; i < buf.Length; i++, k++) buf[i] = (float)(amp * Math.Cos(2 * Math.PI * 440 * k / rate));
            w.WriteSamples(buf, 0, buf.Length);
        }
        return path;
    }

    private static void Is(double first, double last, SoundSpan? span)
    {
        Assert.NotNull(span);
        Assert.InRange(span!.Value.First, first - 0.05, first + 0.05);
        Assert.InRange(span.Value.Last, last - 0.05, last + 0.05);
    }

    [Fact]
    public void The_silence_at_both_ends_is_found()
    {
        Is(3, 13, SilenceFinder.Measure(Sound("a.wav", (3, 0), (10, 0.5), (4, 0))));
        // very soft noise counts as silence, a soft sound does not
        Is(3, 13, SilenceFinder.Measure(Sound("b.wav", (3, 0.001), (10, 0.5), (4, 0.002))));
        Is(0, 0, SilenceFinder.Measure(Sound("c.wav", (3, 0.01), (10, 0.5), (4, 0.01))));
        // a pause inside the song stays; so does a little silence at its ends
        Is(0, 0, SilenceFinder.Measure(Sound("d.wav", (0.3, 0), (5, 0.5), (3, 0), (5, 0.5), (0.7, 0))));
        // a click at the very start or end does not hide the silence
        Is(3.05, 13.05, SilenceFinder.Measure(Sound("e.wav", (0.05, 0.5), (3, 0), (10, 0.5), (4, 0), (0.1, 0.5))));
        // nothing but silence, or hardly any sound: it plays as it is
        Is(0, 0, SilenceFinder.Measure(Sound("f.wav", (20, 0))));
        Is(0, 0, SilenceFinder.Measure(Sound("g.wav", (5, 0), (3, 0.5), (5, 0))));
        // a long file: only its two ends are heard
        Is(2.5, 194, SilenceFinder.Measure(Sound("h.wav", (2.5, 0), (100, 0.5), (5, 0), (86.5, 0.5), (6, 0))));
        Is(0, 0, SilenceFinder.Measure(Sound("i.wav", (60, 0), (100, 0.5), (60, 0))));
        Assert.Null(SilenceFinder.Measure(_dir.File("not there.wav")));
        Assert.Null(SilenceFinder.Measure("https://www.youtube.com/watch?v=abc"));
    }

    private sealed class Rig : IDisposable
    {
        private sealed class OneThread : SynchronizationContext
        {
            private readonly ConcurrentQueue<(SendOrPostCallback, object?)> _work = new();
            public override void Post(SendOrPostCallback d, object? state) => _work.Enqueue((d, state));
            public void Run() { while (_work.TryDequeue(out var w)) w.Item1(w.Item2); }
        }

        private readonly OneThread _ui = new();
        public readonly PlayerEngine Engine = new() { CrossfadeSeconds = 0 };
        public readonly AppSettings Settings = new() { RepeatPlaylist = false, SkipSilence = true };
        public readonly PlaylistController List;
        public readonly List<(PlaylistItem Item, double At)> Ended = new();
        public double Heard;                       // seconds pulled
        public readonly List<bool> Loud = new();   // each piece that was pulled: was there sound in it?

        public Rig(TempDir dir)
        {
            List = new PlaylistController(Engine, Settings, _ui) { Silence = new SilenceStore(dir.File("silence.json")) };
            List.SongFinished += (i, at) => Ended.Add((i, at.TotalSeconds));
        }

        public PlaylistItem Add(string path, bool measured = true)
        {
            if (measured) List.Silence!.MeasureAsync(path).Wait();
            List.AddTracks(new[] { TrackInfo.Read(path) });
            return List.Items[^1];
        }

        /// <summary>Plays until <paramref name="until"/>. A song that is wanted next is given the time to be opened (sound is pulled faster than real time).</summary>
        public void Pump(Func<bool> until, double most = 120)
        {
            double end = Heard + most;
            while (Heard < end)
            {
                _ui.Run();
                if (until()) return;
                if (Engine.Current is { } c && Engine.Next == null && c.Remaining.TotalSeconds < 2 && List.PeekNext() != null) { Thread.Sleep(5); _ui.Run(); }
                Loud.Add(TestAudio.PullChunk(Engine, out _) > 0.01f);
                Heard += (double)TestAudio.Chunk / PlayerEngine.SampleRate;
            }
            _ui.Run();
        }

        public void Wait(Func<bool> until) { for (int i = 0; i < 1000 && !until(); i++) { Thread.Sleep(5); _ui.Run(); } Assert.True(until()); }

        /// <summary>The longest silence between two sounds, in seconds.</summary>
        public double Gap()
        {
            int most = 0, now = 0;
            foreach (bool loud in Loud.SkipWhile(l => !l).Reverse().SkipWhile(l => !l)) { now = loud ? 0 : now + 1; most = Math.Max(most, now); }
            return (double)most * TestAudio.Chunk / PlayerEngine.SampleRate;
        }

        public void Dispose() => Engine.Dispose();
    }

    [Theory]
    [InlineData(true, 0.35, 0.5, 21)]
    [InlineData(false, 6.9, 7.1, 34)]
    public void The_next_song_starts_when_the_last_sound_has_ended(bool skip, double least, double most, double whole)
    {
        using var r = new Rig(_dir);
        r.Settings.SkipSilence = skip;
        r.Add(Sound("a.wav", (3, 0), (10, 0.5), (4, 0)));
        r.Add(Sound("b.wav", (3, 0), (10, 0.5), (4, 0)));
        r.List.Play();
        r.Pump(() => r.List.CurrentItem == null && r.Heard > 5);
        Assert.InRange(r.Gap(), least, most);
        Assert.InRange(r.Heard, whole - 0.6, whole + 0.6);
        Assert.InRange(r.Loud.TakeWhile(l => !l).Count() * (double)TestAudio.Chunk / PlayerEngine.SampleRate, skip ? 0.05 : 2.9, skip ? 0.2 : 3.1);
        Assert.Equal(2, r.Ended.Count);
        Assert.All(r.Ended, e => Assert.InRange(e.At, skip ? 13.2 : 16.9, skip ? 13.4 : 17.1));
    }

    [Fact]
    public void A_crossfade_mixes_the_songs_and_not_their_silence()
    {
        using var r = new Rig(_dir);
        r.Engine.CrossfadeSeconds = 2;
        r.Add(Sound("a.wav", (3, 0), (20, 0.5), (4, 0)));
        r.Add(Sound("b.wav", (3, 0), (20, 0.5), (4, 0)));
        r.List.Play();
        r.Pump(() => r.List.CurrentItem == null && r.Heard > 5);
        Assert.True(r.Gap() < 0.1, $"{r.Gap()} s of silence");
        Assert.InRange(r.Ended[0].At, 21.2, 21.5);
    }

    [Fact]
    public void A_song_not_measured_yet_goes_to_its_first_sound_as_soon_as_it_is_known()
    {
        using var r = new Rig(_dir);
        var a = r.Add(Sound("a.wav", (3.5, 0), (10, 0.5), (4, 0)), measured: false);
        var b = r.Add(Sound("b.wav", (3, 0), (10, 0.5), (4, 0)), measured: false);
        r.List.Play();
        r.Wait(() => r.Engine.Current!.Position.TotalSeconds > 3);
        Assert.InRange(r.Engine.Current!.Position.TotalSeconds, 3.3, 3.5);
        Assert.InRange(r.Engine.Current.PlayLength.TotalSeconds, 13.7, 13.9);
        Assert.InRange(a.PlayLength.TotalSeconds, 10.3, 10.5);
        r.Wait(() => r.List.Silence!.TryGet(b.Path, out _));        // the one after it is measured ahead of its turn

        // Next: the second song starts at its first sound at once; Previous goes to the first sound too, not into the silence
        r.List.Next();
        r.Wait(() => r.List.CurrentItem == b);
        Assert.InRange(r.Engine.Current!.Position.TotalSeconds, 2.8, 3);
        r.Pump(() => r.Engine.Current!.Position.TotalSeconds > 8);
        r.List.Previous();
        Assert.InRange(r.Engine.Current!.Position.TotalSeconds, 2.8, 3);
        r.List.Previous();
        r.Wait(() => r.List.CurrentItem == a);
        Assert.InRange(r.Engine.Current!.Position.TotalSeconds, 3.3, 3.5);
    }

    [Fact]
    public void Turned_on_or_off_it_counts_for_the_song_on_air()
    {
        using var r = new Rig(_dir);
        r.Settings.SkipSilence = false;
        var a = r.Add(Sound("a.wav", (3, 0), (10, 0.5), (4, 0)));
        r.List.Play();
        r.Pump(() => r.Heard > 6);
        Assert.InRange(r.Engine.Current!.Position.TotalSeconds, 5.9, 6.1);
        Assert.Equal(17, r.Engine.Current.PlayLength.TotalSeconds, 0.05);
        r.Settings.SkipSilence = true;
        r.List.SkipSilenceChanged();
        Assert.InRange(r.Engine.Current.Position.TotalSeconds, 5.9, 6.1);       // (it plays on where it is)
        Assert.Equal(13.3, r.Engine.Current.PlayLength.TotalSeconds, 0.05);
        r.Settings.SkipSilence = false;
        r.List.SkipSilenceChanged();
        Assert.Equal(17, r.Engine.Current.PlayLength.TotalSeconds, 0.05);
        Assert.Equal(17, a.PlayLength.TotalSeconds, 0.05);
    }

    [Fact]
    public void What_is_set_for_a_song_and_ads_stay_as_they_are()
    {
        using var r = new Rig(_dir);
        string path = Sound("a.wav", (3, 0), (30, 0.5), (4, 0));
        TrackVoice Started(Action<PlaylistItem> set)
        {
            var item = r.Add(path);
            set(item);
            r.List.PlayItem(item);
            return r.Engine.Current!;
        }
        var v = Started(i => i.StartSeconds = 12);
        Assert.Equal((12.0, 33.3), (v.Position.TotalSeconds, Math.Round(v.PlayLength.TotalSeconds, 1)));
        v = Started(i => i.CutSeconds = 15);
        Assert.Equal((2.9, 15.0), (Math.Round(v.Position.TotalSeconds, 1), v.PlayLength.TotalSeconds));
        v = Started(i => i.CutSeconds = 35);                           // (set past the last sound: it ends after its last sound)
        Assert.Equal(33.3, v.PlayLength.TotalSeconds, 0.05);
        v = Started(i => i.ResumeSeconds = 20);
        Assert.Equal(20, v.Position.TotalSeconds);
        v = Started(i => i.StartSeconds = 34);                         // (from a place after its last sound: to the end of the file)
        Assert.Equal((34.0, 37.0), (v.Position.TotalSeconds, v.PlayLength.TotalSeconds));
        v = Started(i => i.Sched = new ScheduleMark { RunId = 1, Event = new ScheduledEvent(), Label = "07:00", Ad = new AdMark(null, false) });
        Assert.Equal((0.0, 37.0), (v.Position.TotalSeconds, v.PlayLength.TotalSeconds));
    }

    [Fact]
    public async Task A_file_is_measured_once_and_again_when_it_has_changed()
    {
        string file = _dir.File("silence.json"), path = Sound("a.wav", (3, 0), (10, 0.5), (4, 0));
        var store = new SilenceStore(file);
        Assert.False(store.TryGet(path, out _));
        Is(3, 13, await store.MeasureAsync(path));
        store.Save();
        var again = new SilenceStore(file);
        Assert.True(again.TryGet(path, out var known));
        Is(3, 13, known);
        Sound("a.wav", (2, 0), (10, 0.5));
        Assert.False(again.TryGet(path, out _));
        Is(2, 0, await again.MeasureAsync(path));

        File.WriteAllText(file, "{ damaged");
        Assert.False(new SilenceStore(file).TryGet(path, out _));
        Assert.Null(await store.MeasureAsync(_dir.File("not there.wav")));
    }

    [Fact]
    public void Only_the_part_of_the_shape_that_plays_is_drawn()
    {
        var peaks = Enumerable.Range(0, 100).Select(i => (float)i).ToArray();
        Assert.Same(peaks, WavePeaks.Part(peaks, 1));
        Assert.Equal(75, WavePeaks.Part(peaks, 0.75)!.Length);
        Assert.Null(WavePeaks.Part(null, 0.5));
    }

    [Fact]
    public void The_playlist_shows_the_length_of_the_part_that_is_set()
    {
        var a = new PlaylistItem(new TrackInfo { Path = "a.mp3", Title = "a", Duration = TimeSpan.FromSeconds(22) });
        var told = new List<string?>();
        a.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        Assert.Equal(22, a.ListLength.TotalSeconds);
        a.StartSeconds = 4;
        a.CutSeconds = 10;
        Assert.Equal(6, a.ListLength.TotalSeconds);
        Assert.Equal(2, told.Count(n => n == nameof(PlaylistItem.ListLength)));
        a.StartSeconds = a.CutSeconds = 0;
        a.Sound = new Audio.SoundSpan(3, 17);                // (the silence around a song is not a part set for it)
        Assert.Equal(22, a.ListLength.TotalSeconds);
    }
}
