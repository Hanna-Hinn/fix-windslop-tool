using System.Globalization;
using System.Management;

namespace Windslop.Core;

public sealed record DeviceProblem(string Name, string Class, int Code);
public sealed record DegradedDevice(string Name, int Count);
public sealed record MemoryModule(string Slot, long Bytes, int RatedMhz, int RunningMhz, string Maker);
public sealed record DriveDetail(string Name, string Media, string Bus, long Bytes, string Health);
public sealed record DisplayMode(string Adapter, int Width, int Height, int Hz);
public sealed record NetworkLink(string Name, double Mbps);

public sealed record DeviceFacts(
    IReadOnlyList<DeviceProblem> Problems,
    IReadOnlyList<DegradedDevice> Degraded,
    int DeviceCount,
    IReadOnlyList<MemoryModule> Memory,
    int MemorySlots,
    int Cores,
    int Threads,
    DateTime? BiosDate,
    DateTime? Installed,
    DateTime? LastStart,
    IReadOnlyList<DriveDetail> Drives,
    IReadOnlyList<DisplayMode> Displays,
    IReadOnlyList<NetworkLink> Links);

/// <summary>Every device Windows knows about: which ones are failing, and an inventory of the main parts.</summary>
public static class Devices
{
    /// <summary>Device Manager problem codes, in plain words. Code 22 means the user switched the device off.</summary>
    static readonly Dictionary<int, string> Codes = new()
    {
        [1] = "is not set up correctly",
        [3] = "has a damaged driver",
        [10] = "cannot start",
        [12] = "cannot get the resources it needs",
        [14] = "needs a restart to work",
        [18] = "needs its driver reinstalled",
        [19] = "has a damaged settings entry",
        [24] = "is missing or not working",
        [28] = "has no driver installed",
        [31] = "is not working properly",
        [32] = "has its driver switched off",
        [37] = "has a driver that failed to start",
        [39] = "has a missing or damaged driver",
        [43] = "stopped after reporting a problem",
        [48] = "has a driver that Windows blocked",
        [52] = "has a driver that is not signed",
    };

    public static string Explain(int code) => Codes.TryGetValue(code, out var text) ? text : $"reports problem code {code}";

    public static DeviceFacts Probe()
    {
        var devices = Wmi.Query("SELECT Name, PNPClass, ConfigManagerErrorCode, Status FROM Win32_PnPEntity");
        var problems = devices.Where(r => (int)r.Dbl("ConfigManagerErrorCode") != 0)
            .Select(r => new DeviceProblem(r.Str("Name") is { Length: > 0 } n ? n : "Unknown device", r.Str("PNPClass"), (int)r.Dbl("ConfigManagerErrorCode"))).ToList();
        var degraded = devices.Where(r => (int)r.Dbl("ConfigManagerErrorCode") == 0 && r.Str("Status") is not ("OK" or ""))
            .GroupBy(r => r.Str("Name")).Select(g => new DegradedDevice(g.Key, g.Count())).OrderByDescending(d => d.Count).ToList();

        var memory = Wmi.Query("SELECT DeviceLocator, Capacity, Speed, ConfiguredClockSpeed, Manufacturer FROM Win32_PhysicalMemory")
            .Select(r => new MemoryModule(r.Str("DeviceLocator"), (long)r.Dbl("Capacity"), (int)r.Dbl("Speed"), (int)r.Dbl("ConfiguredClockSpeed"), r.Str("Manufacturer"))).ToList();
        var slots = (int)Wmi.Query("SELECT MemoryDevices FROM Win32_PhysicalMemoryArray").Sum(r => r.Dbl("MemoryDevices"));

        var cpu = Wmi.Query("SELECT NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor");
        var bios = Wmi.Query("SELECT ReleaseDate FROM Win32_BIOS").FirstOrDefault();
        var os = Wmi.Query("SELECT InstallDate, LastBootUpTime FROM Win32_OperatingSystem").FirstOrDefault();

        var drives = Wmi.Query("SELECT FriendlyName, MediaType, BusType, Size, HealthStatus FROM MSFT_PhysicalDisk", @"root\Microsoft\Windows\Storage")
            .Select(r => new DriveDetail(r.Str("FriendlyName"),
                (int)r.Dbl("MediaType") switch { 3 => "hard disk", 4 => "SSD", _ => "drive" },
                (int)r.Dbl("BusType") switch { 7 => "USB", 11 => "SATA", 12 => "SD card", 17 => "NVMe", _ => "" },
                (long)r.Dbl("Size"),
                (int)r.Dbl("HealthStatus") switch { 0 => "healthy", 1 => "warning", 2 => "unhealthy", _ => "unknown" })).ToList();

        var displays = Wmi.Query("SELECT Name, CurrentHorizontalResolution, CurrentVerticalResolution, CurrentRefreshRate FROM Win32_VideoController")
            .Where(r => r.Dbl("CurrentHorizontalResolution") > 0)
            .Select(r => new DisplayMode(r.Str("Name"), (int)r.Dbl("CurrentHorizontalResolution"), (int)r.Dbl("CurrentVerticalResolution"), (int)r.Dbl("CurrentRefreshRate"))).ToList();

        // NetConnectionStatus 2 means connected.
        var links = Wmi.Query("SELECT Name, Speed FROM Win32_NetworkAdapter WHERE PhysicalAdapter=True AND NetConnectionStatus=2")
            .Select(r => new NetworkLink(r.Str("Name"), r.Dbl("Speed") / 1_000_000d)).Where(l => l.Mbps is > 0 and < 1_000_000).ToList();

        return new DeviceFacts(problems, degraded, devices.Count, memory, slots,
            (int)cpu.Sum(r => r.Dbl("NumberOfCores")), (int)cpu.Sum(r => r.Dbl("NumberOfLogicalProcessors")),
            Date(bios?.Str("ReleaseDate")), Date(os?.Str("InstallDate")), Date(os?.Str("LastBootUpTime")),
            drives, displays, links);
    }

