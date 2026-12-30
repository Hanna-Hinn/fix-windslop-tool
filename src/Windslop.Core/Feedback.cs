using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Windslop.Core;

/// <summary>One thing a feedback note can say. The label is also an option of the "Device feedback" issue form.</summary>
public sealed record FeedbackKind(string Id, string Label, string Ask);

/// <summary>
/// What the person (or an AI assistant working for them) wants to tell the maintainers.
/// CheckId is null when the note is about the app as a whole. Agent is the assistant's name when one wrote the note.
/// </summary>
public sealed record FeedbackRequest(
    string Kind,
    string? CheckId = null,
    string Note = "",
    bool IncludeDevice = true,
    bool IncludeOutcomes = true,
    bool IncludeRaw = false,
    string? Agent = null);

/// <summary>The finished note: the text to post, and the short fields the issue form is opened with.</summary>
public sealed record FeedbackReport(string Title, string Markdown, string Kind, string Check, string Device, string Windows, string Version, string Reporter);

/// <summary>The names that identify this PC and its user, which are taken out of a feedback note.</summary>
public sealed record Identity(string UserName, string MachineName, string UserProfile)
{
    public static Identity Current() =>
        new(Environment.UserName, Environment.MachineName, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
}

/// <summary>
/// Takes out of a text what points at one person or one PC: the user name, the PC name, the user folder, network
/// addresses, account ids and e-mail addresses. It works on patterns, so it can miss something: the person still reads
/// the note before posting it. Placeholders use square brackets because angle brackets vanish on GitHub.
/// </summary>
public static partial class Redact
{
    public const string User = "[user]", Pc = "[pc-name]", Ip = "[ip]", Mac = "[mac]", Sid = "[account-id]", Email = "[email]";

    [GeneratedRegex(@"\b([A-Za-z]:\\Users\\)(?!Public\b|Default\b|All Users\b)[^\\/:*?""<>|\r\n]+")]
    private static partial Regex UserFolder();

    [GeneratedRegex(@"\bS-1-5-21(-\d+){3,4}\b")]
    private static partial Regex AccountId();

    [GeneratedRegex(@"\b[0-9A-Fa-f]{2}([:-][0-9A-Fa-f]{2}){5}\b")]
    private static partial Regex MacAddress();

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}")]
    private static partial Regex EmailAddress();

    // Four numbers with dots are an address, unless the words in front say it is a version (drivers and firmware look the same).
    [GeneratedRegex(@"(?<!(version|driver|build|firmware|bios|release)[ :=]{1,3}v?)(?<![\d.])(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})(?![\d.]*\d)", RegexOptions.IgnoreCase)]
    private static partial Regex IpAddress();

    public static string Text(string? text, Identity who)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var s = text;
        if (who.UserProfile.Length > 3) s = s.Replace(who.UserProfile, @"C:\Users\" + User, StringComparison.OrdinalIgnoreCase);
        s = UserFolder().Replace(s, m => m.Groups[1].Value + User);
        s = AccountId().Replace(s, Sid);
        s = MacAddress().Replace(s, Mac);
        s = EmailAddress().Replace(s, Email);
        s = IpAddress().Replace(s, m => IsAddress(m) ? Ip : m.Value);
        s = Word(s, who.UserName, User);
        s = Word(s, who.MachineName, Pc);
        return s;
    }

    /// <summary>Addresses that say nothing about a network ("any address", this PC itself) are left readable.</summary>
    static bool IsAddress(Match m)
    {
        var parts = new int[4];
        for (var i = 0; i < 4; i++)
            if (!int.TryParse(m.Groups[i + 2].Value, out parts[i]) || parts[i] > 255) return false;
        return !(parts[0] == 127 || parts.All(p => p == 0) || parts.All(p => p == 255));
    }

    static string Word(string text, string name, string placeholder)
    {
        // A very short name would also hit ordinary words, so it is left alone.
        if (name.Trim().Length < 3) return text;
        return Regex.Replace(text, $@"(?<![A-Za-z0-9]){Regex.Escape(name.Trim())}(?![A-Za-z0-9])", placeholder, RegexOptions.IgnoreCase);
    }
}

/// <summary>
/// Builds a feedback note from a scan. Nothing here sends anything: the result is text, which the person reads and
/// then posts on the project's issue tracker or sends by e-mail themselves (or decides not to).
/// </summary>
public static class Feedback
{
    public const string Schema = "windslop-feedback/1";
    public const string IssueTemplate = "device_feedback.yml";

