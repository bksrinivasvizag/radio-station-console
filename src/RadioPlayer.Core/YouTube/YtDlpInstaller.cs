using System.Net;
using System.Security.Cryptography;

namespace RadioPlayer.Core.YouTube;

public enum InstallStage { FetchingChecksums, Downloading, Verifying, Installing, Done }

/// <param name="BytesDone">Bytes downloaded so far (Downloading stage).</param>
/// <param name="BytesTotal">Size announced by the server, or null when unknown.</param>
public sealed record InstallProgress(InstallStage Stage, long BytesDone = 0, long? BytesTotal = null)
{
    /// <summary>0..1 while downloading with a known size; null otherwise.</summary>
    public double? Fraction => BytesTotal is > 0 ? Math.Clamp((double)BytesDone / BytesTotal.Value, 0, 1) : null;
}

/// <summary>
/// Downloads the right yt-dlp release asset for this OS from github.com/yt-dlp/yt-dlp (latest release) into the tools folder.
/// The download goes to "yt-dlp.exe.part"; its SHA-256 is compared with the release's SHA2-256SUMS file and only a match is
/// made executable and moved into place. A missing checksum line, a mismatch, or any error leaves nothing behind and installs nothing.
///
/// This class never runs on its own: nothing in the YouTube layer calls it. The UI asks the user first, then calls
/// <see cref="InstallAsync"/>. Calling it again later replaces the installed tool with the latest release (that is the update path).
/// Note the checksum file comes from the same GitHub release: it proves the file arrived intact, it cannot prove GitHub itself was not compromised.
/// </summary>
public sealed class YtDlpInstaller
{
    public const string DefaultReleaseBaseUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/";
    public const string ChecksumFileName = "SHA2-256SUMS";

    private const long MaxChecksumFileBytes = 256 * 1024;
    private const long MaxToolBytes = 300L * 1024 * 1024;

    private readonly string _toolsDirectory;
    private readonly HttpClient _http;
    private readonly ToolPlatform _platform;
    private readonly string _baseUrl;

    /// <param name="toolsDirectory">Where yt-dlp is stored (full path).</param>
    /// <param name="httpClient">Inject a client with a fake handler in tests. When null a new HttpClient is created (no request is made until <see cref="InstallAsync"/>).</param>
    /// <param name="platform">Null = the current OS.</param>
    /// <param name="releaseBaseUrl">Folder URL holding the assets and SHA2-256SUMS; must be https and end with "/". Null = the latest GitHub release.</param>
    public YtDlpInstaller(string toolsDirectory, HttpClient? httpClient = null, ToolPlatform? platform = null, string? releaseBaseUrl = null)
    {
        if (string.IsNullOrWhiteSpace(toolsDirectory) || !Path.IsPathFullyQualified(toolsDirectory))
            throw new ArgumentException("The tools folder must be a full path.", nameof(toolsDirectory));
        _toolsDirectory = toolsDirectory;
        _http = httpClient ?? CreateDefaultClient();
        _platform = platform ?? ToolPlatform.Current;
        _baseUrl = releaseBaseUrl ?? DefaultReleaseBaseUrl;
        if (!_baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || !_baseUrl.EndsWith('/'))
            throw new ArgumentException("The release URL must be an https folder URL ending in '/'.", nameof(releaseBaseUrl));
    }

    /// <summary>Where the tool will be (or is) installed.</summary>
    public string TargetPath => Path.Combine(_toolsDirectory, _platform.YtDlpLocalName);

    public string AssetName => _platform.YtDlpAssetName;

