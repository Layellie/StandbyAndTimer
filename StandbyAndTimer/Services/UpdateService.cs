using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using StandbyAndTimer.Core.Interfaces;
using StandbyAndTimer.Core.Models;

namespace StandbyAndTimer.Services;

internal sealed partial class UpdateService : IUpdateService
{
    private const string ReleasesUrl =
        "https://api.github.com/repos/Layellie/StandbyAndTimer/releases/latest";

    // Matches "SHA256: abcdef...", "sha-256 = abcdef..." or the release
    // notes' Markdown form "SHA256: `abcdef...`" in release body text.
    [GeneratedRegex(@"\bSHA[-\s]?256\b\s*[:=]?\s*`?([0-9a-fA-F]{64})\b", RegexOptions.IgnoreCase)]
    private static partial Regex Sha256Pattern();

    // Separate clients: short timeout for the JSON metadata fetch, no timeout for the
    // large binary download (it can legitimately take minutes on slow connections).
    private static readonly HttpClient _meta     = CreateMetaClient();
    private static readonly HttpClient _download = CreateDownloadClient();

    private static HttpClient CreateMetaClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("StandbyAndTimer", "1.0"));
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return c;
    }

    private static HttpClient CreateDownloadClient()
    {
        var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("StandbyAndTimer", "1.0"));
        return c;
    }

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await _meta.GetAsync(ReleasesUrl, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return UpdateCheckResult.None();

            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

            string? tag = doc.RootElement.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
            string? url = doc.RootElement.TryGetProperty("html_url", out var urlEl) ? urlEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(tag)) return UpdateCheckResult.None();

            string current = CurrentVersion();
            bool   newer   = IsNewer(tag, current);

            string assetUrl = newer ? FindSetupAssetUrl(doc.RootElement) : string.Empty;
            string sha256   = newer ? await ResolveSha256Async(doc.RootElement, ct).ConfigureAwait(false) : string.Empty;

            Logger.Info($"UpdateCheck: current={current} latest={tag} newer={newer} " +
                        $"asset={(assetUrl.Length > 0)} sha256={(sha256.Length > 0 ? "yes" : "no")}");
            string body = newer && doc.RootElement.TryGetProperty("body", out var bodyEl) && bodyEl.ValueKind == JsonValueKind.String
                ? bodyEl.GetString() ?? string.Empty
                : string.Empty;
            return new UpdateCheckResult(newer, tag!, url ?? string.Empty, assetUrl, sha256, body);
        }
        catch (Exception ex)
        {
            Logger.Warn($"UpdateCheck failed: {ex.Message}");
            return UpdateCheckResult.None();
        }
    }

    public async Task DownloadAsync(
        string             assetUrl,
        string             targetPath,
        string             expectedSha256,
        IProgress<double>? progress       = null,
        CancellationToken  ct             = default)
    {
        // This process is elevated and runs what it downloads, so it never
        // runs an installer it cannot verify. Checked before any network.
        string expected = NormalizeSha256(expectedSha256);

        // %TEMP% is writable by the (non-elevated) user: a file, hard link or
        // symlink planted at the target path would make this elevated write
        // land somewhere else. Remove whatever is there and create anew;
        // CreateNew fails rather than follow anything put back meanwhile.
        if (File.Exists(targetPath)) File.Delete(targetPath);

        using var resp = await _download
            .GetAsync(assetUrl, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        long? total = resp.Content.Headers.ContentLength;

        await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);

        using var sha = SHA256.Create();
        long downloaded = 0;

        // Stream into the destination file while feeding the same bytes into
        // the hash transform — no second read pass needed.
        await using (var dst = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                sha.TransformBlock(buffer, 0, read, null, 0);
                downloaded += read;
                if (total is > 0)
                    progress?.Report((double)downloaded / total.Value * 100.0);
            }
            sha.TransformFinalBlock([], 0, 0);
        }

        string actual = Convert.ToHexString(sha.Hash!).ToLowerInvariant();
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
        {
            try { File.Delete(targetPath); } catch { /* best-effort cleanup */ }
            Logger.Error($"Update SHA256 mismatch — expected {expected}, got {actual}. File deleted.");
            throw new InvalidDataException(
                $"Downloaded installer failed integrity check (SHA-256 mismatch).");
        }
        Logger.Info($"Update SHA256 verified: {actual}");
        Logger.Info($"Update download finished: {downloaded:N0} bytes -> {targetPath}");
    }

    /// <summary>Lower-case 64-hex SHA-256, or <see cref="InvalidDataException"/> when there is none.</summary>
    internal static string NormalizeSha256(string? sha256)
    {
        string s = sha256?.Trim().ToLowerInvariant() ?? string.Empty;
        if (s.Length != 64 || !s.All(char.IsAsciiHexDigitLower))
            throw new InvalidDataException("The release publishes no SHA-256 for its installer, so it cannot be verified.");
        return s;
    }

    /// <summary>
    /// Opens the downloaded installer so that nobody can write, rename or
    /// delete it, and checks the SHA-256 again from that handle. Start the
    /// installer while the returned stream is open: what was verified is
    /// then exactly what runs (the download check alone left a window in
    /// which a user-level process could swap the file in %TEMP%).
    /// </summary>
    internal static FileStream OpenVerifiedInstaller(string path, string expectedSha256)
    {
        string expected = NormalizeSha256(expectedSha256);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            string actual = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            if (!string.Equals(actual, expected, StringComparison.Ordinal))
                throw new InvalidDataException("The installer changed after it was downloaded (SHA-256 mismatch).");
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>File name prefix of the installers DownloadAsync callers save.</summary>
    internal const string DownloadedInstallerPrefix = "StandbyAndTimer_Setup_";

    /// <summary>
    /// Where in-app updates download the installer: next to the app, i.e.
    /// under Program Files, which only administrators can write. The app is
    /// elevated and runs that file; in %TEMP% (2.4.0-beta3 and older) any
    /// user-level process could replace it or plant a link at its path.
    /// </summary>
    internal static string DownloadDirectory => Path.Combine(AppContext.BaseDirectory, "updates");

    /// <summary>
    /// Deletes installers left in <paramref name="dir"/> by earlier in-app
    /// updates (~72 MB each; nothing else removed them). One still running,
    /// i.e. locked, is skipped and goes on a later start. Returns the count.
    /// </summary>
    internal static int DeleteDownloadedInstallers(string dir)
    {
        if (!Directory.Exists(dir)) return 0;
        int deleted = 0;
        foreach (string path in Directory.EnumerateFiles(dir, DownloadedInstallerPrefix + "*.exe"))
        {
            try
            {
                File.Delete(path);
                deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logger.Info($"Left downloaded installer in place (in use?): {Path.GetFileName(path)}");
            }
        }
        if (deleted > 0) Logger.Info($"Deleted {deleted} downloaded installer(s) from {dir}");
        return deleted;
    }

    /// <summary>
    /// <see cref="DeleteDownloadedInstallers"/>, retried while a setup is
    /// still locked. The installer starts the updated app before it exits
    /// itself (measured: ~3 s), so a single pass at startup always left the
    /// installer that had just run.
    /// </summary>
    internal static async Task<int> DeleteDownloadedInstallersAsync(
        string dir, TimeSpan retryDelay, int maxAttempts)
    {
        int deleted = 0;
        for (int attempt = 1; ; attempt++)
        {
            deleted += DeleteDownloadedInstallers(dir);
            if (attempt >= maxAttempts || !HasDownloadedInstallers(dir)) return deleted;
            await Task.Delay(retryDelay).ConfigureAwait(false);
        }
    }

    private static bool HasDownloadedInstallers(string dir) =>
        Directory.Exists(dir)
        && Directory.EnumerateFiles(dir, DownloadedInstallerPrefix + "*.exe").Any();

    // InformationalVersion keeps a "-beta1" suffix (the assembly version
    // drops it), so a beta build sees its own final release as newer.
    internal static string CurrentVersion()
    {
        var asm = Assembly.GetExecutingAssembly();
        return asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? asm.GetName().Version?.ToString()
            ?? "1.0.0";
    }

    /// <summary>
    /// Whether release <paramref name="tag"/> ("v2.4.0") is ahead of the
    /// running <paramref name="current"/> version ("2.3.1", "2.4.0-beta1",
    /// "2.4.0-beta1+3f2a1c9"). Numeric parts compare first; on a tie a final
    /// release beats a pre-release. A pre-release tag is never offered (the
    /// /releases/latest endpoint skips them anyway), nor is an unreadable one.
    /// </summary>
    internal static bool IsNewer(string tag, string current)
    {
        if (!TryParseVersion(tag, out var latest, out bool latestIsPre) || latestIsPre)
            return false;
        if (!TryParseVersion(current, out var running, out bool runningIsPre))
            return true;   // unreadable own version: let the user decide
        int cmp = latest.CompareTo(running);
        return cmp > 0 || (cmp == 0 && runningIsPre);
    }

    internal static string FindSetupAssetUrl(JsonElement root)
    {
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return string.Empty;

        foreach (var asset in assets.EnumerateArray())
        {
            string? name = asset.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
            if (name is null || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                continue;
            if (asset.TryGetProperty("browser_download_url", out var dlEl))
                return dlEl.GetString() ?? string.Empty;
        }
        return string.Empty;
    }

    // Resolution order:
    //   1. A "*.exe.sha256" or "SHA256SUMS" asset on the release (preferred).
    //   2. A "SHA256: <hex>" line inside the release body.
    private static async Task<string> ResolveSha256Async(JsonElement root, CancellationToken ct)
    {
        string fromAsset = await TryFetchSha256AssetAsync(root, ct).ConfigureAwait(false);
        if (fromAsset.Length == 64) return fromAsset;

        if (root.TryGetProperty("body", out var bodyEl) && bodyEl.ValueKind == JsonValueKind.String)
            return Sha256FromBody(bodyEl.GetString() ?? string.Empty);
        return string.Empty;
    }

    // "SHA256: <hex>" line in a release body, lower-cased; "" if none.
    internal static string Sha256FromBody(string body)
    {
        var match = Sha256Pattern().Match(body);
        return match.Success ? match.Groups[1].Value.ToLowerInvariant() : string.Empty;
    }

    private static async Task<string> TryFetchSha256AssetAsync(JsonElement root, CancellationToken ct)
    {
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return string.Empty;

        foreach (var asset in assets.EnumerateArray())
        {
            string? name = asset.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
            if (name is null) continue;

            bool looksLikeHashFile =
                name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("SHA256SUMS", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase);
            if (!looksLikeHashFile) continue;

            if (!asset.TryGetProperty("browser_download_url", out var dlEl)) continue;
            string url = dlEl.GetString() ?? string.Empty;
            if (url.Length == 0) continue;

            try
            {
                string text = await _meta.GetStringAsync(url, ct).ConfigureAwait(false);
                var match = Sha256Pattern().Match(text);
                if (match.Success) return match.Groups[1].Value.ToLowerInvariant();

                // Fallback: a bare hex line (sha256sum-style "<hash>  <filename>").
                var bare = Regex.Match(text, @"^[0-9a-fA-F]{64}\b", RegexOptions.Multiline);
                if (bare.Success) return bare.Value.ToLowerInvariant();
            }
            catch (Exception ex)
            {
                Logger.Warn($"Failed to fetch hash asset '{name}': {ex.Message}");
            }
        }
        return string.Empty;
    }

    // "v2.4.0-beta1+3f2a1c9" -> 2.4.0.0, isPreRelease = true. Build metadata
    // after '+' is ignored; anything after '-' marks a pre-release.
    private static bool TryParseVersion(string text, out Version version, out bool isPreRelease)
    {
        var s = text.Trim().TrimStart('v', 'V');
        int plus = s.IndexOf('+');
        if (plus >= 0) s = s[..plus];
        int dash = s.IndexOf('-');
        isPreRelease = dash >= 0;
        if (dash >= 0) s = s[..dash];

        if (!Version.TryParse(s, out var v))
        {
            version = new Version(0, 0, 0, 0);
            return false;
        }
        // A 3-part tag (e.g. "v2.0.2") parses to Version(2,0,2) with
        // Revision = -1. Assembly versions always have 4 parts
        // (Version(2,0,2,0)), and Version comparison treats -1 < 0, so the
        // tag would compare as *less* than its own assembly even when both
        // are nominally "2.0.2". Normalise undefined components to 0 so the
        // comparison reflects real version equality.
        version = new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
        return true;
    }
}
