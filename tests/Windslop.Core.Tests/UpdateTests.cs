using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Windslop.Core;
using Xunit;

namespace Windslop.Core.Tests;

public class UpdateRuleTests
{
    const string From = "https://github.com/Hanna-Hinn/fix-windslop-tool/releases/download/v0.2.0/";

    static string GitHubAnswer(string tag = "v0.2.0", bool draft = false, bool prerelease = false, string from = From) => $$"""
        {
          "tag_name": "{{tag}}",
          "name": "Windslop 0.2.0",
          "draft": {{(draft ? "true" : "false")}},
          "prerelease": {{(prerelease ? "true" : "false")}},
          "html_url": "https://github.com/Hanna-Hinn/fix-windslop-tool/releases/tag/{{tag}}",
          "assets": [
            { "name": "SHA256SUMS.txt", "size": 300, "browser_download_url": "{{from}}SHA256SUMS.txt" },
            { "name": "Windslop-0.2.0-win-x64-setup.exe", "size": 47000000, "browser_download_url": "{{from}}Windslop-0.2.0-win-x64-setup.exe" },
            { "name": "Windslop-0.2.0-win-arm64-setup.exe", "size": 44000000, "browser_download_url": "{{from}}Windslop-0.2.0-win-arm64-setup.exe" },
            { "name": "Windslop-0.2.0-win-x64.zip", "size": 63000000, "browser_download_url": "{{from}}Windslop-0.2.0-win-x64.zip" }
          ]
        }
        """;

    [Fact]
    public void A_published_release_is_read_with_its_files()
    {
        var release = Updates.Parse(GitHubAnswer());

        Assert.NotNull(release);
        Assert.Equal("0.2.0", release.Version);
        Assert.Equal(4, release.Assets.Count);
        Assert.Contains(release.Assets, a => a.Name == "Windslop-0.2.0-win-x64-setup.exe" && a.Size == 47000000);
    }

    [Fact]
    public void A_draft_or_a_pre_release_is_not_an_update()
    {
        Assert.Null(Updates.Parse(GitHubAnswer(draft: true)));
        Assert.Null(Updates.Parse(GitHubAnswer(prerelease: true)));
    }

