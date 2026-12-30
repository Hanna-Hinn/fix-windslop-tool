using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Windslop.Core;

public sealed record ReleaseAsset(string Name, string Url, long Size);

/// <summary>A published release of Windslop: its version without the "v", and the files attached to it.</summary>
public sealed record Release(string Version, IReadOnlyList<ReleaseAsset> Assets);

/// <summary>What the window needs to know about updates: the person's answer (null: not asked yet) and whether this copy came from the setup program.</summary>
public sealed record UpdateSettings(bool? Auto, bool Installed);

/// <summary>An update step that did not work, with a sentence a person can read.</summary>
public sealed class UpdateException(string message) : Exception(message);

/// <summary>
/// The rules of the update check. This is the one place where Windslop goes online, and only the app window does it:
/// when the person clicks "Check for updates", or at start if they switched that on. The request asks GitHub for the
/// newest release of this project and carries nothing from a scan and nothing about the PC. The command-line scan
/// and the elevated helper never check for updates.
/// </summary>
public static partial class Updates
{
    public const string Feed = "https://api.github.com/repos/Hanna-Hinn/fix-windslop-tool/releases/latest";
    public const string SumsName = "SHA256SUMS.txt";

    [GeneratedRegex(@"^v\d+\.\d+\.\d+$")]
    private static partial Regex VersionTag();

