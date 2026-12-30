using System.Diagnostics;
using System.Security.Principal;

namespace Windslop.Core;

public sealed record VolumeInfo(string Letter, long SizeBytes, long FreeBytes, bool IsSystem);
public sealed record PhysicalDisk(string Name, string Media, string Health);
public sealed record DiskFacts(IReadOnlyList<VolumeInfo> Volumes, IReadOnlyList<PhysicalDisk> Disks, int ErrorEvents90, long TempBytes, bool TempComplete);

/// <summary>Free space, drive health as Windows reports it, and disk errors in the log.</summary>
public static class Disk
{
    public static DiskFacts Probe()
    {
        // Adding up the temp folder is the slow part, so it runs while the other questions are asked.
        var temp = Task.Run(() => FolderSize(Path.GetTempPath(), 2500));
        var system = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? @"C:\";
        var volumes = new List<VolumeInfo>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType == DriveType.Fixed && d.IsReady)
                    volumes.Add(new VolumeInfo(d.Name.TrimEnd('\\'), d.TotalSize, d.AvailableFreeSpace, d.Name.Equals(system, StringComparison.OrdinalIgnoreCase)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        var disks = Wmi.Query("SELECT FriendlyName, MediaType, HealthStatus FROM MSFT_PhysicalDisk", @"root\Microsoft\Windows\Storage")
            .Select(r => new PhysicalDisk(r.Str("FriendlyName"),
                (int)r.Dbl("MediaType") switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "drive" },
                (int)r.Dbl("HealthStatus") switch { 0 => "Healthy", 1 => "Warning", 2 => "Unhealthy", _ => "Unknown" }))
            .ToList();

        var errors = EventLogs.Count("System", EventLogs.Filter(["disk", "Ntfs", "Microsoft-Windows-Ntfs", "stornvme", "storahci"], [], days: 90, maxLevel: 2));
        var (tempBytes, complete) = temp.GetAwaiter().GetResult();
        return new DiskFacts(volumes, disks, errors, tempBytes, complete);
    }

    /// <summary>Adds up file sizes under a folder, giving up after a time budget so a huge folder cannot stall the scan.</summary>
    static (long Bytes, bool Complete) FolderSize(string root, int budgetMs)
    {
        long total = 0;
        var clock = Stopwatch.StartNew();
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", options))
            {
                total += file.Length;
                if (clock.ElapsedMilliseconds > budgetMs) return (total, false);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (total, false); }
        return (total, true);
    }

    public static CheckResult Check(DiskFacts f)
    {
        var sys = f.Volumes.FirstOrDefault(v => v.IsSystem) ?? f.Volumes.FirstOrDefault();
        if (sys == null)
            return new CheckResult("disk", "Disk", Severity.NotChecked, "Could not be read", "No fixed drive could be read.", [], "Not applicable: nothing was measured.", "Scan again.", []);

        var freePct = 100d * sys.FreeBytes / Math.Max(1, sys.SizeBytes);
        var unhealthy = f.Disks.Where(d => d.Health is "Warning" or "Unhealthy").ToList();
        var severity = unhealthy.Count > 0 || freePct < 5 ? Severity.Critical : freePct < 15 || f.ErrorEvents90 > 0 ? Severity.Warning : Severity.Healthy;

        var evidence = new List<string> { $"{Fmt.Gb(sys.FreeBytes, 0)} GB free of {Fmt.Gb(sys.SizeBytes, 0)} GB on {sys.Letter} ({Fmt.Num(freePct)}%)." };
        foreach (var d in f.Disks) evidence.Add($"{d.Name} ({d.Media}): Windows reports it as {d.Health.ToLowerInvariant()}.");
        evidence.Add(f.ErrorEvents90 == 0 ? "No disk or file system errors in 90 days." : $"{Fmt.Plural(f.ErrorEvents90, "disk or file system error", "disk or file system errors")} in 90 days.");
        evidence.Add($"Temporary files take {(f.TempComplete ? "" : "at least ")}{Fmt.Gb(f.TempBytes)} GB.");

        var raw = new List<string>();
        raw.AddRange(f.Volumes.Select(v => $"{v.Letter} {Fmt.Gb(v.FreeBytes)} GB free of {Fmt.Gb(v.SizeBytes)} GB{(v.IsSystem ? " (system)" : "")}"));
        raw.AddRange(f.Disks.Select(d => $"MSFT_PhysicalDisk: {d.Name} · {d.Media} · HealthStatus {d.Health}"));
        raw.Add($"System log disk/Ntfs/stornvme/storahci errors (90 d): {f.ErrorEvents90}");
        raw.Add($"%TEMP%: {Fmt.Num(f.TempBytes / 1048576d)} MB{(f.TempComplete ? "" : " (partial count, time budget reached)")}");

        return new CheckResult("disk", "Disk", severity, $"{Fmt.Num(freePct)}% free" + (unhealthy.Count == 0 && f.Disks.Count > 0 ? ", drive healthy" : ""),
            severity switch
            {
                Severity.Healthy => "The drive is healthy and has room to spare.",
                Severity.Warning when f.ErrorEvents90 > 0 => "Windows logged disk errors recently. Back up anything important.",
                Severity.Warning => "The system drive is getting full, which slows updates and everyday use.",
                _ when unhealthy.Count > 0 => "Windows reports a drive as failing. Back up now.",
                _ => "The system drive is almost full.",
            },
            evidence, "High. Wear level needs an administrator scan.",
            severity == Severity.Healthy ? "Nothing needed." : "A later step can offer a safe cleanup.", raw);
    }
}