    [Theory]
    [InlineData("nightly")]
    [InlineData("0.2.0")]
    [InlineData("v0.2")]
    [InlineData("v0.2.0/../../other")]
    public void A_tag_that_is_not_a_version_is_not_an_update(string tag)
    {
        Assert.Null(Updates.Parse(GitHubAnswer(tag)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>Sign in</html>")]
    [InlineData("[]")]
    [InlineData("{}")]
    public void An_answer_that_is_not_a_release_is_not_an_update(string answer)
    {
        Assert.Null(Updates.Parse(answer));
    }

    [Theory]
    [InlineData("0.2.0", "0.1.0", true)]
    [InlineData("0.2.0", "0.1.0+ff66a3a", true)]
    [InlineData("0.10.0", "0.9.0", true)]
    [InlineData("1.0.0", "0.99.99", true)]
    [InlineData("0.1.0", "0.1.0+ff66a3a", false)]
    [InlineData("0.1.0", "0.2.0", false)]
    [InlineData("1.0.0", "1.0.0-beta.1", false)]
    public void Versions_are_compared_by_their_numbers(string candidate, string current, bool newer)
    {
        Assert.Equal(newer, Updates.IsNewer(candidate, current));
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("development")]
    [InlineData("")]
    public void A_copy_that_does_not_know_its_version_is_never_offered_an_update(string current)
    {
        Assert.False(Updates.IsNewer("9.0.0", current));
    }

    [Fact]
    public void The_setup_program_is_picked_for_this_kind_of_processor()
    {
        var release = Updates.Parse(GitHubAnswer())!;

        Assert.Equal("Windslop-0.2.0-win-x64-setup.exe", Updates.Pick(release, Architecture.X64)?.Installer.Name);
        Assert.Equal("Windslop-0.2.0-win-arm64-setup.exe", Updates.Pick(release, Architecture.Arm64)?.Installer.Name);
        Assert.Equal("SHA256SUMS.txt", Updates.Pick(release, Architecture.X64)?.Sums.Name);
        Assert.Null(Updates.Pick(release, Architecture.X86));
    }

    [Theory]
    [InlineData("https://example.com/Hanna-Hinn/fix-windslop-tool/releases/download/v0.2.0/")]
    [InlineData("http://github.com/Hanna-Hinn/fix-windslop-tool/releases/download/v0.2.0/")]
    [InlineData("https://github.com/someone-else/fix-windslop-tool/releases/download/v0.2.0/")]
    [InlineData("https://github.com/Hanna-Hinn/fix-windslop-tool/releases/download/v0.1.0/")]
    [InlineData("https://github.com/Hanna-Hinn/fix-windslop-tool/releases/download/v0.2.0/extra/")]
    public void A_file_from_any_address_but_this_release_of_this_project_is_refused(string from)
    {
        Assert.Null(Updates.Pick(Updates.Parse(GitHubAnswer(from: from))!, Architecture.X64));
    }

    [Fact]
    public void A_release_without_a_checksum_list_has_nothing_to_install()
    {
        var release = Updates.Parse(GitHubAnswer())!;
        var withoutSums = release with { Assets = release.Assets.Where(a => a.Name != Updates.SumsName).ToList() };

        Assert.Null(Updates.Pick(withoutSums, Architecture.X64));
    }

    [Fact]
    public void The_checksum_of_one_file_is_read_from_the_list()
    {
        var sums = """
            4dfec2838f8ac49e948570fd551f966d447979cb3663b97da757f61b8666bdd1  Windslop-0.2.0-win-arm64-setup.exe
            193398C33A83A2A6CD141B2B91AB981EBE6FDCA439EC875C7C8D86A6FE853B70  Windslop-0.2.0-win-x64-setup.exe
            8a5a6711c3766a6e5fb74f280ba0e3551e719ce94538d901fdbd1f8f9920b3f0 *Windslop-0.2.0-win-x64.zip
            """.ReplaceLineEndings("\r\n");

        Assert.Equal("193398c33a83a2a6cd141b2b91ab981ebe6fdca439ec875c7c8d86a6fe853b70", Updates.ExpectedHash(sums, "Windslop-0.2.0-win-x64-setup.exe"));
        Assert.Equal("8a5a6711c3766a6e5fb74f280ba0e3551e719ce94538d901fdbd1f8f9920b3f0", Updates.ExpectedHash(sums, "Windslop-0.2.0-win-x64.zip"));
        Assert.Null(Updates.ExpectedHash(sums, "Windslop-0.3.0-win-x64-setup.exe"));
    }

    [Theory]
    [InlineData("not-a-checksum  Windslop-0.2.0-win-x64-setup.exe")]
    [InlineData("193398c33a83a2a6  Windslop-0.2.0-win-x64-setup.exe")]
    [InlineData("Windslop-0.2.0-win-x64-setup.exe")]
    [InlineData("")]
    public void A_line_without_a_whole_checksum_does_not_count(string sums)
    {
        Assert.Null(Updates.ExpectedHash(sums, "Windslop-0.2.0-win-x64-setup.exe"));
    }

    [Fact]
    public void An_automatic_check_needs_a_yes_and_runs_at_most_once_a_day()
    {
        var now = new DateTime(2026, 12, 30, 12, 0, 0);

        Assert.False(Updates.Due(new Settings(), now)); // never asked
        Assert.False(Updates.Due(new Settings(AutoUpdateCheck: false), now));
        Assert.True(Updates.Due(new Settings(AutoUpdateCheck: true), now));
        Assert.False(Updates.Due(new Settings(AutoUpdateCheck: true, LastUpdateCheck: now.AddHours(-2)), now));
        Assert.True(Updates.Due(new Settings(AutoUpdateCheck: true, LastUpdateCheck: now.AddHours(-25)), now));
        Assert.False(Updates.Due(new Settings(AutoUpdateCheck: false, LastUpdateCheck: now.AddDays(-30)), now));
    }
}

public sealed class UpdateFileTests : IDisposable
{
    readonly string _folder = Directory.CreateTempSubdirectory("windslop-tests-").FullName;

    string Settings_ => Path.Combine(_folder, "Windslop", "settings.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void A_copy_put_there_by_the_setup_program_has_its_uninstaller_next_to_it()
    {
        Assert.False(Updates.Installed(_folder));

        File.WriteAllText(Path.Combine(_folder, "unins000.exe"), "");

        Assert.True(Updates.Installed(_folder));
        Assert.False(Updates.Installed(Path.Combine(_folder, "no-such-folder")));
    }

    [Fact]
    public void A_file_that_matches_its_checksum_is_opened_and_cannot_be_changed_while_it_is_open()
    {
        var file = Path.Combine(_folder, "setup.exe");
        File.WriteAllText(file, "the setup program");
        var checksum = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("the setup program")));

        using var open = Updates.OpenVerified(file, checksum.ToUpperInvariant());

        Assert.NotNull(open);
        Assert.Throws<IOException>(() => File.WriteAllText(file, "something else"));
        Assert.Throws<IOException>(() => File.Delete(file));
    }

    [Fact]
    public void A_file_that_was_changed_after_the_download_is_not_opened()
    {
        var file = Path.Combine(_folder, "setup.exe");
        File.WriteAllText(file, "the setup program");
        var checksum = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("the setup program")));
        File.WriteAllText(file, "something else");

        Assert.Null(Updates.OpenVerified(file, checksum));
        Assert.Null(Updates.OpenVerified(Path.Combine(_folder, "missing.exe"), checksum));
        File.Delete(file); // not held open after a refusal
    }

