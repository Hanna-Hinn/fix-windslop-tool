namespace Windslop.Core;

public sealed record LogGroup(string Log, string Source, int Id, bool Critical, int Count, DateTime Last, string Message);
public sealed record LogInfo(string Name, DateTime? Oldest, long SizeBytes, long MaxBytes);
public sealed record AppFault(string App, int Crashes, int Hangs, DateTime Last);

public sealed record LogFacts(
    int Days,
    IReadOnlyList<LogGroup> Groups,
    IReadOnlyList<LogDay> PerDay,
    IReadOnlyList<LogInfo> Logs,
    IReadOnlyList<DateTime> Cleared,
    IReadOnlyList<AppFault> Apps);

/// <summary>
/// A review of the two main Windows logs: which errors repeat, how many per day, and which programs crash or freeze.
/// Many log errors are harmless, so the check ranks repeat offenders instead of counting everything as a fault.
/// </summary>
public static class Logs
{
    const int Window = 30;
    const int RepeatThreshold = 50;

    /// <summary>Plain-language meaning of errors that show up on most PCs. "source|id", or "source|*" for any id.</summary>
    static readonly Dictionary<string, string> Hints = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Microsoft-Windows-DistributedCOM|10010"] = "A Windows component did not start in time when a program asked for it. Usually harmless.",
        ["Microsoft-Windows-DistributedCOM|10016"] = "A program lacked permission to start a Windows component. Microsoft describes this one as harmless.",
        ["Microsoft-Windows-DistributedCOM|10005"] = "Windows could not start a service that a program asked for.",
        ["Service Control Manager|7000"] = "A service failed to start.",
        ["Service Control Manager|7001"] = "A service failed to start because one it depends on did not.",
        ["Service Control Manager|7009"] = "A service took too long to start.",
        ["Service Control Manager|7011"] = "A service took too long to respond.",
        ["Service Control Manager|7023"] = "A service stopped with an error.",
        ["Service Control Manager|7031"] = "A service stopped unexpectedly and was restarted.",
        ["Service Control Manager|7034"] = "A service stopped unexpectedly.",
        ["Microsoft-Windows-Kernel-Power|41"] = "The PC restarted without shutting down cleanly. Counted under forced shutdowns.",
        ["EventLog|6008"] = "The previous shutdown was unexpected. Counted under forced shutdowns.",
        ["Microsoft-Windows-WindowsUpdateClient|20"] = "An update failed to install. Counted under Windows updates.",
        ["Application Error|1000"] = "A program crashed. Counted under apps that crash.",
        ["Application Hang|1002"] = "A program stopped responding. Counted under apps that crash.",
        [".NET Runtime|1026"] = "A .NET program crashed.",
        ["TPM|*"] = "The security chip (TPM) reported an error. Counted under hardware errors.",
        ["Microsoft-Windows-WHEA-Logger|*"] = "The hardware reported an error. Counted under hardware errors.",
        ["disk|7"] = "A drive reported a bad block.",
        ["disk|51"] = "A drive reported an error while Windows was moving memory to disk.",
        ["Ntfs|55"] = "File system damage was found on a drive.",
        ["volmgr|161"] = "Windows could not save a crash dump.",
        ["Schannel|36871"] = "A secure connection could not be set up.",
        ["Schannel|36874"] = "A secure connection could not be set up.",
        ["Microsoft-Windows-Kernel-Boot|29"] = "Windows could not use fast startup.",
        ["VSS|8193"] = "The backup snapshot service hit an error.",
    };

    public static string Hint(string source, int id) =>
        Hints.TryGetValue($"{source}|{id}", out var hint) || Hints.TryGetValue($"{source}|*", out hint) ? hint : "";

    public static LogFacts Probe(DateTime now)
    {
        var counts = new Dictionary<(string Log, string Source, int Id), (int Count, DateTime Last, bool Critical)>();
        var days = Enumerable.Range(0, Window).Select(i => now.Date.AddDays(i - Window + 1)).ToList();
        var perDay = days.ToDictionary(d => d, _ => (System: 0, Application: 0));
        var logs = new List<LogInfo>();

        foreach (var log in new[] { "System", "Application" })
        {
            var xpath = $"*[System[(Level=1 or Level=2) and TimeCreated[timediff(@SystemTime) <= {(long)Window * 86_400_000L}]]]";
            EventLogs.Scan(log, xpath, 50_000, (source, id, level, time) =>
            {
                var key = (log, source, id);
                var seen = counts.TryGetValue(key, out var c) ? c : (Count: 0, Last: time, Critical: false);
                counts[key] = (seen.Count + 1, seen.Last > time ? seen.Last : time, seen.Critical || level == 1);
                if (perDay.TryGetValue(time.Date, out var day))
                    perDay[time.Date] = log == "System" ? (day.System + 1, day.Application) : (day.System, day.Application + 1);
            });
            var size = EventLogs.Size(log);
            logs.Add(new LogInfo(log, EventLogs.OldestRecord(log), size?.SizeBytes ?? 0, size?.MaxBytes ?? 0));
        }

        // Formatting an event's text is slow, so it is done only for the errors that end up on screen.
        var groups = counts.OrderByDescending(c => c.Value.Count).ThenByDescending(c => c.Value.Last)
            .Select((c, i) => new LogGroup(c.Key.Log, c.Key.Source, c.Key.Id, c.Value.Critical, c.Value.Count, c.Value.Last,
                i < 12 ? EventLogs.Message(c.Key.Log, c.Key.Source, c.Key.Id) : "")).ToList();

        // Eventlog 104: somebody cleared a log.
        var cleared = EventLogs.Query("System", EventLogs.Filter(["Microsoft-Windows-Eventlog"], [104])).Select(e => e.Time).ToList();

        var crashes = EventLogs.Query("Application", EventLogs.Filter(["Application Error"], [1000], days: Window));
        var hangs = EventLogs.Query("Application", EventLogs.Filter(["Application Hang"], [1002], days: Window));
        static string App(Ev e) => e.Values.Count > 0 && e.Values[0].Trim() != "" ? e.Values[0].Trim() : "Unknown program";
        var apps = crashes.Select(e => (App: App(e), Crash: 1, Hang: 0, e.Time)).Concat(hangs.Select(e => (App: App(e), Crash: 0, Hang: 1, e.Time)))
            .GroupBy(x => x.App, StringComparer.OrdinalIgnoreCase)
            .Select(g => new AppFault(g.Key, g.Sum(x => x.Crash), g.Sum(x => x.Hang), g.Max(x => x.Time)))
            .OrderByDescending(a => a.Crashes + a.Hangs).ThenByDescending(a => a.Last).ToList();

        return new LogFacts(Window, groups, days.Select(d => new LogDay(d, perDay[d].System, perDay[d].Application)).ToList(), logs, cleared, apps);
    }

    public static LogsGraph Graph(LogFacts f) => new(f.Days, f.PerDay,
        f.Groups.Take(12).Select(g => new LogGroupRow(g.Log, g.Source, g.Id, g.Critical, g.Count, g.Last, Hint(g.Source, g.Id), g.Message)).ToList(),
        f.Apps.Take(8).Select(a => new AppFaultRow(a.App, a.Crashes, a.Hangs, a.Last)).ToList());

    /// <summary>A short name for a log source: "Microsoft-Windows-DistributedCOM" reads better as "DistributedCOM".</summary>
    public static string ShortSource(string source) =>
        source.StartsWith("Microsoft-Windows-", StringComparison.OrdinalIgnoreCase) ? source["Microsoft-Windows-".Length..] : source;

    public static CheckResult Check(LogFacts f, DateTime now)
    {
        var total = f.Groups.Sum(g => g.Count);
        var system = f.Groups.Where(g => g.Log == "System").Sum(g => g.Count);
        var repeats = f.Groups.Where(g => g.Count >= RepeatThreshold).ToList();
        var recentlyCleared = f.Cleared.Where(t => t >= now.AddDays(-f.Days)).ToList();
        var readable = f.Logs.Any(l => l.Oldest != null);

        var raw = new List<string>();
        raw.AddRange(f.Logs.Select(l => $"{l.Name}: oldest record {(l.Oldest is DateTime o ? Fmt.Stamp(o) : "n/a")} · {Fmt.Num(l.SizeBytes / 1048576d, 1)} MB of {Fmt.Num(l.MaxBytes / 1048576d, 1)} MB"));
        raw.Add($"Level 1-2 events ({f.Days} d): System {system} · Application {total - system} · distinct sources/ids: {f.Groups.Count}");
        raw.AddRange(f.Groups.Take(8).Select(g => $"{g.Log}: {g.Source} {g.Id} x{g.Count} · last {Fmt.Stamp(g.Last)}"));
        if (f.Cleared.Count > 0) raw.Add("Eventlog 104 (log cleared): " + string.Join(", ", f.Cleared.Take(3).Select(Fmt.Stamp)));

        if (!readable)
            return new CheckResult("logs", "Windows logs", Severity.NotChecked, "Could not be read", "The Windows logs could not be read.",
                [], "Not applicable: nothing was measured.", "Scan again.", raw);

        var evidence = new List<string>
        {
            total == 0 ? $"No errors in the System or Application log in {f.Days} days."
                : $"{Fmt.Plural(total, "error", "errors")} in {f.Days} days: {Fmt.Num(system)} in the System log and {Fmt.Num(total - system)} in the Application log.",
        };
        foreach (var g in f.Groups.Take(3).Where(g => g.Count >= 5))
            evidence.Add($"{ShortSource(g.Source)} logged the same error {Fmt.Plural(g.Count, "time", "times")}, last on {Fmt.Day(g.Last)}.");
        foreach (var l in f.Logs.Where(l => l.Oldest != null && l.MaxBytes > 0 && l.SizeBytes >= l.MaxBytes * 0.95))
            evidence.Add($"The {l.Name} log is full and only reaches back to {Fmt.DayYear(l.Oldest!.Value)}; older events have been overwritten.");
        if (recentlyCleared.Count > 0)
            evidence.Add($"A log was cleared on {Fmt.Day(recentlyCleared.Max())}. If you did not do that, it is worth asking who did.");

        var severity = repeats.Count > 0 || recentlyCleared.Count > 0 ? Severity.Warning : Severity.Healthy;
        return new CheckResult("logs",
            repeats.Count > 0 ? "The same errors keep repeating" : recentlyCleared.Count > 0 ? "A Windows log was cleared" : "Windows logs",
            severity, total == 0 ? "No errors" : $"{Fmt.Plural(total, "error", "errors")} in {f.Days} days",
            repeats.Count > 0
                ? $"{Fmt.Plural(repeats.Count, "source keeps", "sources keep")} logging the same error over and over. That points at something that fails every time it runs."
                : recentlyCleared.Count > 0 ? "A Windows log was wiped recently, which removes the history this scan relies on."
                : "The Windows logs show the ordinary background level of errors.",
            evidence, "Medium. A repeated error marks a part that keeps failing, but many log errors have no visible effect.",
            repeats.Count > 0 ? "The Logs section below lists them with what each one means." : "Nothing needed.", raw);
    }

    public static CheckResult CheckApps(LogFacts f)
    {
        var crashes = f.Apps.Sum(a => a.Crashes);
        var hangs = f.Apps.Sum(a => a.Hangs);
        var worst = f.Apps.FirstOrDefault();
        var severity = (worst != null && worst.Crashes + worst.Hangs >= 5) || crashes + hangs >= 15 ? Severity.Warning : Severity.Healthy;

        var evidence = f.Apps.Take(5).Select(a =>
            $"{a.App}: " + string.Join(" and ", new[] { a.Crashes > 0 ? Fmt.Plural(a.Crashes, "crash", "crashes") : "", a.Hangs > 0 ? Fmt.Plural(a.Hangs, "freeze", "freezes") : "" }.Where(x => x != ""))
            + $", last on {Fmt.Day(a.Last)}.").ToList();
        if (evidence.Count == 0) evidence.Add($"No program crashed or froze in {f.Days} days.");

        var raw = new List<string> { $"Application Error 1000 ({f.Days} d): {crashes} · Application Hang 1002: {hangs} · programs: {f.Apps.Count}" };
        raw.AddRange(f.Apps.Take(8).Select(a => $"{a.App}: 1000 x{a.Crashes} · 1002 x{a.Hangs} · last {Fmt.Stamp(a.Last)}"));

        return new CheckResult("crashes", severity == Severity.Healthy ? "Apps that crash or freeze" : "Apps keep crashing", severity,
            crashes + hangs == 0 ? "None" : $"{Fmt.Plural(crashes, "crash", "crashes")}, {Fmt.Plural(hangs, "freeze", "freezes")}",
            severity == Severity.Healthy ? "Programs on this PC are not crashing or freezing more than is normal."
                : "Some programs crash or freeze again and again. That usually means a broken install, a bad update or a driver problem.",
            evidence, "High for the counts. The cause of each crash is not analysed yet.",
            severity == Severity.Healthy ? "Nothing needed." : "Updating or reinstalling the program at the top of the list is the usual first step.", raw);
    }
}
