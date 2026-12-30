namespace Windslop.Core;

public sealed record PowerEvent(DateTime Time, int Id, int Reason);
public sealed record UncleanShutdown(DateTime Time, long BugcheckCode, int SleepInProgress, bool PowerButtonHeld);
public sealed record Bugcheck(DateTime Time, long Code, string Detail);

public sealed record ShutdownFacts(
    DateTime? LogStart,
    IReadOnlyList<UncleanShutdown> Shutdowns,
    IReadOnlyList<PowerEvent> SleepEvents,
    IReadOnlyList<DateTime> Boots,
    IReadOnlyList<Bugcheck> Bugchecks);

/// <summary>Forced shutdowns (Kernel-Power 41) and what the PC was doing right before each one.</summary>
public static class Shutdowns
{
    const string KernelPower = "Microsoft-Windows-Kernel-Power";

    public static ShutdownFacts Probe()
    {
        var shutdowns = EventLogs.Query("System", EventLogs.Filter([KernelPower], [41]))
            .Select(e => new UncleanShutdown(e.Time, e.GetLong("BugcheckCode"), (int)e.GetLong("SleepInProgress"), e.GetLong("PowerButtonTimestamp") != 0))
            .ToList();
        var sleeps = EventLogs.Query("System", EventLogs.Filter([KernelPower], [42], days: 120))
            .Select(e => new PowerEvent(e.Time, e.Id, (int)e.GetLong("Reason"))).ToList();
        var boots = EventLogs.Query("System", EventLogs.Filter(["Microsoft-Windows-Kernel-General"], [12], days: 150))
            .Select(e => e.Time).ToList();
        var bugchecks = EventLogs.Query("System", EventLogs.Filter(["Microsoft-Windows-WER-SystemErrorReporting"], [1001]))
            .Select(e => ParseBugcheck(e.Time, e.Get("param1"))).Where(b => b != null).Select(b => b!).ToList();
        return new ShutdownFacts(EventLogs.OldestRecord("System"), shutdowns, sleeps, boots, bugchecks);
    }

    public static Bugcheck? ParseBugcheck(DateTime time, string param1)
    {
        var head = param1.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        var code = Ev.ParseLong(head);
        return code == 0 ? null : new Bugcheck(time, code, param1.Trim());
    }

    public static readonly IReadOnlyDictionary<string, string> TriggerLabels = new Dictionary<string, string>
    {
        ["hibernate"] = "Automatic switch from sleep to hibernate",
        ["lid"] = "Sleep by closing the lid or pressing the button",
        ["app"] = "Sleep requested by an app",
        ["idle"] = "Sleep after sitting idle",
        ["battery"] = "Sleep on low battery",
        ["sleep"] = "A sleep transition, trigger not logged",
        ["bluescreen"] = "Blue screen while awake",
        ["awake"] = "While the PC was in use",
    };

    /// <summary>
    /// What was going on before a forced shutdown. Windows records whether a sleep transition was under way;
    /// the last "entering sleep" event of that session says what started it.
    /// </summary>
    public static string Trigger(UncleanShutdown s, ShutdownFacts f)
    {
        if (s.SleepInProgress == 0) return s.BugcheckCode != 0 ? "bluescreen" : "awake";

        var rebootedAt = f.Boots.Where(b => b <= s.Time.AddMinutes(2)).DefaultIfEmpty(s.Time).Max();
        var sessionStart = f.Boots.Where(b => b < rebootedAt.AddSeconds(-1)).DefaultIfEmpty(rebootedAt.AddDays(-30)).Max();
        var lastSleep = f.SleepEvents.Where(e => e.Time > sessionStart && e.Time < rebootedAt).OrderBy(e => e.Time).LastOrDefault();
        if (lastSleep == null) return "sleep";
        return lastSleep.Reason switch { 6 => "hibernate", 0 => "lid", 4 => "app", 7 => "idle", 2 => "battery", _ => "sleep" };
    }

    public static IReadOnlyList<BarPoint> PerMonth(ShutdownFacts f, DateTime now)
    {
        var first = new DateTime(now.Year, now.Month, 1).AddMonths(-5);
        var logStart = f.LogStart ?? first;
        if (logStart > first) first = new DateTime(logStart.Year, logStart.Month, 1);
        var bars = new List<BarPoint>();
        for (var m = first; m <= now; m = m.AddMonths(1))
        {
            var count = f.Shutdowns.Count(s => s.Time.Year == m.Year && s.Time.Month == m.Month);
            var partial = logStart.Year == m.Year && logStart.Month == m.Month && logStart.Day > 1;
            bars.Add(new BarPoint(m.ToString("MMM", System.Globalization.CultureInfo.InvariantCulture), count, partial));
        }
        return bars;
    }

