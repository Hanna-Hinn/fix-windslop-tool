using System.Text.Json;
using Windslop.Core;
using Xunit;

namespace Windslop.Core.Tests;

/// <summary>A made-up PC. Nothing here comes from a real machine.</summary>
static class Sample
{
    public static readonly Identity Who = new("maria", "AERO-15", @"C:\Users\maria");

    public static CheckResult Check(string id, string title, Severity severity, string metric = "A reading", string[]? raw = null, string[]? evidence = null) =>
        new(id, title, severity, metric, "A summary.", evidence ?? ["Something the scan saw."], "High.", "Nothing needed.", raw ?? ["raw = 1"]);

    public static ScanResult Scan(params CheckResult[] checks) => new(
        new DateTime(2026, 12, 30, 10, 42, 0), false, 18.6,
        new MachineInfo("Contoso Aero 15", "Contoso Core 7", 15.7, ["Contoso Iris", "Northwind RTX"], "Windows 11 Home 24H2", "26100.2605", "F.21"),
        [], checks.Length > 0 ? checks : [Check("battery", "Battery is badly worn", Severity.Critical, "41% of original capacity"), Check("disk", "Disk space and health", Severity.Healthy)],
        new Graphs([], "", [], 60, null, new MemoryGraph(15.7, 9.8, []), new TimelineGraph(new DateTime(2026, 9, 1), new DateTime(2026, 12, 30), []), new BackgroundGraph(214, 23, 6, []), []),
        null, "0.1.0+abc1234",
        [new ProbeRun("battery", 2950, true), new ProbeRun("devices", 61, false, "ManagementException")]);

    public static FeedbackReport Report(FeedbackRequest request, ScanResult? scan = null) =>
        Feedback.Build(scan ?? Scan(), request, Who, "0.1.0+abc1234", "Windows 10.0.26100");
}

public class RedactTests
{
    static string Clean(string text) => Redact.Text(text, Sample.Who);

    [Fact]
    public void The_user_folder_loses_the_user_name()
    {
        Assert.Equal(@"C:\Users\[user]\AppData\Local\Temp\report.xml", Clean(@"C:\Users\maria\AppData\Local\Temp\report.xml"));
        Assert.Equal(@"D:\Users\[user]\Desktop", Clean(@"D:\Users\Someone Else\Desktop"));
    }

    [Fact]
    public void Folders_every_PC_has_are_kept()
    {
        Assert.Equal(@"C:\Users\Public\Desktop", Clean(@"C:\Users\Public\Desktop"));
    }

    [Fact]
    public void The_user_name_and_the_PC_name_are_taken_out_as_whole_words_only()
    {
        Assert.Equal("Signed in as [user] on [pc-name].", Clean("Signed in as Maria on aero-15."));
        Assert.Equal("The Mariana trench", Clean("The Mariana trench"));
    }

    [Fact]
    public void A_very_short_name_is_left_alone_because_it_would_hit_ordinary_words()
    {
        Assert.Equal("a PC is a PC", Redact.Text("a PC is a PC", new Identity("a", "PC", "")));
    }

    [Fact]
    public void Network_addresses_account_ids_and_mail_addresses_are_taken_out()
    {
        Assert.Equal("listening on [ip]:139", Clean("listening on 192.168.1.37:139"));
        Assert.Equal("adapter [mac]", Clean("adapter 3C-52-82-1A-9F-0E"));
        Assert.Equal("adapter [mac]", Clean("adapter 3c:52:82:1a:9f:0e"));
        Assert.Equal("profile of [account-id]", Clean("profile of S-1-5-21-1004336348-1177238915-682003330-1001"));
        Assert.Equal("ask [email] about it", Clean("ask maria.lopez@example.com about it"));
    }

    [Fact]
    public void Addresses_that_say_nothing_about_a_network_stay_readable()
    {
        Assert.Equal("0.0.0.0:445 and 127.0.0.1:5354", Clean("0.0.0.0:445 and 127.0.0.1:5354"));
    }