    [Fact]
    public void A_setup_program_that_has_run_is_removed_and_its_folder_with_it()
    {
        var updates = Path.Combine(_folder, "Windslop", "updates");
        Directory.CreateDirectory(updates);
        File.WriteAllText(Path.Combine(updates, "Windslop-0.2.1-win-x64-setup.exe"), "the setup program");
        File.WriteAllText(Path.Combine(updates, "Windslop-0.2.2-win-x64-setup.exe.part"), "half of a download");
        File.WriteAllText(Settings_, "{}");

        Assert.True(Updates.ClearDownloads(updates));

        Assert.False(Directory.Exists(updates));
        Assert.True(File.Exists(Settings_)); // nothing next to the download folder is touched
    }

    [Fact]
    public void A_setup_program_that_is_still_running_stays_and_is_removed_at_the_next_try()
    {
        var updates = Path.Combine(_folder, "Windslop", "updates");
        Directory.CreateDirectory(updates);
        var setup = Path.Combine(updates, "Windslop-0.2.1-win-x64-setup.exe");
        File.WriteAllText(setup, "the setup program");

        // Windows refuses to delete a program while it runs, the same way it refuses for a file that is held open.
        using (File.Open(setup, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.False(Updates.ClearDownloads(updates));
            Assert.True(File.Exists(setup));
        }

        Assert.True(Updates.ClearDownloads(updates));
        Assert.False(Directory.Exists(updates));
    }

    [Fact]
    public void No_download_folder_means_there_is_nothing_to_remove()
    {
        Assert.True(Updates.ClearDownloads(Path.Combine(_folder, "Windslop", "updates")));
        Assert.True(Directory.Exists(_folder));
    }

    [Fact]
    public void Nobody_is_checked_for_updates_before_they_answered()
    {
        Assert.Null(SettingsFile.Load(Settings_).AutoUpdateCheck);
    }

    [Fact]
    public void The_answer_about_automatic_checks_is_remembered_and_keeps_the_accepted_terms()
    {
        SettingsFile.AcceptTerms(Settings_, new DateTime(2026, 12, 30, 10, 0, 0));

        SettingsFile.SetAutoUpdate(Settings_, true);
        SettingsFile.UpdateChecked(Settings_, new DateTime(2026, 12, 30, 11, 0, 0));

        var loaded = SettingsFile.Load(Settings_);
        Assert.True(loaded.AutoUpdateCheck);
        Assert.Equal(new DateTime(2026, 12, 30, 11, 0, 0), loaded.LastUpdateCheck);
        Assert.True(loaded.TermsAccepted);
        Assert.False(SettingsFile.SetAutoUpdate(Settings_, false).AutoUpdateCheck);
    }

    [Fact]
    public void A_settings_file_from_before_updates_existed_has_no_answer_yet()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Settings_)!);
        File.WriteAllText(Settings_, """{ "termsVersion": "1", "termsAcceptedAt": "2026-12-30T10:00:00" }""");

        var loaded = SettingsFile.Load(Settings_);

        Assert.Null(loaded.AutoUpdateCheck);
        Assert.False(Updates.Due(loaded, new DateTime(2026, 12, 31)));
    }
}