    public static IReadOnlyList<BarPoint> BeforeShutdown(ShutdownFacts f, DateTime now, int days) =>
        f.Shutdowns.Where(s => s.Time >= now.AddDays(-days))
            .GroupBy(s => Trigger(s, f))
            .OrderByDescending(g => g.Count())
            .Select(g => new BarPoint(TriggerLabels[g.Key], g.Count(), Key: g.Key))
            .ToList();

    public static IReadOnlyList<ShutdownRow> Table(ShutdownFacts f, int rows) =>
        f.Shutdowns.OrderByDescending(s => s.Time).Take(rows)
            .Select(s => new ShutdownRow(s.Time, Fmt.Hex(s.BugcheckCode), s.SleepInProgress, s.PowerButtonHeld, TriggerLabels[Trigger(s, f)]))
            .ToList();

    public static CheckResult Check(ShutdownFacts f, DateTime now)
    {
        var total = f.Shutdowns.Count;
        var in30 = f.Shutdowns.Count(s => s.Time >= now.AddDays(-30));
        var in90 = f.Shutdowns.Count(s => s.Time >= now.AddDays(-90));
        var midSleep = f.Shutdowns.Count(s => s.SleepInProgress != 0);
        var held = f.Shutdowns.Count(s => s.PowerButtonHeld);
        var mostlySleep = total > 0 && midSleep * 2 > total;
        var since = f.LogStart is DateTime start ? $" since {Fmt.Day(start)}" : "";

        var severity = in30 >= 3 ? Severity.Critical : in90 >= 1 ? Severity.Warning : Severity.Healthy;
        var raw = new List<string>
        {
            "System log: Kernel-Power 41 (unclean shutdown), Kernel-Power 42 (entering sleep), Kernel-General 12 (boot)",
            $"Kernel-Power 41 total: {total} · last 30 d: {in30} · last 90 d: {in90}",
            $"SleepInProgress != 0 on {midSleep}/{total} · PowerButtonTimestamp != 0 on {held}/{total}",
        };
        if (f.Bugchecks.Count > 0)
            raw.Add("Bugchecks: " + string.Join(" · ", f.Bugchecks.OrderByDescending(b => b.Time).Take(4).Select(b => $"{Fmt.Hex(b.Code)} ({Fmt.Day(b.Time)})")));

        if (total == 0)
        {
            return new CheckResult("shutdowns", "Shutdowns", Severity.Healthy, "No forced shutdowns",
                "Windows shut down cleanly every time in the period the log covers.",
                [$"No unclean shutdowns are recorded{since}."], "High.", "Nothing needed.", raw);
        }

        var evidence = new List<string>
        {
            $"{Fmt.Plural(total, "forced shutdown", "forced shutdowns")}{since}, {in30} in the last 30 days.",
            $"{midSleep} of the {total} happened in the middle of a sleep transition.",
            $"{held} of the {total} recorded the power button being held down.",
        };
        var recent = f.Shutdowns.Where(s => s.Time >= now.AddDays(-60)).ToList();
        var top = recent.GroupBy(s => Trigger(s, f)).OrderByDescending(g => g.Count()).FirstOrDefault();
        if (top != null && recent.Count > 1)
            evidence.Add($"In the last 60 days, {top.Count()} of {recent.Count} came under: {TriggerLabels[top.Key].ToLowerInvariant()}.");
        if (f.Bugchecks.Count > 0)
            evidence.Add($"{Fmt.Plural(f.Bugchecks.Count, "blue screen was", "blue screens were")} recorded, the latest on {Fmt.Day(f.Bugchecks.Max(b => b.Time))}.");

        return new CheckResult(
            "shutdowns",
            mostlySleep ? "Freezes around sleep and hibernate" : "Forced shutdowns",
            severity,
            Fmt.Plural(total, "forced shutdown", "forced shutdowns"),
            mostlySleep
                ? "The PC hangs while going into or coming out of sleep. This usually shows up as a frozen lock screen or a black screen that only the power button clears."
                : "The PC was switched off without a clean shutdown. That happens after a freeze, a crash or a power cut.",
            evidence,
            mostlySleep ? "High that sleep and hibernate are involved. The driver at fault is not confirmed." : "High for the count. The cause is not identified.",
            "Reading the crash dumps can name the driver. That needs an administrator scan and comes in a later step.",
            raw);
    }
}
