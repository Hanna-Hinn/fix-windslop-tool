using Microsoft.Win32;

namespace Windslop.Core;

public sealed record GpuAdapter(string Name, string DeviceId, bool Present, string DriverVersion,
    DateTime? DriverInstalled, DateTime? LastArrival, DateTime? LastRemoval);

public sealed record AppCrash(DateTime Time, string App, string Module);
public sealed record PowerChange(DateTime Time, bool AcOnline);

public sealed record GraphicsFacts(
    IReadOnlyList<GpuAdapter> Adapters,
    IReadOnlyList<DateTime> CompositorExits,
    IReadOnlyList<AppCrash> LockScreenCrashes,
    IReadOnlyList<DateTime> DriverTimeouts,
    IReadOnlyList<Bugcheck> Bugchecks,
    DateTime BootTime,
    bool OnBattery,
    IReadOnlyList<PowerChange> PowerChanges);

/// <summary>Graphics cards Windows knows about, whether each is connected now, and graphics crashes in the logs.</summary>
public static class Graphics
{
    const string DisplayClass = "{4d36e968-e325-11ce-bfc1-08002be10318}";
    static readonly Guid DeviceFmt = new("83da6326-97a6-4088-9453-a1923f573b29");
    public static readonly long[] GraphicsBugchecks = [0x113, 0x116, 0x117, 0x119, 0x141, 0x10E];

