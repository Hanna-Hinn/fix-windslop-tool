using System.Text;
using System.Text.Json;
using Windslop.Core;

// Command-line runner for the read-only scan, and for what goes around it: the terms, the setup check and feedback notes.
// Nothing here sends anything anywhere. "Windslop.Cli --help" lists every option.
const int Done = 0, Failed = 1, TermsNeeded = 2, SetupNeeded = 3, BadArguments = 4;

const string Usage = """
    Windslop: a read-only health check for Windows PCs. It changes nothing and sends nothing.

    Scan
      Windslop.Cli                        scan this PC and print the result as JSON
      Windslop.Cli --out <file>           write the JSON to a file instead
      --accept-terms                      accept the terms of use (see --terms) for this and later scans

    Before the first scan
      Windslop.Cli --terms                print the terms of use
      Windslop.Cli --setup [--json]       check what Windslop needs on this PC, and say what is missing

    Feedback (builds a note for the maintainers; you read it and post or e-mail it yourself)
      Windslop.Cli --feedback --kind <kind> --note <text> [--scan <file>] [--check <id>]
        --scan <file>                     the saved scan the note is about
        --kind <kind>                     false-alarm, missed, unsafe-advice, unclear, not-checked, correct, idea, other
        --check <id>                      the check the note is about, for example battery
        --note <text> | --note-file <f>   what was seen, what is true, and how you know
        --raw                             add the raw readings of that check
        --no-device  --no-outcomes        leave out the device description, or the table of all results
        --agent <name>                    the note was written by an AI assistant with this name
        --out <file>                      write the note to a file instead of printing it
        --json                            print the note, its title, the address of the feedback form and
                                          the e-mail address for feedback as JSON

    AI assistants
      Windslop.Cli --agent-guide          how to run Windslop for a person, and how to offer feedback

    Exit codes: 0 done, 1 failed, 2 terms not accepted, 3 something needed is missing, 4 wrong arguments.
    """;

string[] takesValue = ["--out", "--scan", "--kind", "--check", "--note", "--note-file", "--agent"];
string[] switches = ["--help", "-h", "/?", "--terms", "--accept-terms", "--setup", "--json", "--agent-guide", "--feedback", "--raw", "--no-device", "--no-outcomes"];
var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
for (var i = 0; i < args.Length; i++)
{
    if (takesValue.Contains(args[i], StringComparer.OrdinalIgnoreCase) && i + 1 < args.Length) values[args[i]] = args[++i];
    else if (switches.Contains(args[i], StringComparer.OrdinalIgnoreCase)) flags.Add(args[i]);
    else
    {
        Console.Error.WriteLine($"\"{args[i]}\" is not an option, or its value is missing. Try: Windslop.Cli --help");
        return BadArguments;
    }
}

// Notes and the guide hold more than plain ASCII. Without this, redirected output would turn those characters into "?".
try { Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false); }
catch (IOException) { }

if (flags.Contains("--help") || flags.Contains("-h") || flags.Contains("/?")) { Console.WriteLine(Usage); return Done; }
if (flags.Contains("--terms")) { Console.WriteLine(Docs.Terms); return Done; }
if (flags.Contains("--agent-guide")) { Console.WriteLine(Docs.AgentGuide); return Done; }
if (flags.Contains("--setup")) return ShowSetup();
if (flags.Contains("--feedback")) return BuildFeedback();
return Scan();

int Scan()
{
    if (!OperatingSystem.IsWindows())
    {
        Console.Error.WriteLine("Windslop scans Windows PCs, and this is not one. \"--feedback\", \"--terms\" and \"--agent-guide\" work anywhere.");
        return SetupNeeded;
    }
    if (!TermsAccepted()) return TermsNeeded;

    try
    {
        var result = Scanner.Run(label => Console.Error.WriteLine(label + "..."));
        var json = Scanner.ToJson(result);
        if (values.TryGetValue("--out", out var outFile)) ScanOutput.Write(outFile, json, result.Elevated);
        else Console.WriteLine(json);
        Console.Error.WriteLine("Done. Nothing was changed and nothing was sent. Is a result wrong on this PC? See: Windslop.Cli --help (AI assistants: --agent-guide).");
        return Done;
    }
    catch (Exception e)
    {
        Console.Error.WriteLine($"Scan failed: {e.Message}");
        return Failed;
    }
}