    [Fact]
    public void A_version_number_is_not_mistaken_for_an_address()
    {
        Assert.Equal("driver 31.0.101.5186", Clean("driver 31.0.101.5186"));
        Assert.Equal("driver 27.20.100.96", Clean("driver 27.20.100.96"));
        Assert.Equal("BIOS version 1.24.3.7", Clean("BIOS version 1.24.3.7"));
        Assert.Equal("build 10.0.26100.2605", Clean("build 10.0.26100.2605"));
        Assert.Equal("part 1.2.3.4.5", Clean("part 1.2.3.4.5"));
        Assert.Equal("code 300.1.2.3", Clean("code 300.1.2.3"));
    }

    [Fact]
    public void Nothing_in_gives_nothing_out()
    {
        Assert.Equal("", Clean(""));
        Assert.Equal("", Redact.Text(null, Sample.Who));
    }
}

public class FeedbackTests
{
    const string Note = "The battery was replaced last week and holds a full day.";

    [Fact]
    public void A_note_about_a_check_says_what_the_check_showed_and_on_which_PC()
    {
        var report = Sample.Report(new FeedbackRequest("false-alarm", "battery", Note));

        Assert.Equal("It reports a problem that is not there: Battery is badly worn on Contoso Aero 15", report.Title);
        Assert.Contains("## Windslop feedback: It reports a problem that is not there", report.Markdown);
        Assert.Contains("- **About:** Battery is badly worn (`battery`)", report.Markdown);
        Assert.Contains("- **From:** a person, using the app", report.Markdown);
        Assert.Contains(Note, report.Markdown);
        Assert.Contains("- **Model:** Contoso Aero 15", report.Markdown);
        Assert.Contains("- **Windows:** Windows 11 Home 24H2 (build 26100.2605)", report.Markdown);
        Assert.Contains("- **Result:** Critical: Battery is badly worn", report.Markdown);
        Assert.Contains("| `disk` Disk space and health | Healthy | A reading |", report.Markdown);
        Assert.Equal("Battery is badly worn (battery)", report.Check);
        Assert.Equal("Contoso Aero 15", report.Device);
        Assert.Equal("0.1.0+abc1234", report.Version);
        Assert.Equal(Feedback.ByPerson, report.Reporter);
    }

    [Fact]
    public void How_each_probe_went_is_part_of_the_note()
    {
        var report = Sample.Report(new FeedbackRequest("not-checked", null, "The device list is empty on this PC."));

        Assert.Contains("| `battery` | read | 2,950 ms |", report.Markdown);
        Assert.Contains("| `devices` | failed: ManagementException | 61 ms |", report.Markdown);
    }

    [Fact]
    public void Raw_readings_are_only_in_the_note_when_asked_for()
    {
        var scan = Sample.Scan(Sample.Check("battery", "Battery", Severity.Warning, raw: ["CYCLE COUNT 312"]));

        Assert.DoesNotContain("CYCLE COUNT", Sample.Report(new FeedbackRequest("false-alarm", "battery", Note), scan).Markdown);
        Assert.Contains("CYCLE COUNT 312", Sample.Report(new FeedbackRequest("false-alarm", "battery", Note, IncludeRaw: true), scan).Markdown);
    }

    [Fact]
    public void The_device_and_the_table_of_results_can_be_left_out()
    {
        var report = Sample.Report(new FeedbackRequest("false-alarm", "battery", Note, IncludeDevice: false, IncludeOutcomes: false));

        Assert.DoesNotContain("Contoso", report.Markdown);
        Assert.DoesNotContain("26100", report.Markdown);
        Assert.DoesNotContain("Disk space", report.Markdown);
        Assert.DoesNotContain("ManagementException", report.Markdown);
        Assert.Equal("", report.Device);
        Assert.Equal("It reports a problem that is not there: Battery is badly worn", report.Title);
    }

