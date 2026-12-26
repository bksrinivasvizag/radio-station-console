using System.IO;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Threading;
using RadioPlayer.Controls;
using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;

namespace RadioPlayer;

/// <summary>
/// The On-air card at the top, laid out as a player deck: a red dot and ON AIR, where the song came from beside it
/// ("AUTO · clock “Telugu Hits” · Songs"), the title with artist · album (year), the song's waveform filling up as it plays,
/// and the times with the file type and bit rate.
/// </summary>
public partial class MainWindow
{
    private const int PeakCacheSize = 40;
    private readonly Dictionary<string, float[]> _peakCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _peakOrder = new();
    private CancellationTokenSource? _peakCts;
    private string? _onAirPath;
    private string _onAirFormat = "";        // "MP3 128 kbit/s", shown after the end time

    private void ShowOnAirCard(PlaylistItem? item)
    {
        if (item == null)
        {
            AutoText.Text = "";
            ToolTip.SetTip(AutoText, null);
            ShowPeaks(null);
            OnAirProgress.Value = 0;
            _onAirFormat = "";
            _onAirPath = null;
            _peakCts?.Cancel();
            return;
        }

        ArtistText.Text = ArtistLine(item);
        AutoText.Text = SourceText(item);
        ToolTip.SetTip(AutoText, $"Picked from: {SourceText(item)}\n{item.Path}");

        if (string.Equals(_onAirPath, item.Path, StringComparison.OrdinalIgnoreCase)) return;   // the same file again (loop one)
        _onAirPath = item.Path;
        _onAirFormat = Path.GetExtension(item.Path).TrimStart('.').ToUpperInvariant();
        _peakCts?.Cancel();
        var cts = _peakCts = new CancellationTokenSource();
        _peakCache.TryGetValue(item.Path, out var known);
        ShowPeaks(known);

        // the bit rate and the song's shape are read beside the playback, at low priority (the file is decoded once more)
        string path = item.Path;
        var reader = new Thread(() =>
        {
            string format = TrackInfo.ReadFormat(path);
            float[]? peaks = known ?? WavePeaks.Read(path, WaveBar.Bars, cts.Token);
            Dispatcher.UIThread.Post(() =>
            {
                if (cts.IsCancellationRequested || _onAirPath != path) return;
                _onAirFormat = format;
                if (peaks == null) return;
                ShowPeaks(peaks);
                RememberPeaks(path, peaks);
            });
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "On-air waveform" };
        reader.Start();
    }

    private float[]? _peaks;                 // the shape of the whole file
    private double _peaksPart = 1;

    private void ShowPeaks(float[]? peaks)
    {
        _peaks = peaks;
        _peaksPart = -1;
        FitPeaks();
    }

    /// <summary>A song that stops before the end of its file (a part of it, or the silence at its end is skipped): only what plays is drawn.</summary>
    private void FitPeaks()
    {
        double part = _engine.Current is { } v && v.Length > TimeSpan.Zero ? Math.Clamp(v.PlayLength / v.Length, 0, 1) : 1;
        if (Math.Abs(part - _peaksPart) < 0.002) return;
        _peaksPart = part;
        OnAirProgress.Peaks = SeekBar.Peaks = WavePeaks.Part(_peaks, part);
    }

    private void RememberPeaks(string path, float[] peaks)
    {
        if (_peakCache.ContainsKey(path)) return;
        _peakCache[path] = peaks;
        _peakOrder.Enqueue(path);
        while (_peakOrder.Count > PeakCacheSize) _peakCache.Remove(_peakOrder.Dequeue());
    }

    /// <summary>"Chakri, Ravi Varma · Soggadu (2005)".</summary>
    private static string ArtistLine(PlaylistItem item)
    {
        string album = item.Album.Trim();
        if (item.Info.Year > 0) album = album.Length > 0 ? $"{album} ({item.Info.Year})" : item.Info.Year.ToString();
        return string.Join(" · ", new[] { item.Artist.Trim(), album }.Where(s => s.Length > 0));
    }

    /// <summary>Where the song was picked from ("Playlist" when that is not known, e.g. songs added before this was recorded).</summary>
    private static string SourceText(PlaylistItem item) => string.IsNullOrWhiteSpace(item.Source) ? "Playlist" : item.Source;
}
