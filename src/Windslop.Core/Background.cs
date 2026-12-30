using System.Net.NetworkInformation;
using Microsoft.Win32;

namespace Windslop.Core;

public sealed record ServiceInfo(string Name, string DisplayName, string Company, bool Running);
public sealed record StartupItem(string Name, bool Enabled);
public sealed record DriverInfo(string Name, string Company, bool LoadsAtBoot);
public sealed record ServiceCrash(string Service, int Count);

public sealed record BackgroundFacts(
    int ProcessCount,
    IReadOnlyList<ServiceInfo> AutoServices,
    IReadOnlyList<StartupItem> Startup,
    IReadOnlyList<DriverInfo> Drivers,
    int Boots60,
    int CleanShutdowns60,
    IReadOnlyList<ServiceCrash> ServiceCrashes30,
    IReadOnlyList<ProcessGroup> BusyDuringScan);

public sealed record AntivirusProduct(string Name, bool Enabled, bool UpToDate = true);
public sealed record SecurityFacts(bool Available, IReadOnlyList<AntivirusProduct> Products, IReadOnlyList<string> SlowStorageFilters);
public sealed record NetworkFacts(IReadOnlyList<DateTime> PortExhaustionEvents, int UdpNow, int TcpNow);

/// <summary>What runs without being asked: services, startup apps and kernel drivers that do not come from Microsoft.</summary>
public static class Background
{
    public static BackgroundFacts Probe(ProcessFacts p)
    {
        var services = Wmi.Query("SELECT Name, DisplayName, PathName, State FROM Win32_Service WHERE StartMode='Auto'")
            .Select(r => new ServiceInfo(r.Str("Name"), r.Str("DisplayName"), Files.Company(Files.ExePath(r.Str("PathName"))), r.Str("State") == "Running"))
            .Where(s => s.Company != "" && !Files.IsMicrosoft(s.Company))
            // Some vendors ship the driver kit's sample text as their company name; the service name reads better.
            .Select(s => s.Company.Contains("DDK", StringComparison.OrdinalIgnoreCase) ? s with { Company = s.DisplayName } : s).ToList();

        var drivers = Wmi.Query("SELECT Name, PathName, StartMode FROM Win32_SystemDriver WHERE State='Running'")
            .Select(r => new DriverInfo(r.Str("Name"), Files.Company(Files.DriverPath(r.Str("PathName"))), r.Str("StartMode") is "Boot" or "System"))
            .Where(d => d.Company != "" && !Files.IsMicrosoft(d.Company)).ToList();

        var boots = EventLogs.Query("System", EventLogs.Filter(["Microsoft-Windows-Kernel-General"], [12], days: 60)).Count;
        var clean = EventLogs.Query("System", EventLogs.Filter(["Microsoft-Windows-Kernel-General"], [13], days: 60)).Count;
        var crashes = EventLogs.Query("System", EventLogs.Filter(["Service Control Manager"], [7034], days: 30))
            .GroupBy(e => e.Get("param1")).Where(g => g.Key != "")
            .Select(g => new ServiceCrash(g.Key, g.Count())).OrderByDescending(c => c.Count).ToList();
        var busy = p.Groups.Where(g => g.CpuPct >= 2 && !g.Name.StartsWith("Windslop", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(g => g.CpuPct).Take(3).ToList();

        return new BackgroundFacts(p.ProcessCount, services, StartupItems(), drivers, boots, clean, crashes, busy);
    }

    static List<StartupItem> StartupItems()
    {
        var items = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        void Read(RegistryKey hive, string runKey, string approvedKey)
        {
            try
            {
                using var run = hive.OpenSubKey(runKey);
                if (run == null) return;
                using var approved = hive.OpenSubKey(approvedKey);
                foreach (var name in run.GetValueNames())
                {
                    if (string.IsNullOrEmpty(name)) continue;
                    // Task Manager's on/off switch: the first byte is even when the entry is enabled.
                    var enabled = approved?.GetValue(name) is not byte[] { Length: > 0 } state || (state[0] & 1) == 0;
                    items[name] = enabled;
                }
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }
        const string run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string approvedRoot = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
        Read(Registry.CurrentUser, run, approvedRoot + "Run");
        Read(Registry.LocalMachine, run, approvedRoot + "Run");
        Read(Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", approvedRoot + "Run32");
        return items.Select(i => new StartupItem(i.Key, i.Value)).ToList();
    }

    public static BackgroundGraph Graph(BackgroundFacts f)
    {
        var top = new List<LoadItem>();
        top.AddRange(f.BusyDuringScan.Select(g => new LoadItem(g.Name, $"about {Fmt.Num(g.CpuPct)}% of the processor during the scan")));
        top.AddRange(f.AutoServices.GroupBy(s => s.Company).Where(g => g.Count() >= 2).OrderByDescending(g => g.Count()).Take(3)
            .Select(g => new LoadItem(g.Key, $"{g.Count()} services always on")));
        var bootVendors = f.Drivers.Where(d => d.LoadsAtBoot).Select(d => d.Company).Distinct().Take(3).ToList();
        if (bootVendors.Count > 0) top.Add(new LoadItem(string.Join(", ", bootVendors), "drivers that load at boot"));
        return new BackgroundGraph(f.ProcessCount, f.AutoServices.Count, f.Drivers.Count(d => d.LoadsAtBoot), top.Take(5).ToList());
    }

    public static CheckResult Check(BackgroundFacts f)
    {
        var enabled = f.Startup.Count(s => s.Enabled);
        var bootDrivers = f.Drivers.Where(d => d.LoadsAtBoot).ToList();
        var severity = f.AutoServices.Count >= 20 || enabled >= 10 ? Severity.Warning : Severity.Healthy;

        var evidence = new List<string> { $"{Fmt.Num(f.ProcessCount)} processes were running during the scan." };
        var vendors = f.AutoServices.GroupBy(s => s.Company).OrderByDescending(g => g.Count()).Take(2).Select(g => $"{g.Count()} from {g.Key}").ToList();
        evidence.Add($"{Fmt.Plural(f.AutoServices.Count, "service", "services")} from other companies start automatically" + (vendors.Count > 0 ? $", including {string.Join(" and ", vendors)}." : "."));
        evidence.Add($"{Fmt.Plural(enabled, "app starts", "apps start")} with Windows, out of {f.Startup.Count} registered.");
        if (bootDrivers.Count > 0) evidence.Add($"{Fmt.Plural(bootDrivers.Count, "kernel driver", "kernel drivers")} from other companies load at boot.");
        foreach (var g in f.BusyDuringScan) evidence.Add($"{g.Name} used about {Fmt.Num(g.CpuPct)}% of the processor during the scan.");
        if (f.Boots60 > 0) evidence.Add($"{f.CleanShutdowns60} clean shutdowns against {f.Boots60} startups in 60 days.");

        var raw = new List<string>
        {
            $"Win32_Service StartMode=Auto, non-Microsoft: {f.AutoServices.Count} ({f.AutoServices.Count(s => s.Running)} running)",
            "Services: " + string.Join(", ", f.AutoServices.Take(14).Select(s => s.Name)) + (f.AutoServices.Count > 14 ? ", ..." : ""),
            $"Run keys: {f.Startup.Count} entries, {enabled} enabled: " + string.Join(", ", f.Startup.Where(s => s.Enabled).Take(10).Select(s => s.Name)),
            $"Non-Microsoft kernel drivers running: {f.Drivers.Count}, boot/system start: " + string.Join(", ", bootDrivers.Take(12).Select(d => d.Name)),
            $"Kernel-General 12 x{f.Boots60} vs 13 x{f.CleanShutdowns60} (60 d)",
        };
        if (f.ServiceCrashes30.Count > 0)
            raw.Add("Service Control Manager 7034 (30 d): " + string.Join(", ", f.ServiceCrashes30.Take(5).Select(c => $"{c.Service} x{c.Count}")));

        return new CheckResult("background", severity == Severity.Healthy ? "Background load" : "Heavy background load", severity,
            $"{Fmt.Plural(f.AutoServices.Count, "auto-start service", "auto-start services")}",
            severity == Severity.Healthy
                ? "The amount of software that starts with Windows is modest."
                : "A lot starts with Windows and keeps running. That costs battery and makes the PC feel slower.",
            evidence, "High for the counts. How much each one costs is not measured yet.",
            "A later step can offer to switch off the ones you pick, with undo.", raw);
    }
}

/// <summary>Which antivirus is active, as reported by Windows Security Center.</summary>
public static class Security
{
    public static SecurityFacts Probe()
    {
        var rows = Wmi.Query("SELECT displayName, productState FROM AntiVirusProduct", @"root\SecurityCenter2");
        // productState is 0xAABBCC; bit 0x10 of the middle byte means real-time protection is on.
        // The low byte is 0x00 when the virus definitions are current and 0x10 when they are out of date.
        var products = rows.Select(r => new AntivirusProduct(r.Str("displayName"), (((long)r.Dbl("productState") >> 8) & 0x10) != 0, ((long)r.Dbl("productState") & 0x10) == 0))
            .Where(p => p.Name != "").ToList();
        // FilterManager 11: a file system filter driver that forces Windows off its fast storage path (BypassIO).
        var filters = EventLogs.Query("System", EventLogs.Filter(["Microsoft-Windows-FilterManager"], [11], days: 30))
            .Select(e => e.Get("DeviceName")).Where(n => n != "").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new SecurityFacts(rows.Count > 0, products, filters);
    }

    public static bool IsDefender(AntivirusProduct p) => p.Name.Contains("Defender", StringComparison.OrdinalIgnoreCase);

    public static CheckResult Check(SecurityFacts s, BackgroundFacts b)
    {
        var raw = s.Products.Select(p => $"SecurityCenter2: {p.Name} · real-time {(p.Enabled ? "on" : "off")} · definitions {(p.UpToDate ? "current" : "out of date")}").ToList();
        if (!s.Available)
            return new CheckResult("security", "Antivirus", Severity.NotChecked, "Could not be read",
                "Windows did not report which antivirus is active. This is normal on Windows Server.",
                ["The Security Center list was empty or unavailable."], "Not applicable: nothing was measured.", "Check Windows Security by hand.", raw);

        var active = s.Products.Where(p => p.Enabled).ToList();
        if (active.Count == 0)
            return new CheckResult("security", "No antivirus is active", Severity.Critical, "Real-time protection is off",
                "No antivirus reported real-time protection as switched on.",
                s.Products.Select(p => $"{p.Name}: off.").ToList(), "High.", "Open Windows Security and turn protection on.", raw);

        var stale = active.Where(p => !p.UpToDate).ToList();
        if (stale.Count > 0)
            return new CheckResult("security", "Antivirus is out of date", Severity.Warning, "Old virus definitions",
                $"{stale[0].Name} is on, but its list of known threats is out of date, so it can miss recent ones.",
                [$"{stale[0].Name} reports its definitions as out of date."], "High. This is what the antivirus itself reports to Windows.",
                $"Open {stale[0].Name} and run its update.", raw);

        var thirdParty = active.Where(p => !IsDefender(p)).ToList();
        if (thirdParty.Count == 0)
            return new CheckResult("security", "Antivirus", Severity.Healthy, "Windows Defender is on",
                "Windows Defender is the active antivirus.", ["Real-time protection is on."], "High.", "Nothing needed.", raw);

        var av = thirdParty[0];
        var word = av.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? av.Name;
        var crashes = b.ServiceCrashes30.Where(c => c.Service.Contains(word, StringComparison.OrdinalIgnoreCase)).Sum(c => c.Count);
        var drivers = word.Length >= 3 ? b.Drivers.Where(d => d.Company.Contains(word, StringComparison.OrdinalIgnoreCase)).ToList() : [];
        var defenderOff = s.Products.Any(p => IsDefender(p) && !p.Enabled);
        var slowFilters = s.SlowStorageFilters.Where(n => drivers.Any(d => d.Name.Equals(n, StringComparison.OrdinalIgnoreCase))).ToList();
        var severity = crashes >= 3 || active.Count > 1 || slowFilters.Count > 0 ? Severity.Warning : Severity.Healthy;

        var evidence = new List<string> { $"{av.Name} is the active antivirus" + (defenderOff ? "; Windows Defender is off." : ".") };
        if (drivers.Count > 0) evidence.Add($"It loads {Fmt.Plural(drivers.Count, "kernel driver", "kernel drivers")}, so it runs deep inside Windows.");
        if (crashes > 0) evidence.Add($"Its service stopped unexpectedly {Fmt.Plural(crashes, "time", "times")} in 30 days.");
        if (active.Count > 1) evidence.Add($"{active.Count} antivirus products report real-time protection at once, which slows every file access.");
        if (slowFilters.Count > 0) evidence.Add("One of its drivers blocks the fast storage path in Windows, so some disk reads take the slower route.");
        if (slowFilters.Count > 0) raw.Add($"FilterManager 11 (no BypassIO support): {string.Join(", ", slowFilters)}");
        if (drivers.Count > 0) raw.Add("Drivers: " + string.Join(", ", drivers.Select(d => d.Name)));
        if (crashes > 0) raw.Add($"Service Control Manager 7034 x{crashes} (30 d)");

        return new CheckResult("security", severity == Severity.Healthy ? "Antivirus" : "Third-party antivirus replaced Defender", severity,
            drivers.Count > 0 ? Fmt.Plural(drivers.Count, "kernel driver", "kernel drivers") : av.Name,
            severity == Severity.Healthy
                ? $"{av.Name} is protecting this PC in place of Windows Defender."
                : $"{av.Name} has replaced Windows Defender and is costing performance or stability.",
            evidence, "High.",
            severity == Severity.Healthy ? "Nothing needed." : "A later step can offer a safe, reversible switch back to Windows Defender.", raw);
    }
}

/// <summary>Whether Windows has been running out of temporary network ports.</summary>
public static class Network
{
    public static NetworkFacts Probe()
    {
        var events = EventLogs.Query("System", EventLogs.Filter(["Tcpip"], [4227, 4231, 4266], days: 60)).Select(e => e.Time).ToList();
        int udp = 0, tcp = 0;
        try
        {
            var ip = IPGlobalProperties.GetIPGlobalProperties();
            udp = ip.GetActiveUdpListeners().Length;
            tcp = ip.GetActiveTcpConnections().Length;
        }
        catch (NetworkInformationException) { }
        return new NetworkFacts(events, udp, tcp);
    }

    public static CheckResult Check(NetworkFacts f, DateTime now)
    {
        var days60 = f.PortExhaustionEvents.Select(t => t.Date).Distinct().Count();
        var days30 = f.PortExhaustionEvents.Where(t => t >= now.AddDays(-30)).Select(t => t.Date).Distinct().Count();
        var severity = days30 >= 3 ? Severity.Warning : Severity.Healthy;
        var raw = new List<string>
        {
            $"Tcpip 4227/4231/4266 (60 d): {f.PortExhaustionEvents.Count} events on {days60} days",
            $"Open now: {f.UdpNow} UDP listeners · {f.TcpNow} TCP connections",
        };
        if (severity == Severity.Healthy)
            return new CheckResult("network", "Network ports", severity, days60 == 0 ? "No problems logged" : $"{Fmt.Plural(days60, "day", "days")} in 60",
                "Windows has not been running short of network ports.",
                [days60 == 0 ? "No port exhaustion is recorded in the last 60 days." : $"Port exhaustion was logged on {Fmt.Plural(days60, "day", "days")} in the last 60, which is occasional."],
                "High.", "Nothing needed.", raw);

        return new CheckResult("network", "Network ports run out", severity, $"{days60} of the last 60 days",
            "Windows keeps running out of temporary network ports. When that happens, new connections and name lookups fail, which feels like something is eating the network.",
            [
                $"Logged on {days60} of the last 60 days, {days30} of them in the last 30.",
                $"During the scan {Fmt.Num(f.UdpNow)} UDP ports and {Fmt.Num(f.TcpNow)} TCP connections were open, so the culprit was " + (f.UdpNow > 4000 ? "probably active." : "not active."),
            ],
            "Medium. The event is certain; the app behind it is unknown.",
            "An administrator scan can read network use per app over time. That comes in a later step.", raw);
    }
}
