using RadioPlayer.Core.Audio;

namespace RadioPlayer.Core.Recording;

/// <summary>
/// The Recorder's source "What this player plays": the music as it goes to the on-air sound card, with the volume, fades and
/// jingles as they are. Songs pre-listened on the other card are not in it. Nothing comes while the sound card is not running.
/// </summary>
public sealed class PlayerTapCapture : IAudioCapture
{
    private readonly PlayerEngine _engine;
    private bool _on;

    public PlayerTapCapture(PlayerEngine engine) => _engine = engine;

    public int SampleRate => PlayerEngine.SampleRate;
    public event Action<float[], int, int>? Samples;
    public event Action<Exception?>? Stopped { add { } remove { } }        // (the player's own sound never goes away)

    public void Start()
    {
        if (_on) return;
        _on = true;
        _engine.OutputRead += OnRead;
    }

    private void OnRead(float[] buffer, int offset, int frames) => Samples?.Invoke(buffer, offset, frames);

    public void Dispose()
    {
        if (!_on) return;
        _on = false;
        _engine.OutputRead -= OnRead;
    }
}