    /// <summary>Downloads, verifies, installs. Returns the installed file's path. Throws <see cref="YouTubeException"/> (incl. <see cref="ChecksumMismatchException"/>).</summary>
    public async Task<string> InstallAsync(IProgress<InstallProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        string part = TargetPath + ".part";
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(_toolsDirectory);

            // 1. the published checksum for our asset
            progress?.Report(new InstallProgress(InstallStage.FetchingChecksums));
            var sums = await GetTextAsync(_baseUrl + ChecksumFileName, cancellationToken).ConfigureAwait(false);
            var expected = FindChecksum(sums, AssetName)
                ?? throw new YouTubeException(YouTubeErrorKind.Other,
                    $"The release has no checksum for {AssetName}, so it cannot be verified and was not installed.");

            // 2. download to a .part file while hashing
            string actual = await DownloadAsync(_baseUrl + AssetName, part, progress, cancellationToken).ConfigureAwait(false);

            // 3. verify BEFORE the file becomes executable or replaces anything
            progress?.Report(new InstallProgress(InstallStage.Verifying));
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                throw new ChecksumMismatchException(expected, actual);

            // 4. make executable (macOS/Linux) and move into place
            progress?.Report(new InstallProgress(InstallStage.Installing));
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(part,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
            File.Move(part, TargetPath, overwrite: true);

            progress?.Report(new InstallProgress(InstallStage.Done));
            return TargetPath;
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            throw new YouTubeException(YouTubeErrorKind.Cancelled, "Download cancelled.", inner: ex);
        }
        catch (OperationCanceledException ex)
        {
            throw new YouTubeException(YouTubeErrorKind.Network, "The download timed out. Check the internet connection and try again.", inner: ex);
        }
        catch (HttpRequestException ex)
        {
            throw new YouTubeException(YouTubeErrorKind.Network, "Could not reach GitHub to download yt-dlp. Check the internet connection and try again.", ex.Message, ex);
        }
        catch (IOException ex)
        {
            throw new YouTubeException(YouTubeErrorKind.Other,
                "Could not write yt-dlp to the tools folder (is it open or read-only?).", ex.Message, ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new YouTubeException(YouTubeErrorKind.Other,
                "Not allowed to write to the tools folder.", ex.Message, ex);
        }
        finally
        {
            TryDelete(part);
        }
    }

    /// <summary>Finds the SHA-256 for <paramref name="fileName"/> in a "hash  name" / "hash *name" checksum list; null when absent or malformed.</summary>
    public static string? FindChecksum(string checksumFileText, string fileName)
    {
        foreach (var raw in checksumFileText.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            int space = line.IndexOfAny(new[] { ' ', '\t' });
            if (space != 64) continue;
            var hash = line[..64];
            var name = line[(space + 1)..].Trim().TrimStart('*');
            if (!string.Equals(name, fileName, StringComparison.Ordinal)) continue;
            return IsHex(hash) ? hash.ToLowerInvariant() : null;
        }
        return null;
    }

    private static bool IsHex(string s)
    {
        foreach (var c in s)
            if (!Uri.IsHexDigit(c)) return false;
        return true;
    }

    private async Task<string> GetTextAsync(string url, CancellationToken ct)
    {
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        EnsureOk(response, url);
        if (response.Content.Headers.ContentLength is > MaxChecksumFileBytes)
            throw new YouTubeException(YouTubeErrorKind.Other, "The checksum file is unexpectedly large; refusing to use it.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int n;
        while ((n = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            buffer.Write(chunk, 0, n);
            if (buffer.Length > MaxChecksumFileBytes)
                throw new YouTubeException(YouTubeErrorKind.Other, "The checksum file is unexpectedly large; refusing to use it.");
        }
        return System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private async Task<string> DownloadAsync(string url, string partPath, IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        EnsureOk(response, url);
        long? total = response.Content.Headers.ContentLength;
        if (total is > MaxToolBytes)
            throw new YouTubeException(YouTubeErrorKind.Other, "The download is unexpectedly large; refusing to continue.");

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var src = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var dst = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            var buffer = new byte[81920];
            long done = 0;
            long lastReported = -1;
            progress?.Report(new InstallProgress(InstallStage.Downloading, 0, total));
            int n;
            while ((n = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                hash.AppendData(buffer, 0, n);
                await dst.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                done += n;
                if (done > MaxToolBytes)
                    throw new YouTubeException(YouTubeErrorKind.Other, "The download is unexpectedly large; refusing to continue.");
                // roughly every 1% (or every 256 KB when the size is unknown)
                long step = total is > 0 ? Math.Max(1, total.Value / 100) : 256 * 1024;
                if (done - lastReported >= step)
                {
                    lastReported = done;
                    progress?.Report(new InstallProgress(InstallStage.Downloading, done, total));
                }
            }
            await dst.FlushAsync(ct).ConfigureAwait(false);
            if (lastReported != done) progress?.Report(new InstallProgress(InstallStage.Downloading, done, total ?? done));
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static void EnsureOk(HttpResponseMessage response, string url)
    {
        // a redirect must still end on https (HttpClient already refuses https -> http, this guards custom handlers)
        var final = response.RequestMessage?.RequestUri;
        if (final != null && final.Scheme != Uri.UriSchemeHttps)
            throw new YouTubeException(YouTubeErrorKind.Network, "The download was redirected to an insecure address; refusing to continue.");
        if (response.IsSuccessStatusCode) return;
        var kind = response.StatusCode == HttpStatusCode.NotFound ? YouTubeErrorKind.Other : YouTubeErrorKind.Network;
        throw new YouTubeException(kind,
            response.StatusCode == HttpStatusCode.NotFound
                ? "The yt-dlp release file was not found on GitHub."
                : $"GitHub answered with an error ({(int)response.StatusCode}). Please try again later.",
            $"{(int)response.StatusCode} {url}");
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }

    private static HttpClient CreateDefaultClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("RadioPlayer-YtDlpInstaller/1.0");
        return client;
    }
}