    /// <summary>The two answers to "Who wrote the note?" on the issue form.</summary>
    public const string ByPerson = "I did, with the app", ByAssistant = "An AI assistant, and I read and approved it";

    /// <summary>A web address longer than this is not opened reliably by Windows, so the note then travels on the clipboard instead.</summary>
    public const int MaxUrlLength = 2000;

    // One line, no empty fields: the block is for a program, and a person scrolling past it should not have far to go.
    static readonly JsonSerializerOptions Compact = new(Scanner.Json)
    {
        WriteIndented = false,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static readonly IReadOnlyList<FeedbackKind> Kinds =
    [
        new("false-alarm", "It reports a problem that is not there", "What does the app say, and what shows you that the PC is fine?"),
        new("missed", "It misses a problem that is there", "What is wrong with the PC, and how do you know? Where should the app have seen it?"),
        new("unsafe-advice", "The advice would be unsafe or harmful to follow", "Which advice, and what would go wrong on this PC?"),
        new("unclear", "The explanation is wrong or hard to understand", "Which sentence, and what would have helped?"),
        new("not-checked", "It says \"Not checked\" but should have a result", "What does Windows itself show for this? For example Device Manager or Windows Security."),
        new("correct", "The result is right on this PC", "Anything worth knowing about this PC? A note is optional."),
        new("idea", "An idea for a new check or a better reading", "What should the scan look at, and where could it read that?"),
        new("other", "Something else", "What would you like to tell us?"),
    ];

    public static FeedbackKind? Kind(string? id) => Kinds.FirstOrDefault(k => string.Equals(k.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Why this request cannot become a note, in words for the person, or null when it can.</summary>
    public static string? Problem(FeedbackRequest request, ScanResult? scan)
    {
        var kind = Kind(request.Kind);
        if (kind == null) return $"\"{request.Kind}\" is not a kind of feedback. Choose one of: {string.Join(", ", Kinds.Select(k => k.Id))}.";
        if (!string.IsNullOrWhiteSpace(request.CheckId))
        {
            if (scan == null) return "A note about one check needs the scan it comes from.";
            if (scan.Checks.All(c => c.Id != request.CheckId)) return $"This scan has no check called \"{request.CheckId}\".";
        }
        if (kind.Id != "correct" && request.Note.Trim().Length < 10) return "Please describe it in a sentence or two.";
        if (request.Note.Length > 6000) return "The note is too long. Keep it under 6,000 characters.";
        return null;
    }

    public static FeedbackReport Build(ScanResult? scan, FeedbackRequest request, Identity who, string toolVersion, string windows)
    {
        var kind = Kind(request.Kind) ?? Kinds[^1];
        var check = string.IsNullOrWhiteSpace(request.CheckId) ? null : scan?.Checks.FirstOrDefault(c => c.Id == request.CheckId);
        string Clean(string? text) => Redact.Text(text, who);

        var machine = request.IncludeDevice ? scan?.Machine : null;
        var device = machine == null ? "" : Clean(machine.Model);
        var os = machine == null ? "" : Clean($"{machine.Os} (build {machine.Build})");
        if (os == "" && request.IncludeDevice) os = windows;
        var version = scan?.ToolVersion ?? toolVersion;
        var agent = string.IsNullOrWhiteSpace(request.Agent) ? null : OneLine(Clean(request.Agent));
        var about = check == null ? "Windslop as a whole" : check.Title;

        var md = new StringBuilder();
        md.AppendLine($"## Windslop feedback: {kind.Label}");
        md.AppendLine();
        md.AppendLine($"- **About:** {(check == null ? about : $"{Prose(Clean(check.Title))} (`{check.Id}`)")}");
        md.AppendLine($"- **From:** {(agent == null ? "a person, using the app" : $"an AI assistant ({Prose(agent)}), with the person's approval")}");
        md.AppendLine($"- **Windslop:** {version}");
        if (scan != null)
            md.AppendLine($"- **Scan:** {(scan.Elevated ? "administrator" : "standard user")}, took {Fmt.Num(scan.DurationSeconds, 1)} s");
        md.AppendLine();

        md.AppendLine(agent == null ? "### What the person says" : "### What was found");
        md.AppendLine();
        md.AppendLine(request.Note.Trim().Length == 0 ? "_No note._" : Clean(request.Note.Trim()));
        md.AppendLine();

        if (request.IncludeDevice && (machine != null || os != ""))
        {
            md.AppendLine("### Device");
            md.AppendLine();
            if (machine != null)
            {
                Bullet(md, "Model", Clean(machine.Model));
                Bullet(md, "Processor", Clean(machine.Cpu));
                Bullet(md, "Memory", machine.RamGb > 0 ? $"{Fmt.Num(machine.RamGb, 1)} GB" : "");
                Bullet(md, "Graphics", Clean(string.Join("; ", machine.Gpus)));
                Bullet(md, "Firmware (BIOS)", Clean(machine.Bios));
            }
            Bullet(md, "Windows", os);
            md.AppendLine();
        }

        if (check != null)
        {
            md.AppendLine("### What the check showed");
            md.AppendLine();
            Bullet(md, "Result", $"{Word(check.Severity)}: {Clean(check.Title)}");
            Bullet(md, "Reading", Clean(check.Metric));
            Bullet(md, "Summary", Clean(check.Summary));
            Bullet(md, "How sure", Clean(check.Confidence));
            Bullet(md, "Advice", Clean(check.Next));
            foreach (var line in check.Evidence) Bullet(md, "Evidence", Clean(line));
            foreach (var caution in check.Cautions) Bullet(md, "Caution", Clean(caution.Text));
            md.AppendLine();
            if (request.IncludeRaw && check.Raw.Count > 0)
            {
                md.AppendLine("Raw readings:");
                md.AppendLine();
                md.AppendLine(Fenced("text", string.Join("\n", check.Raw.Select(Clean))));
                md.AppendLine();
            }
        }

        if (request.IncludeOutcomes && scan != null)
        {
            md.AppendLine("### Every check on this PC");
            md.AppendLine();
            md.AppendLine("| Check | Result | Reading |");
            md.AppendLine("| --- | --- | --- |");
            foreach (var c in scan.Checks) md.AppendLine($"| `{c.Id}` {Cell(Clean(c.Title))} | {Word(c.Severity)} | {Cell(Clean(c.Metric))} |");
            md.AppendLine();

            if (scan.Probes is { Count: > 0 } probes)
            {
                md.AppendLine("### How the scan itself went");
                md.AppendLine();
                md.AppendLine("| Probe | Outcome | Time |");
                md.AppendLine("| --- | --- | --- |");
                foreach (var p in probes) md.AppendLine($"| `{Cell(p.Id)}` | {(p.Ok ? "read" : $"failed: {Cell(p.Error ?? "unknown error")}")} | {Fmt.Num(p.Milliseconds)} ms |");
                md.AppendLine();
            }
        }

        md.AppendLine("<details><summary>The same facts, for a program to read</summary>");
        md.AppendLine();
        md.AppendLine(Fenced("json", JsonSerializer.Serialize(Data(scan, request, kind, check, machine, os, version, agent, Clean), Compact)));
        md.AppendLine();
        md.AppendLine("</details>");

        var title = $"{kind.Label}: {(check == null ? "Windslop" : OneLine(Clean(check.Title)))}{(device == "" ? "" : $" on {OneLine(device)}")}";
        return new FeedbackReport(title, md.ToString().ReplaceLineEndings("\n"), kind.Label, check == null ? about : $"{OneLine(Clean(check.Title))} ({check.Id})", OneLine(device), OneLine(os), version,
            agent == null ? ByPerson : ByAssistant);
    }

    /// <summary>The part of a note a program can count: which PC, which result per check, which probe failed.</summary>
    static object Data(ScanResult? scan, FeedbackRequest request, FeedbackKind kind, CheckResult? check, MachineInfo? machine, string os, string version, string? agent, Func<string?, string> clean) => new
    {
        schema = Schema,
        kind = kind.Id,
        check = check?.Id,
        from = agent == null ? "person" : "assistant",
        assistant = agent,
        toolVersion = version,
        elevated = scan?.Elevated,
        durationSeconds = scan?.DurationSeconds,
        device = machine == null ? null : new
        {
            model = clean(machine.Model),
            cpu = clean(machine.Cpu),
            ramGb = machine.RamGb,
            gpus = machine.Gpus.Select(clean).ToList(),
            os = clean(machine.Os),
            build = machine.Build,
            bios = clean(machine.Bios),
        },
        windows = machine == null && os != "" ? os : null,
        checks = request.IncludeOutcomes ? scan?.Checks.Select(c => new { id = c.Id, severity = c.Severity, title = clean(c.Title) }).ToList() : null,
        probes = request.IncludeOutcomes ? scan?.Probes : null,
    };

    /// <summary>
    /// The address of the project's feedback form with the short fields filled in. The note itself is added only when
    /// the whole address stays short enough to open; otherwise the person pastes it from the clipboard.
    /// </summary>
    public static (string Url, bool HasNote) IssueUrl(FeedbackReport report, int maxLength = MaxUrlLength)
    {
        var parts = new List<(string Key, string Value)>
        {
            ("template", IssueTemplate), ("title", report.Title), ("kind", report.Kind), ("check", report.Check),
            ("device", report.Device), ("windows", report.Windows), ("version", report.Version), ("reporter", report.Reporter),
        };
        string Join(IEnumerable<(string Key, string Value)> list) =>
            $"{Project.Url}/issues/new?" + string.Join("&", list.Where(p => p.Value != "").Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}"));

        var full = Join(parts.Append(("report", report.Markdown)));
        return full.Length <= maxLength ? (full, true) : (Join(parts), false);
    }

    /// <summary>
    /// "mailto:" and the project's feedback address, which is the only thing of this kind the app opens. The "+" signs
    /// are written as %2B, because some mail programs read a bare "+" as a space.
    /// </summary>
    public static readonly string MailTo = "mailto:" + string.Join("@", Project.FeedbackEmail.Split('@').Select(Uri.EscapeDataString));

    /// <summary>What a new message says when the note is too long to travel in its address.</summary>
    public const string MailPlaceholder = "Paste the Windslop note here, read it once more, then send.";

    /// <summary>
    /// The address that opens a new e-mail to the project in the person's own mail program. Like the feedback form, it
    /// carries the note only when the whole address stays short enough to open; otherwise the person pastes it.
    /// </summary>
    public static (string Url, bool HasNote) MailUrl(FeedbackReport report, int maxLength = MaxUrlLength)
    {
        // Mail programs expect line breaks in a "mailto:" address as CR LF.
        string Join(string body) =>
            $"{MailTo}?subject={Uri.EscapeDataString($"[Windslop] {report.Title}")}&body={Uri.EscapeDataString(body.ReplaceLineEndings("\r\n"))}";

        var full = Join(report.Markdown);
        return full.Length <= maxLength ? (full, true) : (Join(MailPlaceholder), false);
    }

    /// <summary>Saves a copy of the note on this PC and returns its path, or "" when it could not be written.</summary>
    public static string Save(FeedbackReport report, string folder, DateTime now)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var name = $"feedback-{now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture)}";
            for (var n = 0; n < 50; n++)
            {
                var file = Path.Combine(folder, n == 0 ? $"{name}.md" : $"{name}-{n + 1}.md");
                if (File.Exists(file)) continue;
                File.WriteAllText(file, $"# {report.Title}\n\n{report.Markdown}", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                return file;
            }
            return "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return "";
        }
    }

    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Windslop", "feedback");

    static string Word(Severity severity) => severity switch
    {
        Severity.Critical => "Critical",
        Severity.Warning => "Warning",
        Severity.Healthy => "Healthy",
        _ => "Not checked",
    };

    static void Bullet(StringBuilder md, string label, string value)
    {
        if (!string.IsNullOrWhiteSpace(value)) md.AppendLine($"- **{label}:** {Prose(value)}");
    }

    static string OneLine(string text) => string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// Text that came from the PC, made safe to sit in a posted note: one line, no markup of its own, and no "@name"
    /// that would notify a stranger on GitHub (driver and service names often start with "@").
    /// </summary>
    static string Prose(string text) =>
        OneLine(text).Replace("<", "\\<").Replace("`", "'").Replace("@", "@\u200B");

    static string Cell(string text) => Prose(text).Replace("|", "\\|");

    /// <summary>A code block whose fence is longer than any run of backticks inside it, so the text cannot end it early.</summary>
    static string Fenced(string language, string text)
    {
        var longest = 0;
        var run = 0;
        foreach (var c in text)
        {
            run = c == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }
        var fence = new string('`', Math.Max(3, longest + 1));
        return $"{fence}{language}\n{text}\n{fence}";
    }
}
