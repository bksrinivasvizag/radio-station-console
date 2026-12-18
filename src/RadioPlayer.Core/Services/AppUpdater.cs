using System.Diagnostics;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>A version on the player's GitHub releases page, with the file for this computer (Setup.exe on Windows, the .dmg on the Mac).</summary>
public sealed record UpdateInfo(Version Version, string Tag, DateTime? Published, string Notes, string PageUrl,
                                string AssetName, string AssetUrl, long Size, string? Sha256)
{
    public string VersionText => $"{Version.Major}.{Version.Minor}.{Version.Build}";
}

/// <summary>
/// New versions of the player come from its releases page on GitHub. <see cref="LatestAsync"/> asks GitHub for the newest
/// release; <see cref="DownloadAsync"/> fetches its file for this computer into the Updates folder (checked against its size and,
/// when GitHub gives it, its SHA-256), and <see cref="StartInstall"/> starts it once the player is closing: on Windows the Setup
/// runs without windows (it waits for the player to close, then puts the new version in its place); on the Mac a small script
/// waits for the player to quit, then copies the new app from the .dmg over the old one. Installing never interrupts the
/// broadcast by itself: it happens when the operator closes the player or presses Install now.
/// </summary>
public static class AppUpdater
{
    public const string Repo = "bksrinivasvizag/radio-station-console";
    public static string ReleasesPage => $"https://github.com/{Repo}/releases";
    public static readonly TimeSpan CheckEvery = TimeSpan.FromHours(6);

    /// <summary>The version of the player that is running (set from the release's version when it is built).</summary>
    // (first: static values are set in the order they are written here, and the web client below carries this version in its name;
    // in 1.1.0 the client came first, read the version before it was set, and the player could not start)
    public static Version Current { get; } = Three(Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(1, 0, 0));
    public static string CurrentText => $"{Current.Major}.{Current.Minor}.{Current.Build}";

    // (made the first time the player asks GitHub, not when the player starts)
    private static readonly Lazy<HttpClient> Http = new(MakeClient);

