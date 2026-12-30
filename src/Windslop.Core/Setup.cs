using System.Diagnostics.Eventing.Reader;

namespace Windslop.Core;

/// <summary>
/// One thing Windslop needs or uses. State is "ok", "needed" (the app window cannot work without it) or "limited"
/// (everything runs, but some checks will say "Not checked"). Link is a name from Project.Links, never an address.
/// </summary>
public sealed record SetupItem(string Id, string Title, string State, string Detail, string Fix = "", string? Link = null);

public sealed record SetupFacts(
    bool Windows,
    int WindowsBuild,
    string? WebView2,
    bool HelperPresent,
    bool SystemLogReadable,
    bool ApplicationLogReadable,
    bool PowerCfgPresent,
    bool Elevated);

/// <summary>What the app sends its window at start, and what "Windslop.Cli --setup --json" prints: one shape for both.</summary>
public sealed record AppState(
    string Version,
    string TermsVersion,
    bool TermsAccepted,
    DateTime? TermsAcceptedAt,
    bool Ready,
    IReadOnlyList<SetupItem> Setup,
    IReadOnlyList<FeedbackKind> Kinds,
    UpdateSettings? Updates = null);

/// <summary>Looks at what Windslop needs before the first scan. Like the scan, it only reads.</summary>
public static class Setup
{
    const string WebView2Client = @"Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";

    public static SetupFacts Probe(string appFolder)
    {
        var windows = OperatingSystem.IsWindows();
        return new SetupFacts(
            windows,
            Environment.OSVersion.Version.Build,
            windows ? WebView2Version() : null,
            File.Exists(Path.Combine(appFolder, "Windslop.Cli.exe")),
            windows && LogReadable("System"),
            windows && LogReadable("Application"),
            windows && File.Exists(Path.Combine(Environment.SystemDirectory, "powercfg.exe")),
            windows && Elevated.IsElevated());
    }

    /// <summary>The version of Microsoft's WebView2 Runtime, as its installer records it, or null when it is not installed.</summary>
    static string? WebView2Version()
    {
        foreach (var (path, currentUser) in new[] { (@"SOFTWARE\WOW6432Node\" + WebView2Client, false), (@"SOFTWARE\" + WebView2Client, false), (@"SOFTWARE\" + WebView2Client, true) })
        {
            var version = Reg.Text(path, "pv", currentUser);
            if (!string.IsNullOrWhiteSpace(version) && version != "0.0.0.0") return version;
        }
        return null;
    }

    static bool LogReadable(string log)
    {
        try
        {
            using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName) { ReverseDirection = true });
            using var record = reader.ReadEvent();
            return true;
        }
        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException or PlatformNotSupportedException) { return false; }
    }

    public static IReadOnlyList<SetupItem> Check(SetupFacts f)
    {
        var items = new List<SetupItem>();

        // Windows 10 and 11 both report major version 10; what tells them apart is the build number.
        var supported = f.Windows && f.WindowsBuild >= 10240;
        items.Add(supported
            ? new SetupItem("windows", "Windows 10 or 11", "ok", $"This PC runs Windows {(f.WindowsBuild >= 22000 ? "11" : "10")} (build {f.WindowsBuild}).")
            : new SetupItem("windows", "Windows 10 or 11", "needed", f.Windows ? $"This PC runs an older Windows (build {f.WindowsBuild})." : "This is not a Windows PC.",
                "Windslop reads Windows logs and settings, so it needs Windows 10 or 11."));

        items.Add(f.WebView2 != null
            ? new SetupItem("webview2", "Microsoft Edge WebView2 Runtime", "ok", $"Installed (version {f.WebView2}). The app window is drawn with it.")
            : new SetupItem("webview2", "Microsoft Edge WebView2 Runtime", "needed", "Not installed. The app window is drawn with it. Windows 11 includes it; on Windows 10 it is a free download from Microsoft.",
                "Install it from Microsoft, then start Windslop again. The command-line scan (Windslop.Cli.exe) works without it.", "webview2"));

        items.Add(f.HelperPresent
            ? new SetupItem("helper", "Scan helper", "ok", "Windslop.Cli.exe is in the app folder. \"Scan as administrator\" starts it.")
            : new SetupItem("helper", "Scan helper", "limited", "Windslop.Cli.exe is missing from the app folder, so \"Scan as administrator\" is not available.",
                "Run the setup program again, or unzip the whole download again into one folder."));

        var logs = (f.SystemLogReadable, f.ApplicationLogReadable) switch
        {
            (true, true) => null,
            (false, false) => "The System and Application logs",
            (false, true) => "The System log",
            _ => "The Application log",
        };
        items.Add(logs == null
            ? new SetupItem("logs", "Windows event logs", "ok", "The System and Application logs can be read. Most checks get their facts from them.")
            : new SetupItem("logs", "Windows event logs", "limited", $"{logs} could not be read. Checks that depend on them will say \"Not checked\".",
                "\"Scan as administrator\" can usually read them. If the Windows Event Log service is switched off, the logs do not exist."));

        items.Add(f.PowerCfgPresent
            ? new SetupItem("powercfg", "Windows battery report", "ok", "powercfg is available. The battery check uses its report.")
            : new SetupItem("powercfg", "Windows battery report", "limited", "powercfg was not found, so the battery check will say \"Not checked\"."));

        items.Add(new SetupItem("rights", "Rights", "ok", f.Elevated
            ? "Running as administrator: every check can run."
            : "Running as a standard user. That is enough for most checks; \"Scan as administrator\" adds temperatures, drive wear and a few more."));
        return items;
    }

    /// <summary>The scan can run when nothing is "needed". The app window itself is not asked about: if it shows, it works.</summary>
    public static bool Ready(IReadOnlyList<SetupItem> items, bool forWindow) =>
        items.All(i => i.State != "needed" || (!forWindow && i.Id == "webview2"));

    public static AppState State(SetupFacts facts, Settings settings, bool forWindow)
    {
        var items = Check(facts);
        return new AppState(AppVersion.Current, Terms.Version, settings.TermsAccepted, settings.TermsAccepted ? settings.TermsAcceptedAt : null, Ready(items, forWindow), items, Feedback.Kinds);
    }
}
