using RadioPlayer.Core.Audio;

namespace RadioPlayer.Core.Tests;

public class PlayerEngineTests
{
    private const double Sr = PlayerEngine.SampleRate;

    [Fact]
    public void Crossfades_into_prepared_next_track_before_current_ends()
    {
        using var dir = new TempDir();
        var a = TestAudio.Tone(dir, "a.wav", 440, 8);
        var b = TestAudio.Tone(dir, "b.wav", 880, 8);
        using var engine = new PlayerEngine { CrossfadeSeconds = 2 };

        long frames = 0;
        var events = new List<(string Name, double At)>();
        engine.TrackStarted += v => events.Add(("start:" + Path.GetFileName(v.Path), frames / Sr));
        engine.TrackEnded += (v, natural) => events.Add(("end:" + Path.GetFileName(v.Path), frames / Sr));
        TestAudio.SupplyNextOnce(engine, b);
        engine.PlaybackIdle += () => events.Add(("idle", frames / Sr));

        engine.Play(engine.OpenVoice(a));
        // `frames` is updated after each chunk, so events raised inside the next read are stamped with the chunk start.
        TestAudio.Pump(engine, () => events.Any(e => e.Name == "idle"), 30, (f, _) => frames = f);

        var startB = events.Single(e => e.Name == "start:b.wav").At;
        Assert.InRange(startB, 5.9, 6.05);                       // 8s track, 2s crossfade
        Assert.Contains(events, e => e.Name == "end:a.wav");
        Assert.Equal("idle", events.Last().Name);
        Assert.InRange(events.Last().At, 13.9, 14.1);            // B ends at 6 + 8 = 14s
    }

    [Fact]
    public void Gapless_when_crossfade_is_zero()
    {
        using var dir = new TempDir();
        var a = TestAudio.Tone(dir, "a.wav", 440, 4, amp: 0.5);
        var b = TestAudio.Tone(dir, "b.wav", 880, 4, amp: 0.5);
        using var engine = new PlayerEngine { CrossfadeSeconds = 0 };
        TestAudio.SupplyNextOnce(engine, b);

        bool idle = false;
        engine.PlaybackIdle += () => idle = true;
        engine.Play(engine.OpenVoice(a));

        // No chunk between 0.5s and 7.5s may be (near) silent.
        float quietest = 1f;
        TestAudio.Pump(engine, () => idle, 20, (frames, peak) =>
        {
            double t = frames / Sr;
            if (t > 0.5 && t < 7.5) quietest = Math.Min(quietest, peak);
        });
        Assert.True(quietest > 0.2f, $"found a gap: quietest chunk peak was {quietest}");
    }

    [Fact]
    public void Equal_power_crossfade_keeps_level_roughly_constant()
    {
        using var dir = new TempDir();
        var a = TestAudio.Tone(dir, "a.wav", 440, 8, amp: 0.5);
        var b = TestAudio.Tone(dir, "b.wav", 440, 8, amp: 0.5);
        using var engine = new PlayerEngine { CrossfadeSeconds = 3 };
        TestAudio.SupplyNextOnce(engine, b);
        engine.Play(engine.OpenVoice(a));

        float peakMax = 0;
        TestAudio.Pump(engine, () => false, 10, (_, p) => peakMax = Math.Max(peakMax, p));
        Assert.InRange(peakMax, 0.45f, 0.76f); // 0.5 steady, never more than 0.5*sqrt(2) when the same tone overlaps
    }

    [Fact]
    public void Pause_freezes_position_and_resume_continues()
    {
        using var dir = new TempDir();
        var a = TestAudio.Tone(dir, "a.wav", 440, 10);
        using var engine = new PlayerEngine();
        var v = engine.OpenVoice(a);
        engine.Play(v);

        TestAudio.Pump(engine, () => false, 1);
        engine.Pause();
        TestAudio.Pump(engine, () => false, 0.5);          // lets the 80 ms fade finish
        var frozen = v.Position;
        TestAudio.Pump(engine, () => false, 2);
        Assert.Equal(frozen, v.Position);
        Assert.True(engine.IsPaused);

        engine.Resume();
        TestAudio.Pump(engine, () => false, 1);
        Assert.True(v.Position > frozen + TimeSpan.FromSeconds(0.9));
    }