    private static HttpClient MakeClient()
    {
        var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };      // (each call has its own time limit)
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("RadioStationConsole", CurrentText));
        return http;
    }

    private static Version Three(Version v) => new(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build));

    public static string UpdatesDir => Path.Combine(AppSettings.DataDir, "Updates");

    /// <summary>"v1.2.0" → 1.2.0 (null: not a version).</summary>
    public static Version? ParseTag(string? tag)
    {
        var t = (tag ?? "").Trim().TrimStart('v', 'V');
        int dash = t.IndexOfAny(new[] { '-', '+' });
        if (dash >= 0) t = t[..dash];
        if (!Version.TryParse(t.Contains('.') ? t : t + ".0", out var v)) return null;
        return Three(v);
    }

    public static bool IsNewer(UpdateInfo info) => info.Version > Current;

    /// <summary>The file of a release for this computer: the Windows Setup, or the Mac's .dmg.</summary>
    public static bool ForThisComputer(string assetName)
        => OperatingSystem.IsMacOS()
            ? assetName.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase)
            : assetName.EndsWith("-setup.exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether this copy of the player can update itself: one that was installed (Windows: the Setup's folder, or one with its
    /// uninstaller; Mac: an app in a .app bundle), not one run from where it was built. <paramref name="why"/> says why not.
    /// </summary>
    public static bool CanInstallHere(out string why)
    {
        why = "";
        string dir = AppContext.BaseDirectory;
        if (dir.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
        {
            why = "This copy of the player runs from where it was built, so it doesn't install new versions itself.";
            return false;
        }
        if (OperatingSystem.IsMacOS())
        {
            if (MacAppBundle() == null) { why = "The player isn't running from its app (Radio Station Console.app), so it can't replace it."; return false; }
            return true;
        }
        if (!OperatingSystem.IsWindows()) { why = "New versions are installed by hand on this system."; return false; }
        return true;
    }

    /// <summary>The .app the player runs from (…/Radio Station Console.app), or null.</summary>
    public static string? MacAppBundle()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd('/'));
        // …/X.app/Contents/MacOS
        if (dir.Name == "MacOS" && dir.Parent is { Name: "Contents" } contents && contents.Parent is { } app
            && app.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
            return app.FullName;
        return null;
    }

    /// <summary>The newest release (whether or not it is newer than this one), or null when it has no file for this computer.</summary>
    public static async Task<UpdateInfo?> LatestAsync(CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/latest");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var res = await Http.Value.SendAsync(req, cts.Token).ConfigureAwait(false);
        if (res.StatusCode == System.Net.HttpStatusCode.NotFound) return null;           // (no release yet)
        res.EnsureSuccessStatusCode();
        await using var stream = await res.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token).ConfigureAwait(false);
        return Parse(doc.RootElement);
    }

    /// <summary>Reads GitHub's answer about a release (public so it can be checked by tests).</summary>
    public static UpdateInfo? Parse(JsonElement r)
    {
        static string S(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        if (r.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) return null;
        if (r.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True) return null;
        string tag = S(r, "tag_name");
        if (ParseTag(tag) is not { } version) return null;
        if (!r.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;
        foreach (var a in assets.EnumerateArray())
        {
            string name = S(a, "name"), url = S(a, "browser_download_url");
            if (!ForThisComputer(name) || !IsGitHubUrl(url)) continue;
            long size = a.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var n) ? n : 0;
            string digest = S(a, "digest");
            string? sha = digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..].ToLowerInvariant() : null;
            DateTime? published = DateTime.TryParse(S(r, "published_at"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var p) ? p.ToLocalTime() : null;
            return new UpdateInfo(version, tag, published, S(r, "body"), S(r, "html_url"), name, url, size, sha);
        }
        return null;
    }

    /// <summary>Only files from the player's own GitHub page are fetched.</summary>
    private static bool IsGitHubUrl(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
           && u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
           && u.AbsolutePath.StartsWith($"/{Repo}/releases/download/", StringComparison.OrdinalIgnoreCase);

    private static string FileFor(UpdateInfo info) => Path.Combine(UpdatesDir, Path.GetFileName(info.AssetName));

    /// <summary>The file of this version, when it has already been fetched whole, else null.</summary>
    public static string? ReadyFile(UpdateInfo info)
    {
        var file = FileFor(info);
        try { return File.Exists(file) && (info.Size <= 0 || new FileInfo(file).Length == info.Size) ? file : null; }
        catch { return null; }
    }

    /// <summary>Fetches the version's file (progress 0..1), checks it, and keeps only it in the Updates folder. Returns its path.</summary>
    public static async Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (ReadyFile(info) is { } ready) return ready;
        Directory.CreateDirectory(UpdatesDir);
        string file = FileFor(info), part = file + ".part";
        using (var res = await Http.Value.GetAsync(info.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            res.EnsureSuccessStatusCode();
            long total = res.Content.Headers.ContentLength ?? info.Size;
            await using var src = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                var buf = new byte[1 << 16];
                long got = 0;
                int n;
                // (a stalled download gives up after two minutes without data)
                while (true)
                {
                    using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    stall.CancelAfter(TimeSpan.FromMinutes(2));
                    n = await src.ReadAsync(buf, stall.Token).ConfigureAwait(false);
                    if (n <= 0) break;
                    await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    got += n;
                    if (total > 0) progress?.Report(Math.Min(1, (double)got / total));
                }
            }
        }
        var length = new FileInfo(part).Length;
        if (info.Size > 0 && length != info.Size)
        {
            File.Delete(part);
            throw new IOException($"The download was incomplete ({length:N0} of {info.Size:N0} bytes)");
        }
        if (info.Sha256 != null)
        {
            string sha;
            await using (var fs = File.OpenRead(part)) sha = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false)).ToLowerInvariant();
            if (sha != info.Sha256)
            {
                File.Delete(part);
                throw new IOException("The downloaded file is not the one GitHub lists (its SHA-256 differs), so it was thrown away");
            }
        }
        File.Move(part, file, overwrite: true);
        CleanUp(keep: file);
        return file;
    }

    /// <summary>Removes earlier downloads (and broken ones), keeping <paramref name="keep"/>.</summary>
    public static void CleanUp(string? keep = null)
    {
        try
        {
            if (!Directory.Exists(UpdatesDir)) return;
            foreach (var f in Directory.EnumerateFiles(UpdatesDir))
                if (!string.Equals(f, keep, StringComparison.OrdinalIgnoreCase))
                    try { File.Delete(f); } catch { /* in use: next time */ }
        }
        catch { /* nothing to clean */ }
    }

    /// <summary>
    /// Starts installing <paramref name="file"/> (call it as the player closes). Windows: the Setup runs without windows, waits for
    /// the player to close and installs into the same folder; with <paramref name="restart"/> it starts the player again. Mac: a
    /// script waits for the player to quit, copies the new app from the .dmg over this one, and opens it again when asked.
    /// </summary>
    public static void StartInstall(string file, bool restart)
    {
        if (OperatingSystem.IsMacOS()) { StartMacInstall(file, restart); return; }
        var psi = new ProcessStartInfo(file) { UseShellExecute = true };
        foreach (var a in new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/UPDATE" }) psi.ArgumentList.Add(a);
        if (restart) psi.ArgumentList.Add("/RESTART");
        Process.Start(psi);
    }

    private static void StartMacInstall(string dmg, bool restart)
    {
        string app = MacAppBundle() ?? throw new InvalidOperationException("The player isn't running from its app");
        string script = Path.Combine(Path.GetTempPath(), "radio-station-console-update.sh");
        File.WriteAllText(script, MacScript.Replace("\r\n", "\n"));
        var psi = new ProcessStartInfo("/usr/bin/nohup") { UseShellExecute = false, RedirectStandardOutput = false };
        foreach (var a in new[] { "/bin/sh", script, Environment.ProcessId.ToString(), dmg, app, restart ? "1" : "0" }) psi.ArgumentList.Add(a);
        Process.Start(psi);
    }

    // $1 the player's process, $2 the .dmg, $3 the .app to replace, $4 1 = open it again afterwards
    private const string MacScript = """
#!/bin/sh
# Radio Station Console update: waits for the player to quit, then puts the new version of the app in place of the old one.
PID="$1"; DMG="$2"; TARGET="$3"; RESTART="$4"
LOG="$HOME/Library/Logs/Radio Station Console update.log"
exec >>"$LOG" 2>&1
echo "---- $(date) update from $DMG"
n=0
while kill -0 "$PID" 2>/dev/null; do sleep 0.5; n=$((n+1)); [ $n -gt 240 ] && { echo "the player did not quit"; exit 1; }; done
MNT=$(mktemp -d /tmp/rsc-update.XXXXXX) || exit 1
hdiutil attach -nobrowse -readonly -noautoopen -mountpoint "$MNT" "$DMG" || { echo "could not open the dmg"; exit 1; }
NEW=$(ls -d "$MNT"/*.app 2>/dev/null | head -n 1)
if [ -z "$NEW" ]; then echo "no app in the dmg"; hdiutil detach "$MNT" -quiet; exit 1; fi
rm -rf "$TARGET.old"
if mv "$TARGET" "$TARGET.old" && ditto "$NEW" "$TARGET"; then
  rm -rf "$TARGET.old"; echo "installed"
else
  echo "could not replace the app: the old one is kept"; rm -rf "$TARGET"; mv "$TARGET.old" "$TARGET"
fi
hdiutil detach "$MNT" -quiet
rmdir "$MNT" 2>/dev/null
xattr -dr com.apple.quarantine "$TARGET" 2>/dev/null
[ "$RESTART" = "1" ] && open "$TARGET"
exit 0
""";
}