/// <summary>Checks that need administrator rights. Without them the scan says so instead of guessing.</summary>
public static class Elevated
{
    public static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static CheckResult Check(bool elevated)
    {
        if (!elevated)
            return new CheckResult("admin", "Needs an administrator scan", Severity.NotChecked, "6 checks skipped",
                "This scan ran without administrator rights, so some checks could not run.",
                [
                    "Temperatures.",
                    "Drive wear and power-on hours.",
                    "What keeps the PC awake or drawing power.",
                    "The list of crash dumps.",
                    "Failed sign-in attempts.",
                    "How long Windows takes to start.",
                ],
                "Not applicable: nothing was measured.",
                "Use \"Scan as administrator\". It stays read-only.",
                ["MSAcpi_ThermalZoneTemperature, MSFT_StorageReliabilityCounter, powercfg /requests, %SystemRoot%\\Minidump, Security log 4625, Diagnostics-Performance log: need elevation"]);

        var evidence = new List<string>();
        var raw = new List<string>();
        var severity = Severity.Healthy;

        var temps = Wmi.Query("SELECT InstanceName, CurrentTemperature FROM MSAcpi_ThermalZoneTemperature", @"root\wmi")
            .Select(r => (Zone: r.Str("InstanceName"), C: r.Dbl("CurrentTemperature") / 10 - 273.15)).Where(t => t.C is > 0 and < 150).ToList();
        if (temps.Count > 0)
        {
            var hottest = temps.Max(t => t.C);
            evidence.Add($"Hottest thermal zone: {Fmt.Num(hottest)} °C.");
            if (hottest >= 95) severity = Severity.Warning;
            raw.AddRange(temps.Select(t => $"{t.Zone}: {Fmt.Num(t.C, 1)} °C"));
        }
        else evidence.Add("The firmware does not expose temperatures to Windows.");

        foreach (var r in Wmi.Query("SELECT Wear, Temperature, PowerOnHours FROM MSFT_StorageReliabilityCounter", @"root\Microsoft\Windows\Storage"))
        {
            evidence.Add($"Drive wear {Fmt.Num(r.Dbl("Wear"))}%, {Fmt.Num(r.Dbl("PowerOnHours"))} power-on hours, {Fmt.Num(r.Dbl("Temperature"))} °C.");
            if (r.Dbl("Wear") >= 80) severity = Severity.Warning;
            raw.Add($"MSFT_StorageReliabilityCounter: Wear {r.Str("Wear")} · PowerOnHours {r.Str("PowerOnHours")} · Temperature {r.Str("Temperature")}");
        }

        var (exit, requests) = Shell.Run("powercfg.exe", "/requests");
        if (exit == 0)
        {
            var lines = requests.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            // powercfg prints a heading per category followed by "None." when nothing holds the PC awake.
            var holders = lines.Where(l => l.StartsWith('[')).ToList();
            evidence.Add(holders.Count == 0 ? "Nothing is asking Windows to stay awake right now." : $"{Fmt.Plural(holders.Count, "program or driver is", "programs or drivers are")} asking Windows to stay awake.");
            raw.AddRange(holders.Take(8));
        }

        try
        {
            var dumps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Minidump");
            var files = Directory.Exists(dumps) ? Directory.GetFiles(dumps, "*.dmp") : [];
            evidence.Add($"{Fmt.Plural(files.Length, "crash dump is", "crash dumps are")} stored for later analysis.");
            raw.AddRange(files.OrderByDescending(File.GetLastWriteTime).Take(5).Select(f => $"{Path.GetFileName(f)} · {Fmt.Stamp(File.GetLastWriteTime(f))}"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

        // Security log 4625: a sign-in that failed.
        var failedSignIns = EventLogs.Count("Security", EventLogs.Filter([], [4625], days: 30), max: 5000);
        evidence.Add(failedSignIns == 0 ? "No failed sign-in attempts in 30 days." : $"{Fmt.Plural(failedSignIns, "failed sign-in attempt", "failed sign-in attempts")} in 30 days.");
        if (failedSignIns >= 50) severity = Severity.Warning;
        raw.Add($"Security 4625 (30 d): {failedSignIns}");

        // Diagnostics-Performance 100: how long one start of Windows took, in milliseconds.
        var starts = EventLogs.Query("Microsoft-Windows-Diagnostics-Performance/Operational", EventLogs.Filter([], [100]), max: 5)
            .Select(e => e.GetLong("BootTime") / 1000d).Where(seconds => seconds > 0).ToList();
        if (starts.Count > 0)
        {
            evidence.Add($"The last start of Windows took {Fmt.Num(starts[0])} seconds; the last {starts.Count} averaged {Fmt.Num(starts.Average())}.");
            raw.Add("Diagnostics-Performance 100 BootTime (s): " + string.Join(", ", starts.Select(x => Fmt.Num(x))));
        }

        return new CheckResult("admin", "Administrator checks", severity, $"{evidence.Count} extra readings",
            "These readings need administrator rights. Nothing was changed to get them.",
            evidence, "High for the readings.", "Crash dump analysis comes in a later step.", raw);
    }
}