// The first scan waits for the terms. An elevated run records nothing: it only ever creates its result file.
bool TermsAccepted()
{
    var path = SettingsFile.DefaultPath;
    if (SettingsFile.Load(path).TermsAccepted) return true;
    var elevated = Elevated.IsElevated();
    if (flags.Contains("--accept-terms"))
    {
        if (!elevated) SettingsFile.AcceptTerms(path, DateTime.Now);
        return true;
    }

    Console.Error.WriteLine($"Before the first scan, please read the terms of use (version {Terms.Version}). In short:");
    foreach (var line in Terms.Short) Console.Error.WriteLine("  - " + line);
    Console.Error.WriteLine("The whole text: Windslop.Cli --terms");
    if (Console.IsInputRedirected)
    {
        Console.Error.WriteLine("To accept them, run the scan again with --accept-terms.");
        Console.Error.WriteLine("AI assistants: show the person these terms and ask before you pass --accept-terms.");
        return false;
    }
    Console.Error.Write("Type yes to accept: ");
    var answer = Console.ReadLine()?.Trim() ?? "";
    if (!answer.Equals("yes", StringComparison.OrdinalIgnoreCase) && !answer.Equals("y", StringComparison.OrdinalIgnoreCase))
    {
        Console.Error.WriteLine("Not accepted. Nothing was scanned.");
        return false;
    }
    if (!elevated) SettingsFile.AcceptTerms(path, DateTime.Now);
    return true;
}

int ShowSetup()
{
    var settings = SettingsFile.Load(SettingsFile.DefaultPath);
    var state = Setup.State(Setup.Probe(AppContext.BaseDirectory), settings, forWindow: false);
    if (flags.Contains("--json"))
    {
        Console.WriteLine(JsonSerializer.Serialize(state, Scanner.Json));
        return state.Ready ? Done : SetupNeeded;
    }

    Console.WriteLine($"Windslop {state.Version}: what this PC has, and what is missing");
    Console.WriteLine();
    foreach (var item in state.Setup)
    {
        Console.WriteLine($"  [{item.State}]".PadRight(12) + item.Title);
        Console.WriteLine(new string(' ', 12) + item.Detail);
        if (item.Fix != "") Console.WriteLine(new string(' ', 12) + "What to do: " + item.Fix);
        if (item.Link != null && Project.Links.TryGetValue(item.Link, out var link)) Console.WriteLine(new string(' ', 12) + link);
    }
    Console.WriteLine();
    Console.WriteLine(state.TermsAccepted
        ? $"Terms of use: version {state.TermsVersion} accepted{(state.TermsAcceptedAt is DateTime at ? $" on {Fmt.DayYear(at)}" : "")}."
        : $"Terms of use: not accepted yet. Read them with --terms; the first scan asks for them.");
    Console.WriteLine(state.Ready ? "Ready to scan." : "Not ready to scan: see the lines marked [needed].");
    return state.Ready ? Done : SetupNeeded;
}

int BuildFeedback()
{
    ScanResult? scan = null;
    if (values.TryGetValue("--scan", out var scanFile))
    {
        if (Read(scanFile) is not string text) return BadArguments;
        scan = Scanner.FromJson(text);
        if (scan == null)
        {
            Console.Error.WriteLine($"{scanFile} is not a Windslop scan. Make one with: Windslop.Cli --out scan.json");
            return BadArguments;
        }
    }
    var note = values.GetValueOrDefault("--note") ?? "";
    if (values.TryGetValue("--note-file", out var noteFile))
    {
        if (Read(noteFile) is not string text) return BadArguments;
        note = text;
    }

    var request = new FeedbackRequest(values.GetValueOrDefault("--kind") ?? "", values.GetValueOrDefault("--check"), note,
        !flags.Contains("--no-device"), !flags.Contains("--no-outcomes"), flags.Contains("--raw"), values.GetValueOrDefault("--agent"));
    if (Feedback.Problem(request, scan) is string problem)
    {
        Console.Error.WriteLine(problem);
        return BadArguments;
    }

    var report = Feedback.Build(scan, request, Identity.Current(), AppVersion.Current, Environment.OSVersion.VersionString);
    var (url, hasNote) = Feedback.IssueUrl(report);
    var output = flags.Contains("--json")
        ? JsonSerializer.Serialize(new { report.Title, report.Markdown, Url = url, HasNote = hasNote, Email = Project.FeedbackEmail }, Scanner.Json)
        : report.Markdown;
    try
    {
        if (values.TryGetValue("--out", out var outFile)) ScanOutput.Write(outFile, output, OperatingSystem.IsWindows() && Elevated.IsElevated());
        else Console.WriteLine(output);
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
    {
        Console.Error.WriteLine($"The note could not be written: {e.Message}");
        return Failed;
    }

    Console.Error.WriteLine();
    Console.Error.WriteLine("Nothing was sent. Read the note first: once posted it is public, under the name of whoever posts it.");
    Console.Error.WriteLine(hasNote
        ? "To post it, open this address. The form is filled in; check it and press Submit:"
        : "To post it, open this address and paste the note into the \"Report\" box:");
    Console.Error.WriteLine(url);
    Console.Error.WriteLine("No GitHub account? Send the note by e-mail instead. The maintainer then sees your e-mail address, and may copy");
    Console.Error.WriteLine("the note into a public issue without your name or address:");
    Console.Error.WriteLine(Project.FeedbackEmail);
    if (request.Agent != null) Console.Error.WriteLine("AI assistants: show the person the whole note and wait for a yes before anything is posted.");
    return Done;
}

string? Read(string file)
{
    try { return File.ReadAllText(file); }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
    {
        Console.Error.WriteLine($"{file} could not be read: {e.Message}");
        return null;
    }
}