    /// <summary>WMI dates look like 20250716000000.000000+000.</summary>
    static DateTime? Date(string? wmi)
    {
        if (string.IsNullOrEmpty(wmi)) return null;
        try { return ManagementDateTimeConverter.ToDateTime(wmi); }
        catch (Exception e) when (e is ArgumentOutOfRangeException or FormatException) { return null; }
    }

    public static CheckResult Check(DeviceFacts f)
    {
        var failing = f.Problems.Where(p => p.Code != 22).ToList();
        var switchedOff = f.Problems.Count(p => p.Code == 22);
        var degraded = f.Degraded.Sum(d => d.Count);
        var raw = new List<string> { $"Win32_PnPEntity: {f.DeviceCount} devices · ConfigManagerErrorCode<>0: {f.Problems.Count} · Status<>OK with code 0: {degraded}" };
        raw.AddRange(f.Problems.Take(10).Select(p => $"code {p.Code}: {p.Name} [{p.Class}]"));
        raw.AddRange(f.Degraded.Take(5).Select(d => $"degraded: {d.Name} x{d.Count}"));

        if (f.DeviceCount == 0)
            return new CheckResult("devices", "Devices and drivers", Severity.NotChecked, "Could not be read", "The device list could not be read.",
                [], "Not applicable: nothing was measured.", "Check Device Manager by hand.", raw);

        var evidence = new List<string>();
        evidence.AddRange(failing.Take(6).Select(p => $"{p.Name} {Explain(p.Code)}."));
        if (failing.Count > 6) evidence.Add($"And {failing.Count - 6} more.");
        if (failing.Count == 0) evidence.Add($"All {Fmt.Num(f.DeviceCount)} devices that Windows lists report no problem.");
        if (switchedOff > 0) evidence.Add($"{Fmt.Plural(switchedOff, "device is", "devices are")} switched off in Device Manager, which is a choice, not a fault.");
        if (degraded > 0)
            evidence.Add($"{Fmt.Plural(degraded, "software component reports", "software components report")} a degraded state: {string.Join(", ", f.Degraded.Take(2).Select(d => d.Count > 1 ? $"{d.Name} ({d.Count})" : d.Name))}.");

        return new CheckResult("devices", failing.Count > 0 ? "Devices that are not working" : "Devices and drivers",
            failing.Count > 0 ? Severity.Warning : Severity.Healthy,
            failing.Count > 0 ? Fmt.Plural(failing.Count, "device with a problem", "devices with a problem") : "No failed devices",
            failing.Count > 0 ? "Windows marks some hardware as not working. That usually means a missing or broken driver."
                : "Every device Windows knows about is working.",
            evidence,
            degraded > 0 && failing.Count == 0 ? "High for failed devices. A degraded software component often has no visible effect." : "High. This is what Device Manager shows.",
            failing.Count > 0 ? "A later step can look up the right driver for each one." : "Nothing needed.", raw);
    }