    [Fact]
    public void Stop_fades_out_and_reports_idle()
    {
        using var dir = new TempDir();
        var a = TestAudio.Tone(dir, "a.wav", 440, 10);
        using var engine = new PlayerEngine();
        bool idle = false;
        engine.PlaybackIdle += () => idle = true;
        engine.Play(engine.OpenVoice(a));
        TestAudio.Pump(engine, () => false, 0.5);
        engine.Stop(0.3);
        Assert.True(idle);

        float last = 1;
        TestAudio.Pump(engine, () => false, 1, (_, p) => last = p);
        Assert.True(last < 0.001f);
    }

    [Fact]
    public void Cart_ducks_the_playlist_and_restores_it_afterwards()
    {
        using var dir = new TempDir();
        var music = TestAudio.Tone(dir, "music.wav", 220, 12, amp: 0.5);
        var jingle = TestAudio.Tone(dir, "jingle.wav", 3000, 2, amp: 0.0);   // silent jingle: isolates the ducking
        using var engine = new PlayerEngine { DuckLevel = 0.3f };
        engine.Play(engine.OpenVoice(music));

        float before = 0, during = 0, after = 0;
        TestAudio.Pump(engine, () => false, 1, (_, p) => before = p);
        engine.PlayCart(jingle);
        TestAudio.Pump(engine, () => false, 1, (_, p) => during = p);     // jingle is 2 s long: still ducking
        TestAudio.Pump(engine, () => false, 2.5, (_, p) => { });          // jingle ends
        TestAudio.Pump(engine, () => false, 1.5, (_, p) => after = p);

        Assert.InRange(before, 0.45f, 0.51f);
        Assert.InRange(during, 0.13f, 0.2f);   // 0.5 * 0.3 = 0.15
        Assert.InRange(after, 0.45f, 0.51f);
        Assert.Equal(0, engine.ActiveCarts);
    }

    [Fact]
    public void Plays_files_with_other_sample_rates_and_mono()
    {
        using var dir = new TempDir();
        var a = TestAudio.Tone(dir, "a48.wav", 440, 3, rate: 48000, channels: 1);
        using var engine = new PlayerEngine();
        var v = engine.OpenVoice(a);
        Assert.InRange(v.Length.TotalSeconds, 2.99, 3.01);

        bool idle = false;
        engine.PlaybackIdle += () => idle = true;
        engine.Play(v);
        long frames = TestAudio.Pump(engine, () => idle, 10);
        Assert.InRange(frames / Sr, 2.9, 3.2);   // resampled length stays about 3 s
    }

    [Fact]
    public void Manual_play_crossfades_out_the_current_track()
    {
        using var dir = new TempDir();
        var a = TestAudio.Tone(dir, "a.wav", 440, 20);
        var b = TestAudio.Tone(dir, "b.wav", 880, 20);
        using var engine = new PlayerEngine();
        var started = new List<string>();
        var ended = new List<(string, bool)>();
        engine.TrackStarted += v => started.Add(Path.GetFileName(v.Path));
        engine.TrackEnded += (v, n) => ended.Add((Path.GetFileName(v.Path), n));

        engine.Play(engine.OpenVoice(a));
        TestAudio.Pump(engine, () => false, 1);
        engine.Play(engine.OpenVoice(b), fadeOutSeconds: 1);
        TestAudio.Pump(engine, () => false, 2);

        Assert.Equal(new[] { "a.wav", "b.wav" }, started);
        Assert.Single(ended);
        Assert.Equal("b.wav", Path.GetFileName(engine.Current!.Path));
    }
}