public sealed class UpdateClientTests : IDisposable
{
    const string From = "https://github.com/Hanna-Hinn/fix-windslop-tool/releases/download/v0.2.0/";
    const string InstallerName = "Windslop-0.2.0-win-x64-setup.exe";

    static readonly byte[] Installer = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("the setup program ", 20000)));
    static readonly string InstallerSum = Convert.ToHexStringLower(SHA256.HashData(Installer));
    static readonly Release Published = new("0.2.0",
    [
        new ReleaseAsset(Updates.SumsName, From + Updates.SumsName, 100),
        new ReleaseAsset(InstallerName, From + InstallerName, Installer.Length),
    ]);

    readonly string _folder = Path.Combine(Directory.CreateTempSubdirectory("windslop-tests-").FullName, "updates");
    readonly List<HttpRequestMessage> _asked = [];

    public void Dispose() => Directory.Delete(Path.GetDirectoryName(_folder)!, recursive: true);

    /// <summary>Answers in place of the internet, and keeps what was asked.</summary>
    sealed class FakeWeb(List<HttpRequestMessage> asked, Func<Uri, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            asked.Add(request);
            var response = answer(request.RequestUri!);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }

    UpdateClient Client(Func<Uri, HttpResponseMessage> answer, long maxBytes = 1024 * 1024) => new("0.1.0+ff66a3a", new FakeWeb(_asked, answer), maxBytes);

    static HttpResponseMessage Text(string text, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new StringContent(text) };
    static HttpResponseMessage Bytes(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    Func<Uri, HttpResponseMessage> Release(byte[] installer, string? sums = null) => uri =>
        uri.AbsoluteUri.EndsWith(Updates.SumsName) ? Text(sums ?? $"{InstallerSum}  {InstallerName}\n") : Bytes(installer);

    [Fact]
    public async Task The_check_asks_GitHub_for_the_newest_release_and_says_nothing_about_the_PC()
    {
        using var client = Client(_ => Text("""{ "tag_name": "v0.2.0", "assets": [] }"""));

        var release = await client.LatestAsync();

        Assert.Equal("0.2.0", release?.Version);
        var request = Assert.Single(_asked);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(Updates.Feed, request.RequestUri!.AbsoluteUri);
        Assert.Equal("Windslop/0.1.0", request.Headers.UserAgent.ToString());
        Assert.Null(request.Content);
        var sent = request.ToString();
        Assert.DoesNotContain(Environment.MachineName, sent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Environment.UserName, sent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ff66a3a", sent);
        Assert.Equal(["Accept", "User-Agent"], request.Headers.Select(h => h.Key).Order());
    }

    [Fact]
    public async Task No_published_release_yet_is_not_an_error()
    {
        using var client = Client(_ => Text("""{ "message": "Not Found" }""", HttpStatusCode.NotFound));

        Assert.Null(await client.LatestAsync());
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "Try again in an hour")]
    [InlineData(HttpStatusCode.InternalServerError, "500")]
    public async Task GitHub_refusing_is_said_in_a_sentence(HttpStatusCode code, string words)
    {
        using var client = Client(_ => Text("no", code));

        var error = await Assert.ThrowsAsync<UpdateException>(() => client.LatestAsync());

        Assert.Contains(words, error.Message);
    }

    [Fact]
    public async Task No_internet_is_said_in_a_sentence()
    {
        using var client = Client(_ => throw new HttpRequestException("No such host is known."));

        var error = await Assert.ThrowsAsync<UpdateException>(() => client.LatestAsync());

        Assert.Contains("could not be reached", error.Message);
    }

    [Fact]
    public async Task A_download_that_matches_the_published_checksum_is_kept()
    {
        using var client = Client(Release(Installer));
        var steps = new List<int>();

        var (path, checksum) = await client.DownloadAsync(Published, Architecture.X64, _folder, new Collect(steps));

        Assert.Equal(Path.Combine(_folder, InstallerName), path);
        Assert.Equal(InstallerSum, checksum);
        Assert.Equal(Installer, File.ReadAllBytes(path));
        Assert.Equal([path], Directory.GetFiles(_folder));
        Assert.Equal(100, steps[^1]);
        Assert.Equal([From + Updates.SumsName, From + InstallerName], _asked.Select(r => r.RequestUri!.AbsoluteUri));
    }

    sealed class Collect(List<int> steps) : IProgress<int>
    {
        public void Report(int value) => steps.Add(value);
    }

    [Fact]
    public async Task A_download_that_does_not_match_is_deleted_and_nothing_is_kept()
    {
        var tampered = (byte[])Installer.Clone();
        tampered[100] ^= 1;
        using var client = Client(Release(tampered));

        var error = await Assert.ThrowsAsync<UpdateException>(() => client.DownloadAsync(Published, Architecture.X64, _folder));

        Assert.Contains("does not match the checksum", error.Message);
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task A_release_that_lists_no_checksum_for_its_setup_program_is_not_downloaded()
    {
        using var client = Client(Release(Installer, sums: $"{InstallerSum}  Windslop-0.2.0-win-x64.zip\n"));

        var error = await Assert.ThrowsAsync<UpdateException>(() => client.DownloadAsync(Published, Architecture.X64, _folder));

        Assert.Contains("does not list a checksum", error.Message);
        Assert.Single(_asked); // the setup program was never asked for
        Assert.False(Directory.Exists(_folder));
    }

    [Fact]
    public async Task A_download_far_larger_than_a_setup_program_is_stopped()
    {
        using var client = Client(Release(Installer), maxBytes: 1000);

        var error = await Assert.ThrowsAsync<UpdateException>(() => client.DownloadAsync(Published, Architecture.X64, _folder));

        Assert.Contains("far larger", error.Message);
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task A_setup_program_left_from_an_earlier_update_is_cleared_first()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "Windslop-0.1.5-win-x64-setup.exe"), "old");
        using var client = Client(Release(Installer));

        var (path, _) = await client.DownloadAsync(Published, Architecture.X64, _folder);

        Assert.Equal([path], Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task A_release_with_no_setup_program_for_this_processor_is_said_plainly()
    {
        using var client = Client(Release(Installer));

        var error = await Assert.ThrowsAsync<UpdateException>(() => client.DownloadAsync(Published, Architecture.Arm64, _folder));

        Assert.Contains("no setup program for this kind of PC", error.Message);
        Assert.Empty(_asked);
    }
}