    /// <summary>The device inventory shown under "Device": the main parts and how they are set up.</summary>
    public static IReadOnlyList<InfoGroup> Info(DeviceFacts f, MachineInfo m, GraphicsFacts? graphics, DiskFacts? disk, DateTime now)
    {
        var groups = new List<InfoGroup>();
        static void Add(List<InfoRow> rows, string label, string? value) { if (!string.IsNullOrWhiteSpace(value)) rows.Add(new InfoRow(label, value)); }

        var system = new List<InfoRow>();
        Add(system, "Model", m.Model);
        Add(system, "Windows", $"{m.Os} (build {m.Build})");
        Add(system, "Installed", f.Installed is DateTime i ? Fmt.DayYear(i) : null);
        Add(system, "Last full start", f.LastStart is DateTime s ? $"{Fmt.Day(s)} at {s.ToString("HH:mm", CultureInfo.InvariantCulture)}, {Uptime(now - s)} ago" : null);
        Add(system, "Firmware (BIOS)", m.Bios + (f.BiosDate is DateTime b ? $", dated {Fmt.DayYear(b)}" : ""));
        groups.Add(new InfoGroup("System", system));

        var processor = new List<InfoRow>();
        Add(processor, "Processor", m.Cpu);
        Add(processor, "Cores", f.Cores > 0 ? $"{f.Cores} cores, {f.Threads} threads" : null);
        Add(processor, "Memory", $"{Fmt.Num(m.RamGb, 1)} GB usable");
        foreach (var g in f.Memory.GroupBy(x => (x.Bytes, x.RatedMhz, x.RunningMhz, x.Maker)))
        {
            var speed = g.Key.RunningMhz > 0 && g.Key.RatedMhz > g.Key.RunningMhz ? $"rated {g.Key.RatedMhz} MHz, running at {g.Key.RunningMhz}"
                : g.Key.RatedMhz > 0 ? $"{g.Key.RatedMhz} MHz" : "";
            Add(processor, "Memory modules", string.Join(", ", new[] { $"{g.Count()} × {Fmt.Gb(g.Key.Bytes, 0)} GB", g.Key.Maker, speed }.Where(x => x != "")));
        }
        Add(processor, "Memory slots", f.MemorySlots > 0 ? $"{f.Memory.Count} of {f.MemorySlots} used" : null);
        groups.Add(new InfoGroup("Processor and memory", processor));

        var storage = new List<InfoRow>();
        foreach (var d in f.Drives)
            Add(storage, d.Name, string.Join(", ", new[] { $"{Fmt.Gb(d.Bytes, 0)} GB", $"{d.Bus} {d.Media}".Trim(), d.Health }.Where(x => x != "")));
        foreach (var v in disk?.Volumes ?? [])
            Add(storage, $"Volume {v.Letter}", $"{Fmt.Gb(v.FreeBytes, 0)} GB free of {Fmt.Gb(v.SizeBytes, 0)} GB");
        if (storage.Count > 0) groups.Add(new InfoGroup("Storage", storage));

        var display = new List<InfoRow>();
        foreach (var a in graphics?.Adapters.Where(a => a.Present) ?? [])
            Add(display, a.Name, $"driver {a.DriverVersion}" + (a.DriverInstalled is DateTime d ? $", installed {Fmt.DayYear(d)}" : ""));
        foreach (var d in f.Displays)
            Add(display, "Screen", $"{d.Width} × {d.Height}" + (d.Hz > 0 ? $" at {d.Hz} Hz" : "") + $", driven by {d.Adapter}");
        foreach (var l in f.Links)
            Add(display, "Network", $"{l.Name}, linked at {(l.Mbps >= 1000 ? Fmt.Num(l.Mbps / 1000, 1) + " Gbps" : Fmt.Num(l.Mbps) + " Mbps")}");
        if (display.Count > 0) groups.Add(new InfoGroup("Graphics, screen and network", display));

        return groups;
    }

    static string Uptime(TimeSpan t) =>
        t.TotalDays >= 2 ? $"{(int)t.TotalDays} days" : t.TotalHours >= 2 ? $"{(int)t.TotalHours} hours" : $"{Math.Max(1, (int)t.TotalMinutes)} minutes";
}

public sealed record HardwareFacts(int FatalErrors90, int CorrectedErrors90, DateTime? LastHardwareError, int Throttled30, int TpmErrors30, int TpmErrorsAfterWake, int MemoryTestFailures);

/// <summary>Faults the hardware itself reports to Windows: processor, memory, security chip.</summary>
public static class Hardware
{
    public static HardwareFacts Probe()
    {
        const string whea = "Microsoft-Windows-WHEA-Logger";
        var all = EventLogs.Query("System", EventLogs.Filter([whea], [], days: 90));
        var fatal = EventLogs.Query("System", EventLogs.Filter([whea], [], days: 90, maxLevel: 2)).Count;
        // Kernel-Processor-Power 37: the firmware capped the processor's speed, usually for heat or a power limit.
        var throttled = EventLogs.Query("System", EventLogs.Filter(["Microsoft-Windows-Kernel-Processor-Power"], [37], days: 30)).Count;
        var tpm = EventLogs.Query("System", EventLogs.Filter(["TPM"], [], days: 30, maxLevel: 2));
        var wakes = EventLogs.Query("System", EventLogs.Filter(["Microsoft-Windows-Power-Troubleshooter"], [1], days: 30)).Select(e => e.Time)
            .Concat(EventLogs.Query("System", EventLogs.Filter(["Microsoft-Windows-Kernel-Power"], [107], days: 30)).Select(e => e.Time)).ToList();
        var afterWake = tpm.Count(e => wakes.Any(w => e.Time >= w.AddSeconds(-30) && e.Time <= w.AddMinutes(2)));
        // MemoryDiagnostics-Results 1102 and 1202: the Windows memory test found errors.
        var memory = EventLogs.Query("System", EventLogs.Filter(["Microsoft-Windows-MemoryDiagnostics-Results"], [1102, 1202])).Count;
        return new HardwareFacts(fatal, Math.Max(0, all.Count - fatal), all.Count > 0 ? all.Max(e => e.Time) : null, throttled, tpm.Count, afterWake, memory);
    }