    [GeneratedRegex(@"^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256Text();

    /// <summary>Reads GitHub's answer. A draft, a pre-release or a tag that is not "v1.2.3" is not an update.</summary>
    public static Release? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Flag(root, "draft") || Flag(root, "prerelease")) return null;
            if (Str(root, "tag_name") is not string tag || !VersionTag().IsMatch(tag)) return null;

            var assets = new List<ReleaseAsset>();
            if (root.TryGetProperty("assets", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in list.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object || Str(item, "name") is not string name || Str(item, "browser_download_url") is not string url) continue;
                    var size = item.TryGetProperty("size", out var s) && s.TryGetInt64(out var bytes) ? bytes : 0;
                    assets.Add(new ReleaseAsset(name, url, size));
                }
            }
            return new Release(tag[1..], assets);
        }
        catch (JsonException) { return null; }
    }

    static bool Flag(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>The numbers of a version such as "0.2.0+ff66a3a" or "1.0.0-beta.1". Null when there are none, as in a development build.</summary>
    static Version? Numbers(string version)
    {
        var end = version.IndexOfAny(['+', '-']);
        return Version.TryParse(end < 0 ? version : version[..end], out var parsed) ? parsed : null;
    }

    /// <summary>True only when both versions can be read and the candidate is higher. An unknown version is never "older".</summary>
    public static bool IsNewer(string candidate, string current) =>
        Numbers(candidate) is Version a && Numbers(current) is Version b && a > b;

    public static string? InstallerName(string version, Architecture architecture) => architecture switch
    {
        Architecture.X64 => $"Windslop-{version}-win-x64-setup.exe",
        Architecture.Arm64 => $"Windslop-{version}-win-arm64-setup.exe",
        _ => null,
    };

    /// <summary>
    /// The setup program for this kind of processor and the checksum list, or null. Both must come from this project's
    /// own release of exactly that version on GitHub: any other address is refused.
    /// </summary>
    public static (ReleaseAsset Installer, ReleaseAsset Sums)? Pick(Release release, Architecture architecture)
    {
        if (InstallerName(release.Version, architecture) is not string wanted) return null;
        var from = $"{Project.Url}/releases/download/v{release.Version}/";
        ReleaseAsset? Find(string name) => release.Assets.FirstOrDefault(a => a.Name == name && a.Url == from + name);
        return Find(wanted) is ReleaseAsset installer && Find(SumsName) is ReleaseAsset sums ? (installer, sums) : null;
    }

    /// <summary>The checksum the release lists for a file: lines of "checksum  name", as scripts/package.ps1 writes them.</summary>
    public static string? ExpectedHash(string sums, string fileName)
    {
        foreach (var line in sums.Split('\n'))
        {
            var parts = line.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 2 && parts[1].TrimStart('*') == fileName && Sha256Text().IsMatch(parts[0])) return parts[0].ToLowerInvariant();
        }
        return null;
    }

    /// <summary>The setup program leaves its uninstaller next to the app. A copy from the zip, or one built from source, has none.</summary>
    public static bool Installed(string appFolder)
    {
        try { return Directory.EnumerateFiles(appFolder, "unins*.exe").Any(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Where the app keeps a downloaded setup program until it has run.</summary>
    public static string DownloadFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Windslop", "updates");

    /// <summary>
    /// Removes what an earlier update left in the download folder: the setup program, or part of one, and then the
    /// empty folder. True when nothing is left. A file that is still in use stays, as a setup program does while it
    /// finishes, and the answer is false: the caller may try again.
    /// </summary>
    public static bool ClearDownloads(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return true;
            var left = false;
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                try { File.Delete(file); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { left = true; }
            }
            if (!left) Directory.Delete(folder);
            return !left;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>An automatic check runs at most once a day, and only when the person switched it on.</summary>
    public static bool Due(Settings settings, DateTime now) =>
        settings.AutoUpdateCheck == true && (settings.LastUpdateCheck is not DateTime last || now - last >= TimeSpan.FromHours(24) || last > now);

    /// <summary>
    /// Opens a downloaded file for running, or returns null when it no longer matches its checksum. While the returned
    /// stream is open no other program can change or replace the file, so what was checked is what gets started.
    /// </summary>
    public static FileStream? OpenVerified(string path, string sha256)
    {
        FileStream? stream = null;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (Convert.ToHexStringLower(SHA256.HashData(stream)) == sha256.ToLowerInvariant()) return stream;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        stream?.Dispose();
        return null;
    }
}

/// <summary>Talks to GitHub for the update check. Nothing else in Windslop uses the network.</summary>
public sealed class UpdateClient : IDisposable
{
    const string Unreachable = "GitHub could not be reached. Check the internet connection and try again.";

    readonly HttpClient _http;
    readonly long _maxBytes;

    /// <param name="version">The version of this copy. Only its numbers are sent, as the name of the program asking.</param>
    /// <param name="handler">Tests answer in place of the internet.</param>
    /// <param name="maxBytes">A download larger than this is stopped: no setup program of ours comes close.</param>
    public UpdateClient(string version, HttpMessageHandler? handler = null, long maxBytes = 400L * 1024 * 1024)
    {
        _http = new HttpClient(handler ?? new SocketsHttpHandler { UseCookies = false, MaxAutomaticRedirections = 5 }) { Timeout = Timeout.InfiniteTimeSpan };
        var end = version.IndexOfAny(['+', '-']);
        var numbers = end < 0 ? version : version[..end];
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Windslop", Version.TryParse(numbers, out _) ? numbers : "0"));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        _maxBytes = maxBytes;
    }

    public void Dispose() => _http.Dispose();

    /// <summary>The newest published release, or null when the project has not published one yet.</summary>
    public async Task<Release?> LatestAsync(CancellationToken cancel = default)
    {
        using var limit = Limit(cancel, TimeSpan.FromSeconds(20));
        try
        {
            using var response = await _http.GetAsync(Updates.Feed, limit.Token);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                throw new UpdateException("GitHub is not answering update checks from this internet address right now. Try again in an hour.");
            if (!response.IsSuccessStatusCode) throw new UpdateException($"GitHub answered with an error ({(int)response.StatusCode}). Try again later.");
            return Updates.Parse(await ReadTextAsync(response, 2 * 1024 * 1024, limit.Token))
                ?? throw new UpdateException("GitHub's answer did not describe a release of Windslop.");
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException) { throw new UpdateException(Unreachable); }
    }

    /// <summary>
    /// Downloads the setup program of a release into the folder and returns its path and checksum. The file is kept
    /// only when it matches the checksum the release lists for it; otherwise it is deleted and an error says so.
    /// </summary>
    public async Task<(string Path, string Sha256)> DownloadAsync(Release release, Architecture architecture, string folder, IProgress<int>? progress = null, CancellationToken cancel = default)
    {
        if (Updates.Pick(release, architecture) is not var (installer, sums))
            throw new UpdateException("This release has no setup program for this kind of PC. Download it from the project's page instead.");

        using var limit = Limit(cancel, TimeSpan.FromMinutes(20));
        var target = Path.Combine(folder, installer.Name);
        var part = target + ".part";
        try
        {
            string expected;
            using (var response = await _http.GetAsync(sums.Url, limit.Token))
            {
                if (!response.IsSuccessStatusCode) throw new UpdateException($"The checksum list of the release could not be downloaded ({(int)response.StatusCode}).");
                expected = Updates.ExpectedHash(await ReadTextAsync(response, 64 * 1024, limit.Token), installer.Name)
                    ?? throw new UpdateException("The release does not list a checksum for its setup program, so the download cannot be checked.");
            }

            Directory.CreateDirectory(folder);
            foreach (var old in Directory.EnumerateFiles(folder)) File.Delete(old);

            string actual;
            using (var response = await _http.GetAsync(installer.Url, HttpCompletionOption.ResponseHeadersRead, limit.Token))
            {
                if (!response.IsSuccessStatusCode) throw new UpdateException($"The setup program could not be downloaded ({(int)response.StatusCode}).");
                if (response.RequestMessage?.RequestUri is Uri final && final.Scheme != Uri.UriSchemeHttps) throw new UpdateException("The download was sent to an address that is not secure. It was stopped.");
                var total = response.Content.Headers.ContentLength ?? installer.Size;
                if (total > _maxBytes) throw new UpdateException("The download is far larger than a Windslop setup program. It was stopped.");

                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var input = await response.Content.ReadAsStreamAsync(limit.Token))
                await using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var buffer = new byte[81920];
                    long done = 0;
                    var shown = -1;
                    int read;
                    while ((read = await input.ReadAsync(buffer, limit.Token)) > 0)
                    {
                        done += read;
                        if (done > _maxBytes) throw new UpdateException("The download is far larger than a Windslop setup program. It was stopped.");
                        hash.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), limit.Token);
                        var percent = total > 0 ? (int)Math.Min(100, done * 100 / total) : 0;
                        if (percent != shown) progress?.Report(shown = percent);
                    }
                }
                actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            }

            if (actual != expected) throw new UpdateException("The download does not match the checksum published with the release. It was deleted and nothing was installed.");
            File.Move(part, target, overwrite: true);
            return (target, actual);
        }
        catch (Exception e)
        {
            try { File.Delete(part); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            if (e is HttpRequestException or OperationCanceledException) throw new UpdateException(Unreachable);
            if (e is IOException or UnauthorizedAccessException) throw new UpdateException($"The download could not be saved on this PC: {e.Message}");
            throw;
        }
    }

    static CancellationTokenSource Limit(CancellationToken cancel, TimeSpan time)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        source.CancelAfter(time);
        return source;
    }

    static async Task<string> ReadTextAsync(HttpResponseMessage response, int maxBytes, CancellationToken cancel)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
        using var kept = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancel)) > 0)
        {
            if (kept.Length + read > maxBytes) throw new UpdateException("GitHub's answer was far larger than expected. It was not used.");
            kept.Write(buffer, 0, read);
        }
        return System.Text.Encoding.UTF8.GetString(kept.GetBuffer(), 0, (int)kept.Length);
    }
}
