using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RadioPlayer.Core.YouTube;

/// <summary>
/// YouTube (sound only) through yt-dlp, ported from BK Audio Player's youtube.js. OS-neutral: every process start goes through
/// <see cref="IProcessRunner"/>, and the service never downloads anything itself (installing yt-dlp is <see cref="YtDlpInstaller"/>'s job).
///
/// Rules this class keeps:
///  - user text never reaches a command line except as a validated https YouTube URL (rebuilt from its ids) or inside <c>ytsearchN:</c>;
///  - there are no pass-through arguments;
///  - every failure is a <see cref="YouTubeException"/> with a <see cref="YouTubeErrorKind"/>; cancellation is <see cref="YouTubeErrorKind.Cancelled"/>.
/// </summary>
public sealed class YouTubeService
{
    private const int MaxSearchResults = 50;
    private const int MaxQueryLength = 200;
    private const int MaxCachedStreams = 256;

    // like BK: an audio-only https stream when YouTube has one, otherwise the smallest video feed
    private const string StreamFormat = "bestaudio[protocol=https]/bestaudio[protocol=http]/bestaudio/best[height<=360]/best";
    private const string StreamTemplate = "%(.{url,duration,http_headers,live_status,protocol})j";

    private static readonly TimeSpan LiveStreamLifetime = TimeSpan.FromMinutes(2);   // a live address stops giving sound when the broadcast ends
    private static readonly TimeSpan ExpiryMargin = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan MaxStreamLifetime = TimeSpan.FromHours(5);
    private static readonly TimeSpan DefaultStreamLifetime = TimeSpan.FromHours(3);

    private static readonly Regex ExpireParam = new(@"[?&]expire=(\d{1,12})", RegexOptions.CultureInvariant);
    private static readonly Regex PercentLine = new(@"([0-9]+(?:\.[0-9]+)?)\s*%", RegexOptions.CultureInvariant);

    private readonly YouTubeOptions _options;
    private readonly IProcessRunner _runner;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _heavyGate = new(1, 1);          // one download / conversion at a time (as in BK)
    private readonly object _streamLock = new();
    private readonly Dictionary<string, YouTubeStream> _streams = new(StringComparer.Ordinal);

    public YtDlpLocator Locator { get; }

    /// <summary>Raised (possibly from a worker thread) when a call succeeded but the tool reported a problem worth telling the user about.</summary>
    public event Action<YouTubeWarning>? Warning;

    /// <param name="runner">Null = the real <see cref="ProcessRunner"/>. Tests pass a fake.</param>
    /// <param name="locator">Null = a locator over <see cref="YouTubeOptions.ToolsDirectory"/> and PATH.</param>
    /// <param name="clock">Null = the system clock. Tests pass one they can advance (stream-address expiry).</param>
    public YouTubeService(YouTubeOptions options, IProcessRunner? runner = null, YtDlpLocator? locator = null, TimeProvider? clock = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _runner = runner ?? new ProcessRunner();
        _clock = clock ?? TimeProvider.System;
        Locator = locator ?? new YtDlpLocator(options.ToolsDirectory);
    }

    public YouTubeOptions Options => _options;

    /// <summary>What is installed right now (cheap: file-exists checks only).</summary>
    public YouTubeToolStatus GetToolStatus() => new(Locator.FindYtDlp(), Locator.FindFfmpeg(), Locator.FindJsRuntime());

    // ------------------------------------------------------------------ metadata

    /// <summary>Search YouTube: <c>ytsearchN:query</c> with <c>--flat-playlist -J</c>. A blank query returns an empty list without running anything.</summary>
    public Task<IReadOnlyList<YouTubeVideo>> SearchAsync(string query, int max = 10, CancellationToken cancellationToken = default)
        => Guard<IReadOnlyList<YouTubeVideo>>(cancellationToken, async () =>
        {
            var q = NormalizeQuery(query);
            if (q.Length == 0) return Array.Empty<YouTubeVideo>();
            int n = Math.Clamp(max, 1, MaxSearchResults);

            var res = await RunYtDlpAsync(
                new[] { "--flat-playlist", "--ignore-errors", "-J", $"ytsearch{n}:{q}" },
                _options.CommandTimeout, null, true, cancellationToken).ConfigureAwait(false);

            using var doc = YtDlpJson.ParseFirstObject(res.StdoutLines) ?? throw FailureOf(res);
            var list = YtDlpJson.ParseEntries(doc.RootElement);
            if (list.Count == 0 && res.ExitCode != 0) throw FailureOf(res);
            ReportWarnings(res);
            return list;
        });