    public static GraphicsFacts Probe(IReadOnlyList<Bugcheck> allBugchecks)
    {
        var exits = EventLogs.Query("Application", EventLogs.Filter(["Dwminit"], [], days: 120)).Select(e => e.Time).ToList();
        var lockCrashes = EventLogs.Query("Application", EventLogs.Filter(["Application Error"], [1000], days: 120))
            .Where(e => e.Get("AppName") is var app && (app.Equals("LogonUI.exe", StringComparison.OrdinalIgnoreCase) || app.Equals("LockApp.exe", StringComparison.OrdinalIgnoreCase)))
            .Select(e => new AppCrash(e.Time, e.Get("AppName"), e.Get("ModuleName"))).ToList();
        var timeouts = EventLogs.Query("System", EventLogs.Filter(["Display"], [4101], days: 120)).Select(e => e.Time).ToList();
        var bugchecks = allBugchecks.Where(b => GraphicsBugchecks.Contains(b.Code)).ToList();

        Native.GetSystemPowerStatus(out var power);
        var boot = DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64);
        var powerChanges = EventLogs.Query("System", EventLogs.Filter(["Microsoft-Windows-Kernel-Power"], [105], days: 7))
            .Select(e => new PowerChange(e.Time, e.Get("AcOnline").Equals("true", StringComparison.OrdinalIgnoreCase))).ToList();
        return new GraphicsFacts(Adapters(), exits, lockCrashes, timeouts, bugchecks, boot, power.AcLineStatus == 0, powerChanges);
    }

    static List<GpuAdapter> Adapters()
    {
        var list = new List<GpuAdapter>();
        try
        {
            using var pci = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\PCI");
            if (pci == null) return list;
            foreach (var hw in pci.GetSubKeyNames())
            {
                using var hwKey = pci.OpenSubKey(hw);
                if (hwKey == null) continue;
                foreach (var inst in hwKey.GetSubKeyNames())
                {
                    using var key = hwKey.OpenSubKey(inst);
                    if (key == null || !DisplayClass.Equals(key.GetValue("ClassGUID") as string, StringComparison.OrdinalIgnoreCase)) continue;
                    var id = $@"PCI\{hw}\{inst}";
                    var name = Tail(key.GetValue("FriendlyName") as string) ?? Tail(key.GetValue("DeviceDesc") as string) ?? hw;
                    var present = Native.CM_Locate_DevNodeW(out _, id, 0) == 0;
                    DateTime? installed = null, arrival = null, removal = null;
                    if (Native.CM_Locate_DevNodeW(out var node, id, Native.LocatePhantom) == 0)
                    {
                        installed = DateProp(node, 100);
                        arrival = DateProp(node, 102);
                        removal = DateProp(node, 103);
                    }
                    list.Add(new GpuAdapter(name, id, present, DriverVersion(key.GetValue("Driver") as string), installed, arrival, removal));
                }
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return list;
    }

    static string? Tail(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var i = value.LastIndexOf(';');
        return (i >= 0 ? value[(i + 1)..] : value).Trim();
    }

    static string DriverVersion(string? driverKey)
    {
        if (string.IsNullOrEmpty(driverKey)) return "";
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Class\{driverKey}");
            return key?.GetValue("DriverVersion") as string ?? "";
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException) { return ""; }
    }

    static DateTime? DateProp(uint node, uint pid)
    {
        var key = new Native.DevPropKey { FmtId = DeviceFmt, Pid = pid };
        var buffer = new byte[8];
        uint size = 8;
        if (Native.CM_Get_DevNode_PropertyW(node, ref key, out _, buffer, ref size, 0) != 0 || size != 8) return null;
        var ticks = BitConverter.ToInt64(buffer, 0);
        try { return ticks > 0 ? DateTime.FromFileTime(ticks) : null; }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    public static TimelineGraph Timeline(GraphicsFacts f, DateTime now, DateTime? logStart)
    {
        var from = now.AddDays(-120);
        if (logStart is DateTime start && start > from) from = start;
        var events = new List<TimelineEvent>();
        events.AddRange(f.Bugchecks.Where(b => b.Time >= from).Select(b => new TimelineEvent(b.Time, null, "crash", $"Blue screen in the graphics system ({Fmt.Hex(b.Code)})")));
        events.AddRange(f.LockScreenCrashes.Where(c => c.Time >= from).Select(c => new TimelineEvent(c.Time, null, "crash", $"Lock screen crashed inside {c.Module}")));
        var exits = f.CompositorExits.Where(t => t >= from).OrderBy(t => t).ToList();
        if (exits.Count > 0)
            events.Add(new TimelineEvent(exits[0], exits[^1], "range", $"The desktop compositor crashed {Fmt.Plural(exits.Count, "time", "times")}, last on {Fmt.Day(exits[^1])}"));
        var timeouts = f.DriverTimeouts.Where(t => t >= from).OrderBy(t => t).ToList();
        if (timeouts.Count > 0)
            events.Add(new TimelineEvent(timeouts[0], timeouts[^1], "range", $"The graphics driver stopped responding {Fmt.Plural(timeouts.Count, "time", "times")}"));
        foreach (var a in f.Adapters.Where(a => a.DriverInstalled is DateTime d && d >= from))
            events.Add(new TimelineEvent(a.DriverInstalled!.Value, null, "info", $"{a.Name} driver installed ({a.DriverVersion})"));
        return new TimelineGraph(from, now, events.OrderBy(e => e.Date).ToList());
    }

    /// <param name="switchedOff">The switching check is already reporting a card that was switched off on battery and has not returned on the charger.</param>
    public static CheckResult Check(GraphicsFacts f, DateTime now, bool switchedOff = false)
    {
        var present = f.Adapters.Where(a => a.Present).ToList();
        // A card that arrived at this startup and is gone again dropped out while Windows was running.
        var gone = f.Adapters.Where(a => !a.Present && a.LastArrival is DateTime arrived && arrived >= f.BootTime.AddMinutes(-2)).ToList();
        // Hybrid laptops power the second card down on battery and bring it back on the charger. That is by design.
        // What matters is the power source when the card went away: the last switch logged before the removal.
        // The clock time between the two says nothing, because the PC may have slept in between.
        bool RemovedOnBattery(DateTime? removed) => removed is DateTime r &&
            (f.PowerChanges.Where(c => c.Time <= r).OrderBy(c => c.Time).LastOrDefault() is { } last ? !last.AcOnline : f.OnBattery);
        bool AfterPlug(DateTime? arrived) => arrived is DateTime a && f.PowerChanges.Any(c => c.AcOnline && a >= c.Time.AddSeconds(-5) && a <= c.Time.AddMinutes(2));
        // On the charger such a card should be back. When it is not, the switching check reports that; here it is not a second fault.
        var offOnBattery = gone.Where(a => (f.OnBattery || switchedOff) && present.Count > 0 && RemovedOnBattery(a.LastRemoval)).ToList();
        var backOnCharger = present.Where(a => a.LastArrival is DateTime la && la > f.BootTime.AddMinutes(2) && AfterPlug(a.LastArrival)).ToList();
        gone = gone.Except(offOnBattery).ToList();
        var basicOnly = present.Count > 0 && present.All(a => a.Name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase));
        var bug30 = f.Bugchecks.Count(b => b.Time >= now.AddDays(-30));
        var bug90 = f.Bugchecks.Count(b => b.Time >= now.AddDays(-90));
        var crashes30 = f.CompositorExits.Count(t => t >= now.AddDays(-30)) + f.LockScreenCrashes.Count(c => c.Time >= now.AddDays(-30)) + f.DriverTimeouts.Count(t => t >= now.AddDays(-30));
        var anyTrouble90 = bug90 > 0 || f.CompositorExits.Any(t => t >= now.AddDays(-90)) || f.LockScreenCrashes.Any(c => c.Time >= now.AddDays(-90)) || f.DriverTimeouts.Any(t => t >= now.AddDays(-90));

        var severity =
            bug30 > 0 || basicOnly || (gone.Count > 0 && anyTrouble90) ? Severity.Critical :
            gone.Count > 0 || crashes30 >= 3 || bug90 > 0 ? Severity.Warning :
            Severity.Healthy;

        var evidence = new List<string>();
        foreach (var a in offOnBattery)
            evidence.Add(f.OnBattery
                ? $"{a.Name} is switched off right now because the PC is on battery. This laptop powers it down to save energy and brings it back on the charger."
                : $"{a.Name} was switched off on battery and has not come back since the charger was plugged in. The check \"{GpuSwitching.StuckTitle}\" has the details.");
        foreach (var a in backOnCharger)
            evidence.Add($"{a.Name} is switched off on battery and came back when the charger was plugged in at {a.LastArrival:HH:mm}. Apps that were using it can stumble at that moment.");
        if (f.Bugchecks.Count > 0)
            evidence.Add($"{Fmt.Plural(f.Bugchecks.Count, "blue screen", "blue screens")} in the graphics system, the latest on {Fmt.Day(f.Bugchecks.Max(b => b.Time))}.");
        foreach (var c in f.LockScreenCrashes.OrderByDescending(c => c.Time).Take(1))
            evidence.Add($"The lock screen crashed on {Fmt.Day(c.Time)} inside {c.Module}" + (f.LockScreenCrashes.Count > 1 ? $" ({f.LockScreenCrashes.Count} such crashes in 120 days)." : "."));
        if (f.CompositorExits.Count > 0)
            evidence.Add($"The desktop compositor crashed {Fmt.Plural(f.CompositorExits.Count, "time", "times")} in 120 days, last on {Fmt.Day(f.CompositorExits.Max())}.");
        if (f.DriverTimeouts.Count > 0)
            evidence.Add($"The graphics driver stopped responding and was reset {Fmt.Plural(f.DriverTimeouts.Count, "time", "times")} in 120 days.");
        foreach (var a in present.Where(a => a.DriverVersion != ""))
            evidence.Add($"{a.Name}: driver {a.DriverVersion}" + (a.DriverInstalled is DateTime d ? $", installed {Fmt.DayYear(d)}." : "."));
        if (basicOnly) evidence.Add("Windows is using its basic fallback display driver, so the real graphics driver is not loaded.");
        if (evidence.Count == 0) evidence.Add("No graphics crashes are recorded in the last 120 days.");

        var raw = f.Adapters.Select(a =>
            $"{a.DeviceId} · {(a.Present ? "present" : "NOT present")} · driver {(a.DriverVersion == "" ? "?" : a.DriverVersion)}" +
            (a.LastArrival is DateTime la ? $" · arrived {Fmt.Stamp(la)}" : "") + (a.LastRemoval is DateTime lr ? $" · removed {Fmt.Stamp(lr)}" : "")).ToList();
        raw.Add($"Boot {Fmt.Stamp(f.BootTime)} · power source: {(f.OnBattery ? "battery" : "AC")}");
        raw.Add($"Dwminit exits (120 d): {f.CompositorExits.Count} · LogonUI/LockApp crashes: {f.LockScreenCrashes.Count} · Display 4101: {f.DriverTimeouts.Count}");
        foreach (var b in f.Bugchecks.OrderByDescending(b => b.Time).Take(3)) raw.Add($"Bugcheck {b.Detail} · {Fmt.Stamp(b.Time)}");
        foreach (var c in f.LockScreenCrashes.OrderByDescending(c => c.Time).Take(2)) raw.Add($"{c.App} faulting module {c.Module} · {Fmt.Stamp(c.Time)}");

        if (gone.Count > 0)
        {
            var g = gone[0];
            var lasted = g.LastRemoval is DateTime removed && g.LastArrival is DateTime arrived && removed > arrived
                ? $" was connected at {Fmt.Stamp(arrived)} and went away at {Fmt.Stamp(removed)}" : " was connected at this startup and is gone again";
            var seen = present.Count > 0 ? string.Join(" and ", present.Select(a => a.Name)) : "no graphics card";
            return new CheckResult("graphics", "Graphics card not detected", severity, "Missing right now",
                $"Windows currently sees only {seen}. {g.Name}{lasted}.",
                evidence, "Seen live. The cause is not confirmed.",
                "An administrator scan can read the vendor's graphics mode and the card's own status.", raw);
        }

        if (severity == Severity.Healthy)
            return new CheckResult("graphics", "Graphics", severity, "No problems logged",
                "The graphics card is connected and no graphics crashes are recorded.", evidence, "High.", "Nothing needed.", raw);

        return new CheckResult("graphics", "Graphics driver trouble", severity,
            bug30 > 0 ? $"{Fmt.Plural(bug30, "blue screen", "blue screens")} in 30 days" : $"{Fmt.Plural(crashes30, "crash", "crashes")} in 30 days",
            basicOnly ? "The proper graphics driver is not loaded, so everything is drawn the slow way."
                      : "Parts of Windows that draw the screen have been crashing. That can look like a frozen lock screen, a black screen or flicker.",
            evidence, "High that the graphics system is involved. Whether the driver or the hardware is at fault is not confirmed.",
            "Reading the crash dumps can narrow it down. That needs an administrator scan and comes in a later step.", raw);
    }
}