    /// <summary>One or two stray errors are normal; from three in 30 days the security chip counts as unreliable.</summary>
    public static bool TpmNoisy(HardwareFacts f) => f.TpmErrors30 >= 3;

    public static CheckResult Check(HardwareFacts f)
    {
        var raw = new List<string>
        {
            $"WHEA-Logger (90 d): {f.FatalErrors90} error-level · {f.CorrectedErrors90} corrected" + (f.LastHardwareError is DateTime t ? $" · last {Fmt.Stamp(t)}" : ""),
            $"Kernel-Processor-Power 37 (30 d): {f.Throttled30}",
            $"TPM errors (30 d): {f.TpmErrors30}, within 2 min of a wake: {f.TpmErrorsAfterWake}",
            $"MemoryDiagnostics-Results 1102/1202: {f.MemoryTestFailures}",
        };
        var evidence = new List<string>();
        if (f.MemoryTestFailures > 0) evidence.Add("The Windows memory test found errors. Faulty memory causes crashes and corrupted files.");
        if (f.FatalErrors90 > 0) evidence.Add($"The hardware reported {Fmt.Plural(f.FatalErrors90, "serious error", "serious errors")} in 90 days.");
        if (f.CorrectedErrors90 > 0) evidence.Add($"The hardware corrected {Fmt.Plural(f.CorrectedErrors90, "error", "errors")} by itself in 90 days. A rising count can come before a failure.");
        if (f.TpmErrors30 > 0)
            evidence.Add($"The security chip (TPM) reported a hardware error {Fmt.Plural(f.TpmErrors30, "time", "times")} in 30 days"
                + (f.TpmErrorsAfterWake > 0 ? $", {f.TpmErrorsAfterWake} of them within two minutes of waking from sleep." : "."));
        if (f.Throttled30 > 0) evidence.Add($"The firmware slowed the processor down {Fmt.Plural(f.Throttled30, "time", "times")} in 30 days, usually because of heat or a power limit.");
        if (evidence.Count == 0) evidence.Add("No processor, memory or security chip errors are logged.");

        var tpmNoisy = TpmNoisy(f);
        var throttling = f.Throttled30 >= 5;
        var severity = f.MemoryTestFailures > 0 || f.FatalErrors90 > 0 ? Severity.Critical
            : f.CorrectedErrors90 > 0 || tpmNoisy || throttling ? Severity.Warning : Severity.Healthy;
        var title = f.MemoryTestFailures > 0 ? "Memory test found errors" : f.FatalErrors90 > 0 ? "Hardware errors"
            : f.CorrectedErrors90 > 0 ? "Hardware is correcting errors" : tpmNoisy ? "Security chip (TPM) errors"
            : throttling ? "Processor is being slowed down" : "Hardware errors";
        var count = f.FatalErrors90 + f.CorrectedErrors90 + f.TpmErrors30 + f.Throttled30 + f.MemoryTestFailures;

        return new CheckResult("hardware", title, severity, count == 0 ? "None logged" : Fmt.Plural(count, "event logged", "events logged"),
            severity switch
            {
                Severity.Healthy => "The hardware has not reported faults to Windows.",
                Severity.Critical => "The hardware reported serious faults. These can cause crashes and data loss.",
                _ when tpmNoisy && f.CorrectedErrors90 == 0 && !throttling => "The security chip keeps reporting errors. That can break sign-in with a PIN or fingerprint and slow down waking from sleep.",
                _ => "The hardware is reporting trouble that Windows has been able to work around so far.",
            },
            evidence,
            tpmNoisy && severity == Severity.Warning ? "High for the counts. Whether the chip or its firmware is at fault is not known." : "High for the counts, which come from the Windows log.",
            severity == Severity.Healthy ? "Nothing needed." : "A firmware (BIOS) update from the PC maker is the usual first step. A later step can check for one.", raw);
    }
}
