using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Windslop.Core;

/// <summary>The version people quote in a bug report: the release number plus a short commit id.</summary>
public static class AppVersion
{
    public static string Current { get; } = Short(typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    public static string Short(string? informational)
    {
        if (string.IsNullOrWhiteSpace(informational)) return "unknown";
        var plus = informational.IndexOf('+');
        if (plus < 0) return informational;
        var commit = informational[(plus + 1)..];
        return informational[..plus] + "+" + (commit.Length > 7 ? commit[..7] : commit);
    }
}

public static class ScanOutput
{
    /// <summary>
    /// Writes the scan result to a file. The administrator scan is started by a standard-user process that chooses the
    /// path, so an elevated run only ever creates a new file: it never replaces one that is already there.
    /// </summary>
    public static void Write(string path, string json, bool elevated)
    {
        using var stream = new FileStream(path, elevated ? FileMode.CreateNew : FileMode.Create, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(json);
    }
}

public static class CrashLog
{
    /// <summary>
    /// Writes an unexpected error to a text file on this PC and returns its path, or "" when the file could not be
    /// written. Nothing is sent anywhere: the person decides whether to attach the file to a bug report.
    /// </summary>
    public static string Write(Exception error, string folder, string version, DateTime now)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, $"crash-{now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.txt");
            File.WriteAllText(file, string.Join(Environment.NewLine,
                $"Windslop {version}",
                $"Time: {now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}",
                $"Windows: {Environment.OSVersion.Version} ({RuntimeInformation.OSArchitecture})",
                $".NET: {Environment.Version}",
                "",
                error.ToString(),
                ""));
            return file;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return "";
        }
    }
}

/// <summary>Where the project lives. The app only ever opens addresses listed here, and only when the person asks.</summary>
public static class Project
{
    public const string Url = "https://github.com/Hanna-Hinn/fix-windslop-tool";

    /// <summary>
    /// Where a feedback note goes by e-mail, for people without a GitHub account. The app only ever opens a new message
    /// to it, and never prints it: not in the window, the command line, the note or the documents.
    /// </summary>
    public const string FeedbackEmail = "hanna.hinn30+windslop+tool@gmail.com";

    /// <summary>Pages the app may open in the person's own browser, by name. The page never supplies an address itself.</summary>
    public static readonly IReadOnlyDictionary<string, string> Links = new Dictionary<string, string>
    {
        ["project"] = Url,
        ["terms"] = Url + "/blob/main/TERMS.md",
        ["conduct"] = Url + "/blob/main/CODE_OF_CONDUCT.md",
        ["guide"] = Url + "/blob/main/docs/USING.md",
        ["issues"] = Url + "/issues",
        ["releases"] = Url + "/releases/latest",
        ["webview2"] = "https://developer.microsoft.com/microsoft-edge/webview2/",
    };
}

/// <summary>Texts that travel inside the program, so they are there without the repository: the terms and the guide for AI assistants.</summary>
public static class Docs
{
    public static string Terms => Read("TERMS.md");
    public static string AgentGuide => Read("AGENTS.md");

    static string Read(string name)
    {
        using var stream = typeof(Docs).Assembly.GetManifestResourceStream("Windslop." + name);
        if (stream == null) return "";
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }
}

/// <summary>
/// The terms of use a person accepts before the first scan. Raising Version makes every copy of the app ask again,
/// so it changes only when TERMS.md changes in a way that matters to the person.
/// </summary>
public static class Terms
{
    public const string Version = "2";

    /// <summary>The few sentences shown where the whole text does not fit, such as a command window.</summary>
    public static readonly IReadOnlyList<string> Short =
    [
        "The scan only reads. It changes nothing on this PC.",
        "Nothing about this PC is sent anywhere. Feedback is text that you read and then post or e-mail yourself.",
        "The app window goes online for one thing: to look for a new version of Windslop on GitHub, when you ask it to or after you switched that on.",
        "This is early software. A result can be wrong, and its advice is information, not professional service: you decide what to do with it.",
        "It comes with no warranty (MIT License).",
        "Run it only on a PC that is yours or that you are allowed to examine, and follow the Code of Conduct when you take part in the project.",
    ];
}

/// <summary>The little the app remembers between runs. It stays on this PC.</summary>
public sealed record Settings(string? TermsVersion = null, DateTime? TermsAcceptedAt = null, bool? AutoUpdateCheck = null, DateTime? LastUpdateCheck = null)
{
    public bool TermsAccepted => TermsVersion == Terms.Version;
}

public static class SettingsFile
{
    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Windslop", "settings.json");

    /// <summary>A missing or unreadable file is the same as a first run: nothing is accepted yet.</summary>
    public static Settings Load(string path)
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Json) ?? new Settings(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException) { return new Settings(); }
    }

    public static bool Save(string path, Settings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(settings, Json), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    public static Settings AcceptTerms(string path, DateTime now)
    {
        var settings = Load(path) with { TermsVersion = Terms.Version, TermsAcceptedAt = now };
        Save(path, settings);
        return settings;
    }

    /// <summary>The person's answer to "look for a new version when Windslop starts". Until they answer, nothing is checked.</summary>
    public static Settings SetAutoUpdate(string path, bool on)
    {
        var settings = Load(path) with { AutoUpdateCheck = on };
        Save(path, settings);
        return settings;
    }

    public static Settings UpdateChecked(string path, DateTime now)
    {
        var settings = Load(path) with { LastUpdateCheck = now };
        Save(path, settings);
        return settings;
    }
}