    [Fact]
    public void What_identifies_the_person_is_taken_out_of_every_part()
    {
        var scan = Sample.Scan(Sample.Check("battery", "Battery", Severity.Warning, metric: "report for maria",
            raw: [@"written to C:\Users\maria\AppData\Local\Temp\battery.xml", "host AERO-15 at 192.168.1.37"],
            evidence: ["Signed in as maria."]));

        var report = Sample.Report(new FeedbackRequest("false-alarm", "battery", @"See C:\Users\maria\invoice.pdf, sent by maria@example.com.", IncludeRaw: true), scan);

        Assert.DoesNotContain("maria", report.Markdown, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AERO-15", report.Markdown, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("192.168", report.Markdown);
        Assert.Contains(@"C:\Users\[user]\invoice.pdf", report.Markdown);
    }

    [Fact]
    public void Text_from_the_PC_cannot_notify_strangers_or_break_the_layout()
    {
        var scan = Sample.Scan(Sample.Check("background", "Background load", Severity.Warning, metric: "a | b",
            raw: ["```", "still raw"], evidence: ["@oem41.inf starts <b>with</b> `Windows`"]));

        var report = Sample.Report(new FeedbackRequest("unclear", "background", Note, IncludeRaw: true), scan);

        Assert.DoesNotContain("@oem41", report.Markdown, StringComparison.Ordinal);
        Assert.Contains("@\u200Boem41.inf starts \\<b>with\\</b> 'Windows'", report.Markdown);
        Assert.Contains("| a \\| b |", report.Markdown);
        Assert.Contains("````text\n```\nstill raw\n````", report.Markdown);
    }

    [Fact]
    public void A_note_from_an_AI_assistant_says_so()
    {
        var report = Sample.Report(new FeedbackRequest("missed", null, Note, Agent: "Some Assistant"));

        Assert.Contains("- **From:** an AI assistant (Some Assistant), with the person's approval", report.Markdown);
        Assert.Contains("- **About:** Windslop as a whole", report.Markdown);
        Assert.Equal(Feedback.ByAssistant, report.Reporter);
    }

    [Fact]
    public void A_note_can_be_written_without_a_scan()
    {
        var report = Feedback.Build(null, new FeedbackRequest("other", null, "The app does not start on this PC."), Sample.Who, "0.1.0+abc1234", "Windows 10.0.19045");

        Assert.Equal("Something else: Windslop", report.Title);
        Assert.Contains("- **Windslop:** 0.1.0+abc1234", report.Markdown);
        Assert.Contains("- **Windows:** Windows 10.0.19045", report.Markdown);
    }

    [Fact]
    public void The_note_ends_with_the_same_facts_for_a_program_to_read()
    {
        var report = Sample.Report(new FeedbackRequest("false-alarm", "battery", Note, Agent: "Some Assistant"));

        var start = report.Markdown.IndexOf("```json\n", StringComparison.Ordinal) + "```json\n".Length;
        var json = report.Markdown[start..report.Markdown.IndexOf("\n```", start, StringComparison.Ordinal)];
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal(Feedback.Schema, root.GetProperty("schema").GetString());
        Assert.Equal("false-alarm", root.GetProperty("kind").GetString());
        Assert.Equal("battery", root.GetProperty("check").GetString());
        Assert.Equal("assistant", root.GetProperty("from").GetString());
        Assert.Equal("Contoso Aero 15", root.GetProperty("device").GetProperty("model").GetString());
        Assert.Equal("critical", root.GetProperty("checks")[0].GetProperty("severity").GetString());
        Assert.Equal("ManagementException", root.GetProperty("probes")[1].GetProperty("error").GetString());
    }

    [Theory]
    [InlineData("nonsense", null, Note, "is not a kind of feedback")]
    [InlineData("false-alarm", "no-such-check", Note, "has no check called")]
    [InlineData("false-alarm", "battery", "too short", "describe it")]
    public void A_request_that_cannot_become_a_note_says_why(string kind, string? check, string note, string expected)
    {
        Assert.Contains(expected, Feedback.Problem(new FeedbackRequest(kind, check, note), Sample.Scan()));
    }

    [Fact]
    public void A_good_request_has_no_problem_and_a_confirmation_needs_no_note()
    {
        Assert.Null(Feedback.Problem(new FeedbackRequest("false-alarm", "battery", Note), Sample.Scan()));
        Assert.Null(Feedback.Problem(new FeedbackRequest("correct", "battery"), Sample.Scan()));
        Assert.Null(Feedback.Problem(new FeedbackRequest("other", null, Note), null));
        Assert.NotNull(Feedback.Problem(new FeedbackRequest("false-alarm", "battery", Note), null));
        Assert.NotNull(Feedback.Problem(new FeedbackRequest("other", null, new string('x', 6001)), null));
    }

    [Fact]
    public void The_address_of_the_form_carries_the_short_fields_and_stays_short()
    {
        var report = Sample.Report(new FeedbackRequest("false-alarm", "battery", Note));

        var (url, hasNote) = Feedback.IssueUrl(report);

        Assert.False(hasNote);
        Assert.StartsWith(Project.Url + "/issues/new?template=device_feedback.yml&title=", url);
        Assert.Contains("&kind=It%20reports%20a%20problem%20that%20is%20not%20there", url);
        Assert.Contains("&check=Battery%20is%20badly%20worn%20%28battery%29", url);
        Assert.Contains("&device=Contoso%20Aero%2015", url);
        Assert.Contains("&version=0.1.0%2Babc1234", url);
        Assert.DoesNotContain("&report=", url);
        Assert.True(url.Length <= Feedback.MaxUrlLength);
    }

    [Fact]
    public void A_note_that_fits_travels_in_the_address()
    {
        var report = Sample.Report(new FeedbackRequest("false-alarm", "battery", Note));

        var (url, hasNote) = Feedback.IssueUrl(report, maxLength: 100_000);

        Assert.True(hasNote);
        Assert.Contains("&report=%23%23%20Windslop%20feedback", url);
    }

    [Fact]
    public void A_long_note_opens_an_empty_message_to_the_project_and_is_pasted()
    {
        var report = Sample.Report(new FeedbackRequest("false-alarm", "battery", Note));

        var (url, hasNote) = Feedback.MailUrl(report);

        Assert.False(hasNote);
        Assert.StartsWith(Feedback.MailTo + "?subject=%5BWindslop%5D%20", url);
        Assert.EndsWith("&body=" + Uri.EscapeDataString(Feedback.MailPlaceholder), url);
        Assert.True(url.Length <= Feedback.MaxUrlLength);
    }

    [Fact]
    public void A_note_that_fits_travels_in_the_message()
    {
        var report = Sample.Report(new FeedbackRequest("false-alarm", "battery", Note));

        var (url, hasNote) = Feedback.MailUrl(report, maxLength: 100_000);

        Assert.True(hasNote);
        Assert.Contains("&body=%23%23%20Windslop%20feedback", url);
        // Mail programs want CR LF between lines, and never a bare line feed.
        Assert.Contains("%0D%0A", url);
        Assert.DoesNotContain("%0A", url.Replace("%0D%0A", ""), StringComparison.Ordinal);
    }

    [Fact]
    public void The_message_goes_to_the_feedback_address_and_nowhere_else()
    {
        var (url, _) = Feedback.MailUrl(Sample.Report(new FeedbackRequest("other", null, "cc=someone@example.com&bcc=other@example.com & to=x")), maxLength: 100_000);

        Assert.Equal("mailto:" + Project.FeedbackEmail, Uri.UnescapeDataString(Feedback.MailTo));
        // A bare "+" is read as a space by some mail programs, which would send the note to a different address.
        Assert.DoesNotContain("+", Feedback.MailTo, StringComparison.Ordinal);
        // The note is one escaped value: nothing in it can add a recipient or a second field.
        var query = url[(url.IndexOf('?') + 1)..].Split('&');
        Assert.Equal(2, query.Length);
        Assert.StartsWith("subject=", query[0]);
        Assert.StartsWith("body=", query[1]);
    }

    [Fact]
    public void The_feedback_address_is_written_down_in_one_place_only()
    {
        // The mail program fills it in. It is not printed in the window, by the command line, in a note or in a document.
        var local = Project.FeedbackEmail.Split('@', '+')[0];
        string[] folders = ["src", "docs", "scripts", ".github", ".claude", "tests"];
        string[] kinds = [".cs", ".js", ".html", ".css", ".md", ".ps1", ".yml", ".xaml", ".json"];
        var files = Directory.GetFiles(Repo.Root, "*.md")
            .Concat(folders.SelectMany(f => Directory.EnumerateFiles(Path.Combine(Repo.Root, f), "*", SearchOption.AllDirectories)))
            .Where(f => kinds.Contains(Path.GetExtension(f)))
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"));

        var found = files.Where(f => File.ReadAllText(f).Contains(local, StringComparison.OrdinalIgnoreCase)).Select(f => Path.GetFileName(f)).ToList();

        Assert.Equal(["Support.cs"], found);
        var report = Sample.Report(new FeedbackRequest("false-alarm", "battery", Note));
        Assert.DoesNotContain(local, report.Markdown, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(local, report.Title, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Every_kind_of_feedback_is_an_option_of_the_issue_form()
    {
        var form = File.ReadAllText(Path.Combine(Repo.Root, ".github", "ISSUE_TEMPLATE", Feedback.IssueTemplate));

        Assert.All(Feedback.Kinds, k => Assert.Contains($"- {k.Label}\n", form.ReplaceLineEndings("\n")));
        Assert.Contains($"- {Feedback.ByPerson}\n", form.ReplaceLineEndings("\n"));
        Assert.Contains($"- {Feedback.ByAssistant}\n", form.ReplaceLineEndings("\n"));
        Assert.All(new[] { "kind", "check", "device", "windows", "version", "report", "reporter" }, id => Assert.Contains($"id: {id}\n", form.ReplaceLineEndings("\n")));
    }
}

public sealed class FeedbackFileTests : IDisposable
{
    readonly string _folder = Directory.CreateTempSubdirectory("windslop-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void A_saved_note_is_named_after_the_time_and_never_replaces_another()
    {
        var report = Sample.Report(new FeedbackRequest("other", null, "The app does not start on this PC."));
        var now = new DateTime(2026, 12, 30, 9, 39, 9);

        var first = Feedback.Save(report, _folder, now);
        var second = Feedback.Save(report, _folder, now);

        Assert.Equal(Path.Combine(_folder, "feedback-20261230-093909.md"), first);
        Assert.Equal(Path.Combine(_folder, "feedback-20261230-093909-2.md"), second);
        Assert.StartsWith("# Something else: Windslop on Contoso Aero 15\n\n## Windslop feedback", File.ReadAllText(first));
    }

    [Fact]
    public void A_folder_that_cannot_be_written_gives_no_file()
    {
        var file = Path.Combine(_folder, "in-the-way");
        File.WriteAllText(file, "not a folder");

        Assert.Equal("", Feedback.Save(Sample.Report(new FeedbackRequest("other", null, "The app does not start.")), Path.Combine(file, "feedback"), new DateTime(2026, 12, 30)));
    }
}

public class SavedScanTests
{
    [Fact]
    public void A_scan_reads_back_the_way_it_was_written()
    {
        var scan = Sample.Scan(Sample.Check("battery", "Battery", Severity.Warning) with { Category = "device", Cautions = [new Caution("Read this first.", "hardware")] });

        var back = Scanner.FromJson(Scanner.ToJson(scan));

        Assert.NotNull(back);
        Assert.Equal(scan.ScannedAt, back.ScannedAt);
        Assert.Equal(scan.Machine.Model, back.Machine.Model);
        Assert.Equal(scan.Machine.Gpus, back.Machine.Gpus);
        Assert.Equal(Severity.Warning, back.Checks[0].Severity);
        Assert.Equal("device", back.Checks[0].Category);
        Assert.Equal("hardware", back.Checks[0].Cautions[0].See);
        Assert.Equal(scan.Probes, back.Probes);
        Assert.Equal("0.1.0+abc1234", back.ToolVersion);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("[1, 2]")]
    [InlineData("{\"checks\": 5}")]
    public void Anything_that_is_not_a_scan_is_refused(string text)
    {
        Assert.Null(Scanner.FromJson(text));
    }
}

public sealed class TermsTests : IDisposable
{
    readonly string _folder = Directory.CreateTempSubdirectory("windslop-tests-").FullName;

    string File_ => Path.Combine(_folder, "Windslop", "settings.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void The_terms_in_the_program_are_the_version_the_app_asks_for()
    {
        Assert.Contains($"\nVersion {Terms.Version} ·", Docs.Terms);
        Assert.Equal(File.ReadAllText(Path.Combine(Repo.Root, "TERMS.md")).ReplaceLineEndings("\n"), Docs.Terms);
    }

    [Fact]
    public void The_guide_for_AI_assistants_is_in_the_program_and_names_every_kind_of_feedback()
    {
        Assert.StartsWith("# Windslop: guide for AI assistants", Docs.AgentGuide);
        Assert.All(Feedback.Kinds, k => Assert.Contains($"`{k.Id}`", Docs.AgentGuide));
    }

    [Fact]
    public void A_first_run_has_accepted_nothing()
    {
        Assert.False(SettingsFile.Load(File_).TermsAccepted);
    }

    [Fact]
    public void Accepting_is_remembered_with_the_time()
    {
        var now = new DateTime(2026, 12, 30, 10, 0, 0);

        Assert.True(SettingsFile.AcceptTerms(File_, now).TermsAccepted);

        var loaded = SettingsFile.Load(File_);
        Assert.True(loaded.TermsAccepted);
        Assert.Equal(now, loaded.TermsAcceptedAt);
    }

    [Fact]
    public void An_older_version_of_the_terms_does_not_count()
    {
        SettingsFile.Save(File_, new Settings("0", new DateTime(2026, 1, 1)));

        Assert.False(SettingsFile.Load(File_).TermsAccepted);
    }

    [Fact]
    public void A_damaged_settings_file_is_a_first_run_again()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
        File.WriteAllText(File_, "{ not json");

        Assert.False(SettingsFile.Load(File_).TermsAccepted);
    }
}

public class SetupTests
{
    static readonly SetupFacts AllThere = new(Windows: true, WindowsBuild: 26100, WebView2: "131.0.2903.112", HelperPresent: true,
        SystemLogReadable: true, ApplicationLogReadable: true, PowerCfgPresent: true, Elevated: false);

    static SetupItem Item(SetupFacts facts, string id) => Setup.Check(facts).Single(i => i.Id == id);

    [Fact]
    public void A_PC_with_everything_is_ready()
    {
        var items = Setup.Check(AllThere);

        Assert.All(items, i => Assert.Equal("ok", i.State));
        Assert.True(Setup.Ready(items, forWindow: true));
        Assert.Contains("Windows 11", Item(AllThere, "windows").Detail);
        Assert.Contains("Windows 10", Item(AllThere with { WindowsBuild = 19045 }, "windows").Detail);
    }

    [Fact]
    public void Without_WebView2_the_window_cannot_work_but_the_command_line_can()
    {
        var items = Setup.Check(AllThere with { WebView2 = null });
        var item = items.Single(i => i.Id == "webview2");

        Assert.Equal("needed", item.State);
        Assert.Equal("webview2", item.Link);
        Assert.NotEqual("", item.Fix);
        Assert.False(Setup.Ready(items, forWindow: true));
        Assert.True(Setup.Ready(items, forWindow: false));
    }

    [Fact]
    public void An_old_Windows_is_not_ready_either_way()
    {
        var items = Setup.Check(AllThere with { WindowsBuild = 9600 });

        Assert.Equal("needed", items.Single(i => i.Id == "windows").State);
        Assert.False(Setup.Ready(items, forWindow: false));
    }

    [Fact]
    public void What_is_missing_but_not_needed_only_limits_the_scan()
    {
        var facts = AllThere with { HelperPresent = false, SystemLogReadable = false, PowerCfgPresent = false };
        var items = Setup.Check(facts);

        Assert.All(new[] { "helper", "logs", "powercfg" }, id => Assert.Equal("limited", items.Single(i => i.Id == id).State));
        Assert.StartsWith("The System log could not be read", Item(facts, "logs").Detail);
        Assert.True(Setup.Ready(items, forWindow: true));
    }

    [Fact]
    public void Every_link_is_one_the_app_knows()
    {
        var worst = new SetupFacts(false, 0, null, false, false, false, false, false);

        Assert.All(Setup.Check(worst).Where(i => i.Link != null), i => Assert.True(Project.Links.ContainsKey(i.Link!)));
        Assert.All(Project.Links.Values, url => Assert.StartsWith("https://", url));
    }

    [Fact]
    public void The_state_the_window_gets_says_whether_the_terms_are_accepted()
    {
        var fresh = Setup.State(AllThere, new Settings(), forWindow: true);
        var accepted = Setup.State(AllThere, new Settings(Terms.Version, new DateTime(2026, 12, 30)), forWindow: true);

        Assert.False(fresh.TermsAccepted);
        Assert.Null(fresh.TermsAcceptedAt);
        Assert.True(accepted.TermsAccepted);
        Assert.True(accepted.Ready);
        Assert.Equal(Feedback.Kinds, accepted.Kinds);
        Assert.Matches(@"^\d+\.\d+\.\d+", accepted.Version);
    }
}

static class Repo
{
    /// <summary>The folder that holds Windslop.sln, found by walking up from where the tests run.</summary>
    public static string Root
    {
        get
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "Windslop.sln"))) return dir.FullName;
            throw new InvalidOperationException("Windslop.sln was not found above the test folder.");
        }
    }
}