    /// <summary>A playlist's title and videos (flat listing: titles, durations, channels; private/deleted entries are flagged).</summary>
    public Task<YouTubePlaylist> GetPlaylistAsync(string url, CancellationToken cancellationToken = default)
        => Guard(cancellationToken, async () =>
        {
            var info = YouTubeUrl.Parse(url);
            var playlistUrl = info.PlaylistUrl
                ?? throw new YouTubeException(YouTubeErrorKind.Other, "That link is a single video, not a playlist.");

            var res = await RunYtDlpAsync(
                new[] { "--flat-playlist", "--ignore-errors", "-J", playlistUrl },
                _options.CommandTimeout, null, true, cancellationToken).ConfigureAwait(false);

            using var doc = YtDlpJson.ParseFirstObject(res.StdoutLines) ?? throw FailureOf(res);
            var root = doc.RootElement;
            var entries = YtDlpJson.ParseEntries(root);
            if (entries.Count == 0)
                throw res.ExitCode != 0
                    ? FailureOf(res)
                    : new YouTubeException(YouTubeErrorKind.Unavailable, "This playlist is empty or not available.");

            ReportWarnings(res);
            var rootId = YtDlpJson.Str(root, "id");
            return new YouTubePlaylist(
                YouTubeUrl.IsValidId(rootId) ? rootId! : info.PlaylistId!,
                YtDlpJson.Str(root, "title") ?? "",
                YtDlpJson.Str(root, "channel") ?? YtDlpJson.Str(root, "uploader") ?? "",
                playlistUrl,
                entries);
        });

    /// <summary>One video's metadata (<c>-J --no-playlist</c>). A watch link that also carries a list id means the video only.</summary>
    public Task<YouTubeVideo> GetVideoAsync(string url, CancellationToken cancellationToken = default)
        => Guard(cancellationToken, async () =>
        {
            var videoUrl = RequireVideoUrl(url);

            var res = await RunYtDlpAsync(
                new[] { "--no-playlist", "--ignore-no-formats-error", "-J", videoUrl },
                _options.CommandTimeout, null, true, cancellationToken).ConfigureAwait(false);

            using var doc = YtDlpJson.ParseFirstObject(res.StdoutLines) ?? throw FailureOf(res);
            var root = doc.RootElement;
            var video = root.TryGetProperty("entries", out _)
                ? YtDlpJson.ParseEntries(root).FirstOrDefault()
                : YtDlpJson.ParseVideo(root);
            if (video == null) throw res.ExitCode != 0 ? FailureOf(res) : new YouTubeException(YouTubeErrorKind.Unavailable, "This video is not available.");

            ReportWarnings(res);
            return video;
        });

    // ------------------------------------------------------------------ stream address

