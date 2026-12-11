using NAudio.Wave.SampleProviders;

namespace RadioPlayer.Core.Audio;

/// <summary>Playing a short test tone on a sound card (through whichever <see cref="AudioBackend"/> is active).</summary>
public static class AudioDevices
{
    /// <summary>
    /// Plays a short beep on the chosen card, so the operator can tell which speakers belong to which card.
    /// A card that is not there is an error unless <paramref name="allowDefault"/> (then it is the default card); the pre-listen
    /// card passes false so that it never moves to the on-air card. Returns an error text, or null when the tone was played.
    /// </summary>
    public static async Task<string?> TestBeepAsync(string? deviceId, bool allowDefault, CancellationToken ct = default)
    {
        try
        {
            var tone = new SignalGenerator(PlayerEngine.SampleRate, 2) { Gain = 0.18, Frequency = 880, Type = SignalGeneratorType.Sin };
            var shaped = new OffsetSampleProvider(tone) { Take = TimeSpan.FromMilliseconds(750) };
            var fade = new FadeInOutSampleProvider(shaped, true);
            fade.BeginFadeIn(40);

            using var output = AudioBackend.Current.OpenOutput(fade, deviceId, allowDefault);
            await Task.Delay(900, ct);
            return null;
        }
        catch (OperationCanceledException) { return null; }
        catch (AudioDeviceUnavailableException) { return "That sound card is not available. Plug it in or choose another one."; }
        catch (Exception ex) { return "Could not play the test tone: " + ex.Message; }
    }
}