    /// <summary>
    /// A direct audio address for the video (best audio, https when possible). Addresses expire, so results are cached in memory
    /// until shortly before their expiry (<see cref="YouTubeStream.ExpiresAt"/>). The audio engine cannot play a URL, so the supported
    /// route to put YouTube on air is <see cref="YouTubeTrackSource"/> (save into the cache folder, then enqueue the file); this is for
    /// callers that want the address itself (previewing, handing to another player).
    /// </summary>
    public Task<YouTubeStream> ResolveStreamUrlAsync(string url, CancellationToken cancellationToken = default)
        => Guard(cancellationToken, async () =>
        {
            var info = YouTubeUrl.Parse(url);
            var id = info.VideoId ?? throw new YouTubeException(YouTubeErrorKind.Other, "That link is a playlist, not a single video.");

            if (TryGetCachedStream(id, out var cached)) return cached;

            var res = await RunYtDlpAsync(
                new[] { "--no-playlist", "-f", StreamFormat, "-O", StreamTemplate, YouTubeUrl.WatchUrl(id) },
                _options.CommandTimeout, null, true, cancellationToken).ConfigureAwait(false);

            using var doc = YtDlpJson.ParseFirstObject(res.StdoutLines) ?? throw FailureOf(res);
            var root = doc.RootElement;

            var liveStatus = YtDlpJson.Str(root, "live_status");
            if (liveStatus == "is_upcoming")
                throw new YouTubeException(YouTubeErrorKind.Unavailable, "This live stream has not started yet.");

            var address = YtDlpJson.Str(root, "url");
            if (string.IsNullOrEmpty(address))
            {
                throw res.StderrLines.Any(YouTubeErrorClassifier.IsJsRuntimeWarning)
                    ? new YouTubeException(YouTubeErrorKind.NeedsJsRuntime, "YouTube needs a JavaScript runtime that was not found. Install Deno (or Node.js) and try again.")
                    : new YouTubeException(YouTubeErrorKind.Unavailable, "No sound found for this video.");
            }
            if (!Uri.TryCreate(address, UriKind.Absolute, out var parsed) ||
                (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp))
                throw new YouTubeException(YouTubeErrorKind.Other, "YouTube returned an address that cannot be used.");

            bool live = liveStatus == "is_live";
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("http_headers", out var h) && h.ValueKind == JsonValueKind.Object)
                foreach (var p in h.EnumerateObject())
                    if (p.Value.ValueKind == JsonValueKind.String) headers[p.Name] = p.Value.GetString() ?? "";

            var now = _clock.GetUtcNow();
            var stream = new YouTubeStream(id, address, live ? 0 : YtDlpJson.Num(root, "duration") ?? 0, live, headers, ComputeExpiry(address, live, now));

            ReportWarnings(res);
            if (stream.ExpiresAt > now) StoreStream(stream, now);
            return stream;
        });

    /// <summary>Forget a cached stream address (for example after playing it failed with 403 / 404).</summary>
    public void InvalidateStreamUrl(string url)
    {
        if (!YouTubeUrl.TryParse(url, out var info) || info.VideoId == null) return;
        lock (_streamLock) _streams.Remove(info.VideoId);
    }

    public void ClearStreamCache()
    {
        lock (_streamLock) _streams.Clear();
    }

    private bool TryGetCachedStream(string id, out YouTubeStream stream)
    {
        lock (_streamLock)
        {
            if (_streams.TryGetValue(id, out var s))
            {
                if (s.ExpiresAt > _clock.GetUtcNow()) { stream = s; return true; }
                _streams.Remove(id);
            }
        }
        stream = null!;
        return false;
    }

    private void StoreStream(YouTubeStream stream, DateTimeOffset now)
    {
        lock (_streamLock)
        {
            if (_streams.Count >= MaxCachedStreams)
            {
                foreach (var key in _streams.Where(kv => kv.Value.ExpiresAt <= now).Select(kv => kv.Key).ToList())
                    _streams.Remove(key);
                if (_streams.Count >= MaxCachedStreams)
                {
                    var oldest = _streams.OrderBy(kv => kv.Value.ExpiresAt).First().Key;
                    _streams.Remove(oldest);
                }
            }
            _streams[stream.VideoId] = stream;
        }
    }

    /// <summary>Same rules as BK: live = 2 min; else the address's own expire= minus 10 min (at most 5 h); else 3 h.</summary>
    private static DateTimeOffset ComputeExpiry(string address, bool live, DateTimeOffset now)
    {
        if (live) return now + LiveStreamLifetime;
        var m = ExpireParam.Match(address);
        if (m.Success && long.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var unix) && unix < 253_402_300_000)
        {
            var byAddress = DateTimeOffset.FromUnixTimeSeconds(unix) - ExpiryMargin;
            var cap = now + MaxStreamLifetime;
            return byAddress < cap ? byAddress : cap;
        }
        return now + DefaultStreamLifetime;
    }

    // ------------------------------------------------------------------ saving audio

    /// <summary>
    /// Downloads the video's audio and converts it to MP3 (<c>-x --audio-format mp3</c>) into <paramref name="folder"/>, named
    /// <c>Title [id].mp3</c> (title sanitised and cut at 150 bytes). Nothing is tagged; the caller adds the file to the library.
    /// Needs ffmpeg. One download runs at a time; others wait. Returns the full path of the finished file.
    /// </summary>
    public Task<string> SaveAudioAsync(string url, string folder, IProgress<YouTubeProgress>? progress = null, CancellationToken cancellationToken = default)
        => Guard(cancellationToken, async () =>
        {
            var videoUrl = RequireVideoUrl(url);
            var dir = RequireFolder(folder);
            // mp3 conversion cannot work without ffmpeg: say so before downloading anything
            if (Locator.FindFfmpeg() == null) throw NeedsFfmpeg();

            await _heavyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                Directory.CreateDirectory(dir);
                progress?.Report(new YouTubeProgress(YouTubeProgressStage.Starting, 0));

                string? reported = null;
                bool converting = false;
                void OnLine(string line)
                {
                    if (line.StartsWith("RPP ", StringComparison.Ordinal))
                    {
                        var m = PercentLine.Match(line);
                        if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
                        {
                            progress?.Report(new YouTubeProgress(YouTubeProgressStage.Downloading, Math.Min(99, Math.Floor(pct))));
                            if (pct >= 100 && !converting)
                            {
                                converting = true;
                                progress?.Report(new YouTubeProgress(YouTubeProgressStage.Converting, 100));
                            }
                        }
                    }
                    else if (line.StartsWith("RPF ", StringComparison.Ordinal))
                    {
                        try
                        {
                            var path = JsonSerializer.Deserialize<string>(line.AsSpan(4));
                            if (!string.IsNullOrWhiteSpace(path)) reported = path;
                        }
                        catch (JsonException) { /* not a path line */ }
                    }
                }

                var args = new List<string>
                {
                    "--no-playlist",
                    "-f", "bestaudio/best",
                    "-x", "--audio-format", "mp3", "--audio-quality", _options.NormalizedQuality + "K",
                    "--no-mtime", "--no-overwrites", "--windows-filenames",
                    "--newline", "--progress", "--progress-template", "download:RPP %(progress._percent_str)s",
                    "-P", dir,
                    "-o", YouTubeFileNames.OutputTemplate,
                    "--print", "after_move:RPF %(filepath)j",
                    videoUrl
                };

                var res = await RunYtDlpAsync(args, _options.SaveTimeout, OnLine, true, cancellationToken).ConfigureAwait(false);
                if (res.ExitCode != 0) throw FailureOf(res);
                if (reported == null)
                    throw new YouTubeException(YouTubeErrorKind.Other, "The download finished but the saved file could not be identified.");

                var full = Path.GetFullPath(reported);
                if (!YouTubeFileNames.IsInside(dir, full) ||
                    !full.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ||
                    !File.Exists(full))
                    throw new YouTubeException(YouTubeErrorKind.Other, "The converted MP3 file could not be found. Converting the sound may have failed.");

                ReportWarnings(res);
                progress?.Report(new YouTubeProgress(YouTubeProgressStage.Done, 100));
                return full;
            }
            finally
            {
                _heavyGate.Release();
            }
        });

    /// <summary>
    /// Pulls the first audio track out of a video file (mp4, mkv, webm...) as an MP3 with ffmpeg. The MP3 goes next to the video
    /// (or into <paramref name="outputFolder"/>), named after it, never overwriting an existing file. An .mp3 input is returned unchanged.
    /// </summary>
    public Task<string> ExtractAudioFromVideoFileAsync(string videoFile, string? outputFolder = null, CancellationToken cancellationToken = default)
        => Guard(cancellationToken, async () =>
        {
            if (string.IsNullOrWhiteSpace(videoFile))
                throw new YouTubeException(YouTubeErrorKind.Other, "Choose a video file first.");
            var input = Path.GetFullPath(videoFile);
            if (!File.Exists(input))
                throw new YouTubeException(YouTubeErrorKind.Other, "That file was not found.");
            if (string.Equals(Path.GetExtension(input), ".mp3", StringComparison.OrdinalIgnoreCase)) return input;

            var ffmpeg = Locator.FindFfmpeg() ?? throw NeedsFfmpeg();
            var outDir = string.IsNullOrWhiteSpace(outputFolder) ? Path.GetDirectoryName(input)! : RequireFolder(outputFolder);

            await _heavyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            string? part = null;
            try
            {
                Directory.CreateDirectory(outDir);
                var baseName = YouTubeFileNames.Sanitize(Path.GetFileNameWithoutExtension(input));
                var finalPath = YouTubeFileNames.UniquePath(outDir, baseName, ".mp3");
                part = finalPath + ".part";
                if (File.Exists(part)) File.Delete(part);   // a stale leftover; ffmpeg runs with -n

                var args = new[]
                {
                    "-hide_banner", "-nostdin", "-loglevel", "error", "-n",
                    "-i", input,
                    "-map", "0:a:0", "-vn", "-sn", "-dn",
                    "-codec:a", "libmp3lame", "-b:a", _options.NormalizedQuality + "k",
                    "-f", "mp3", part
                };

                ProcessResult res;
                try
                {
                    res = await _runner.RunAsync(new ProcessRequest(ffmpeg.Path, args) { Timeout = _options.SaveTimeout }, cancellationToken).ConfigureAwait(false);
                }
                catch (ProcessStartException ex)
                {
                    throw new YouTubeException(YouTubeErrorKind.NeedsFfmpeg, "ffmpeg could not be started.", ex.Message, ex);
                }

                if (res.TimedOut) throw new YouTubeException(YouTubeErrorKind.Other, "Extracting the audio took too long and was stopped.");
                if (res.ExitCode != 0 || !File.Exists(part))
                {
                    var text = string.Join("\n", res.StderrLines);
                    if (Regex.IsMatch(text, @"matches no streams|does not contain any stream|no audio", RegexOptions.IgnoreCase))
                        throw new YouTubeException(YouTubeErrorKind.Unavailable, "That file has no audio track.", ExtractLast(res));
                    throw new YouTubeException(YouTubeErrorKind.Other, "ffmpeg could not extract the audio from that file.", ExtractLast(res));
                }

                File.Move(part, finalPath);   // no overwrite: fails rather than replace a file that appeared meanwhile
                part = null;
                return finalPath;
            }
            finally
            {
                if (part != null) { try { File.Delete(part); } catch { /* best effort */ } }
                _heavyGate.Release();
            }
        });

    // ------------------------------------------------------------------ the tool itself

    // ------------------------------------------------------------------ BK Audio Player's saving: MP3 or the original sound (M4A)

    /// <summary>
    /// Saves the video's sound into <paramref name="folder"/> as BK Audio Player does: an MP3 of <paramref name="qualityKbps"/> (needs ffmpeg),
    /// or with <see cref="YouTubeOptions.OriginalQuality"/> the original sound as M4A, not converted. Without ffmpeg an MP3 is saved as the
    /// original M4A instead when <paramref name="originalWithoutFfmpeg"/> (the player plays both) — so YouTube works with yt-dlp alone.
    /// With ffmpeg the title and channel are written into the file. Named "Title [id].mp3" / ".m4a". One save at a time (others wait);
    /// stopped after 3 hours, or when nothing has moved for 5 minutes. Returns the saved file.
    /// </summary>
    public Task<string> SaveSoundAsync(string url, string folder, int qualityKbps, bool originalWithoutFfmpeg = true,
                                       IProgress<YouTubeProgress>? progress = null, CancellationToken cancellationToken = default)
        => Guard(cancellationToken, async () =>
        {
            var videoUrl = RequireVideoUrl(url);
            var dir = RequireFolder(folder);
            bool ffmpeg = Locator.FindFfmpeg() != null;
            bool original = qualityKbps <= 0;
            if (!original && !ffmpeg)
            {
                if (!originalWithoutFfmpeg) throw NeedsFfmpeg();
                original = true;
            }
            int kbps = qualityKbps is 128 or 192 or 256 or 320 ? qualityKbps : 192;

            await _heavyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                Directory.CreateDirectory(dir);
                progress?.Report(new YouTubeProgress(YouTubeProgressStage.Starting, 0));

                string? reported = null;
                bool converting = false;
                void OnLine(string line)
                {
                    if (line.StartsWith("RPP ", StringComparison.Ordinal))
                    {
                        var m = PercentLine.Match(line);
                        if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
                        {
                            progress?.Report(new YouTubeProgress(YouTubeProgressStage.Downloading, Math.Min(99, Math.Floor(pct))));
                            if (pct >= 100 && !converting && ffmpeg)
                            {
                                converting = true;
                                progress?.Report(new YouTubeProgress(YouTubeProgressStage.Converting, 100));
                            }
                        }
                    }
                    else if (line.StartsWith("RPF ", StringComparison.Ordinal))
                    {
                        try
                        {
                            var path = JsonSerializer.Deserialize<string>(line.AsSpan(4));
                            if (!string.IsNullOrWhiteSpace(path)) reported = path;
                        }
                        catch (JsonException) { /* not a path line */ }
                    }
                }

                var args = new List<string> { "--no-playlist" };
                if (original && ffmpeg)      // the AAC sound as it is (copied, not converted; a video with only Opus sound is made AAC)
                    args.AddRange(new[] { "-f", "bestaudio[ext=m4a]/bestaudio/best", "-x", "--audio-format", "m4a", "--embed-metadata" });
                else if (original)           // yt-dlp alone: only the AAC (M4A) sound can be kept without converting
                    args.AddRange(new[] { "-f", "bestaudio[ext=m4a]/bestaudio[acodec^=mp4a]" });
                else
                    args.AddRange(new[] { "-f", "bestaudio/best", "-x", "--audio-format", "mp3", "--audio-quality", kbps + "K", "--embed-metadata" });
                args.AddRange(new[]
                {
                    "--no-mtime", "--no-overwrites", "--windows-filenames",
                    "--newline", "--progress", "--progress-template", "download:RPP %(progress._percent_str)s",
                    "-P", dir,
                    "-o", YouTubeFileNames.OutputTemplate,
                    "--print", "after_move:RPF %(filepath)j",
                    videoUrl
                });

                var res = await RunYtDlpAsync(args, _options.SaveTimeout, OnLine, true, cancellationToken, _options.SaveStallTimeout, () => converting).ConfigureAwait(false);
                if (res.ExitCode != 0)
                {
                    if (original && !ffmpeg && res.StderrLines.Any(l => l.Contains("Requested format is not available", StringComparison.OrdinalIgnoreCase)))
                        throw new YouTubeException(YouTubeErrorKind.NeedsFfmpeg,
                            $"This video has no M4A sound that can be kept as it is. ffmpeg is needed to convert it: install ffmpeg yourself and put {ToolPlatform.Current.FfmpegName} in the tools folder.");
                    throw FailureOf(res);
                }
                if (reported == null)
                    throw new YouTubeException(YouTubeErrorKind.Other, "The download finished but the saved file could not be identified.");

                var full = Path.GetFullPath(reported);
                string ext = Path.GetExtension(full).ToLowerInvariant();
                if (!YouTubeFileNames.IsInside(dir, full) || ext is not (".mp3" or ".m4a") || !File.Exists(full))
                    throw new YouTubeException(YouTubeErrorKind.Other, "The saved sound file could not be found. Converting the sound may have failed — try “Original sound (M4A)”.");

                ReportWarnings(res);
                progress?.Report(new YouTubeProgress(YouTubeProgressStage.Done, 100));
                return full;
            }
            finally
            {
                _heavyGate.Release();
            }
        });

    /// <summary>
    /// What a channel's live page plays now (BK Audio Player's live channels): the broadcast, with <see cref="YouTubeVideo.IsLive"/>
    /// (or <see cref="YouTubeVideo.IsUpcoming"/> for one that is coming). Throws <see cref="YouTubeErrorKind.Unavailable"/>
    /// "The channel is not live now" when nothing is on.
    /// </summary>
    public Task<YouTubeVideo> LiveNowAsync(string liveUrl, CancellationToken cancellationToken = default)
        => Guard(cancellationToken, async () =>
        {
            if (!YouTubeUrl.TryParse(liveUrl, out var info) || info.LiveUrl == null)
                throw new YouTubeException(YouTubeErrorKind.Other,
                    "That is not a channel’s live page — it looks like youtube.com/channel/UC…/live or youtube.com/@name/live.");

            var res = await RunYtDlpAsync(
                new[] { "--no-playlist", "--ignore-no-formats-error", "--skip-download", "-J", info.LiveUrl },
                _options.CommandTimeout, null, true, cancellationToken).ConfigureAwait(false);

            static bool NotLive(string l) => l.Contains("not currently live", StringComparison.OrdinalIgnoreCase)
                                             || l.Contains("is offline", StringComparison.OrdinalIgnoreCase)
                                             || l.Contains("not live", StringComparison.OrdinalIgnoreCase);
            using var doc = YtDlpJson.ParseFirstObject(res.StdoutLines);
            if (doc == null)
                throw res.StderrLines.Any(NotLive) ? new YouTubeException(YouTubeErrorKind.Unavailable, "The channel is not live now.") : FailureOf(res);
            var root = doc.RootElement;
            if (root.TryGetProperty("entries", out _))          // the channel's page, not a broadcast
                throw new YouTubeException(YouTubeErrorKind.Unavailable, "The channel is not live now.");
            var video = YtDlpJson.ParseVideo(root) ?? throw new YouTubeException(YouTubeErrorKind.Unavailable, "The channel is not live now.");
            ReportWarnings(res);
            return video;
        });

    /// <summary>yt-dlp's version string (e.g. "2025.11.12"); throws <see cref="YouTubeErrorKind.ToolMissing"/> when it is not installed.</summary>
    public Task<string> GetYtDlpVersionAsync(CancellationToken cancellationToken = default)
        => Guard(cancellationToken, async () =>
        {
            var res = await RunYtDlpAsync(new[] { "--version" }, TimeSpan.FromSeconds(30), null, false, cancellationToken).ConfigureAwait(false);
            if (res.ExitCode != 0) throw FailureOf(res);
            return (res.StdoutLines.LastOrDefault(l => l.Trim().Length > 0) ?? "").Trim();
        });

    // ------------------------------------------------------------------ plumbing

    private async Task<ProcessResult> RunYtDlpAsync(IEnumerable<string> args, TimeSpan timeout, Action<string>? onStdout, bool withCommonArgs, CancellationToken ct,
                                                    TimeSpan? stall = null, Func<bool>? quietAllowed = null)
    {
        var tool = Locator.FindYtDlp()
            ?? throw new YouTubeException(YouTubeErrorKind.ToolMissing, "yt-dlp is not installed. Install it from the YouTube settings first.");

        var argv = new List<string> { "--ignore-config" };
        if (withCommonArgs) AddCommonArgs(argv);
        argv.AddRange(args);

        ProcessResult result;
        try
        {
            result = await _runner.RunAsync(
                new ProcessRequest(tool.Path, argv) { Timeout = timeout > TimeSpan.Zero ? timeout : null, OnStdoutLine = onStdout, StallTimeout = stall, QuietAllowed = quietAllowed },
                ct).ConfigureAwait(false);
        }
        catch (ProcessStartException ex)
        {
            throw new YouTubeException(YouTubeErrorKind.ToolMissing,
                "yt-dlp could not be started. Reinstall it from the YouTube settings.", ex.Message, ex);
        }

        if (result.TimedOut)
            throw new YouTubeException(YouTubeErrorKind.Network, "YouTube did not answer in time. Check the internet and try again.");
        return result;
    }

    /// <summary>Options shared by every yt-dlp call. Everything here comes from validated settings or from tools we located.</summary>
    private void AddCommonArgs(List<string> argv)
    {
        argv.Add("--no-colors");

        if (!string.IsNullOrWhiteSpace(_options.CookiesFile))
        {
            var file = _options.CookiesFile!;
            if (!Path.IsPathFullyQualified(file) || !File.Exists(file))
                throw new YouTubeException(YouTubeErrorKind.Other, "The cookies file set in the YouTube settings was not found.");
            argv.Add("--cookies");
            argv.Add(file);
        }
        else if (!string.IsNullOrWhiteSpace(_options.CookiesBrowser))
        {
            var browser = _options.CookiesBrowser!.Trim().ToLowerInvariant();
            if (Array.IndexOf(YouTubeOptions.AllowedBrowsers, browser) < 0)
                throw new YouTubeException(YouTubeErrorKind.Other, "That browser is not supported for cookies in the YouTube settings.");
            argv.Add("--cookies-from-browser");
            argv.Add(browser);
        }

        var js = Locator.FindJsRuntime();
        if (js != null)
        {
            argv.Add("--js-runtimes");
            argv.Add(js.Name + ":" + js.Path);
        }
        if (_options.AllowRemoteComponents)
        {
            argv.Add("--remote-components");
            argv.Add("ejs:github");
        }

        var ffmpeg = Locator.FindFfmpeg();
        if (ffmpeg != null)
        {
            argv.Add("--ffmpeg-location");
            argv.Add(ffmpeg.Path);
        }
    }

    private static YouTubeException FailureOf(ProcessResult res)
        => YouTubeErrorClassifier.Classify(res.StderrLines, res.StdoutLines.Where(l => !l.TrimStart().StartsWith('{')));

    private static string ExtractLast(ProcessResult res)
        => res.StderrLines.LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "";

    private static YouTubeException NeedsFfmpeg()
        => new(YouTubeErrorKind.NeedsFfmpeg, "ffmpeg is needed to convert the sound to MP3 but was not found. Install ffmpeg or put it in the tools folder.");

    private static string RequireVideoUrl(string? url)
    {
        var info = YouTubeUrl.Parse(url);
        return info.VideoUrl ?? throw new YouTubeException(YouTubeErrorKind.Other, "That link is a playlist, not a single video.");
    }

    private static string RequireFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder))
            throw new YouTubeException(YouTubeErrorKind.Other, "Choose a full folder path to save into.");
        return Path.GetFullPath(folder);
    }

    /// <summary>Search text: control characters and runs of whitespace become one space; at most 200 characters.</summary>
    internal static string NormalizeQuery(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return "";
        var sb = new StringBuilder(Math.Min(query.Length, MaxQueryLength));
        bool space = false;
        foreach (var c in query)
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c))
            {
                space = sb.Length > 0;
                continue;
            }
            if (space) { sb.Append(' '); space = false; }
            sb.Append(c);
            if (sb.Length >= MaxQueryLength) break;
        }
        var s = sb.ToString();
        if (s.Length > 0 && char.IsHighSurrogate(s[^1])) s = s[..^1];
        return s;
    }

    private void ReportWarnings(ProcessResult res)
    {
        var handler = Warning;
        if (handler == null) return;
        try
        {
            if (res.StderrLines.Any(YouTubeErrorClassifier.IsJsRuntimeWarning))
                handler(new YouTubeWarning(YouTubeErrorKind.NeedsJsRuntime,
                    "No JavaScript runtime was found, so some YouTube formats may be missing. Install Deno (or Node.js) for best results."));
            if (res.StderrLines.Any(l => YouTubeErrorClassifier.IsFfmpegMissing(l)))
                handler(new YouTubeWarning(YouTubeErrorKind.NeedsFfmpeg, "ffmpeg was not found; install it for MP3 conversion."));
        }
        catch
        {
            // a faulty subscriber must not turn a successful call into a failure
        }
    }

    /// <summary>Converts cancellation and file-system failures into <see cref="YouTubeException"/> so callers have one exception type to handle.</summary>
    private static async Task<T> Guard<T>(CancellationToken ct, Func<Task<T>> body)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            return await body().ConfigureAwait(false);
        }
        catch (OperationCanceledException ex)
        {
            throw new YouTubeException(YouTubeErrorKind.Cancelled, "Cancelled.", inner: ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new YouTubeException(YouTubeErrorKind.Other, "Not allowed to write to that folder.", ex.Message, ex);
        }
        catch (IOException ex)
        {
            throw new YouTubeException(YouTubeErrorKind.Other, "A file or folder problem stopped this: " + ex.Message, ex.Message, ex);
        }
    }
}
