using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;

namespace Windslop.Core;

public sealed record ProcessGroup(string Name, int Count, long PrivateBytes, double CpuPct);
public sealed record ProcessFacts(int ProcessCount, IReadOnlyList<ProcessGroup> Groups);
public sealed record MemoryFacts(long TotalBytes, long AvailableBytes, long CommitBytes, long CommitLimitBytes, bool WslInstalled, bool WslMemoryCapped);
public sealed record BrowserInfo(string Name, int Processes, long PrivateBytes, bool? HardwareAcceleration, bool? MemorySaver, int? Extensions);

/// <summary>Running processes grouped by program, memory pressure, and browser usage.</summary>
public static class Processes
{
    static readonly Dictionary<string, string> Friendly = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Code"] = "VS Code",
        ["chrome"] = "Chrome",
        ["msedge"] = "Edge",
        ["firefox"] = "Firefox",
        ["brave"] = "Brave",
        ["opera"] = "Opera",
        ["vivaldi"] = "Vivaldi",
        ["svchost"] = "Windows services",
        ["msedgewebview2"] = "WebView2 apps",
        ["node"] = "Node.js",
        ["explorer"] = "File Explorer",
        ["dwm"] = "Desktop compositor",
        ["MsMpEng"] = "Windows Defender",
        ["vmmem"] = "WSL and virtual machines",
        ["vmmemWSL"] = "WSL and virtual machines",
        ["steamwebhelper"] = "Steam",
        ["steam"] = "Steam",
        ["Teams"] = "Teams",
        ["ms-teams"] = "Teams",
        ["Discord"] = "Discord",
        ["slack"] = "Slack",
        ["claude"] = "Claude",
        ["devenv"] = "Visual Studio",
        ["Memory Compression"] = "Compressed memory",
    };

    static readonly (string Process, string Name, string? UserData)[] Browsers =
    [
        ("chrome", "Chrome", @"Google\Chrome\User Data"),
        ("msedge", "Edge", @"Microsoft\Edge\User Data"),
        ("brave", "Brave", @"BraveSoftware\Brave-Browser\User Data"),
        ("vivaldi", "Vivaldi", @"Vivaldi\User Data"),
        ("firefox", "Firefox", null),
        ("opera", "Opera", null),
    ];

    /// <summary>One process at the end of the measuring pause: its memory then, and the processor time it used during the pause.</summary>
    public readonly record struct ProcessReading(string ProcessName, long PrivateBytes, double CpuMs);

    /// <summary>Takes two readings about a second apart so processor use can be measured.</summary>
    public static ProcessFacts Probe(int sampleMs = 1200)
    {
        var self = Environment.ProcessId;
        var first = Process.GetProcesses();
        Process[] second = [];
        try
        {
            var before = new Dictionary<int, TimeSpan>();
            foreach (var p in first)
            {
                try { before[p.Id] = p.TotalProcessorTime; }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException) { }
            }
            var clock = Stopwatch.StartNew();
            Thread.Sleep(sampleMs);
            var elapsedMs = clock.Elapsed.TotalMilliseconds * Environment.ProcessorCount;

            // Processor time is asked of the same process objects as before the pause. Each one kept its handle,
            // so a process id that Windows gave to a new program in the meantime cannot be mistaken for the old one.
            var used = new Dictionary<int, (string Name, double CpuMs)>();
            foreach (var p in first)
            {
                try { if (before.TryGetValue(p.Id, out var t0)) used[p.Id] = (p.ProcessName, (p.TotalProcessorTime - t0).TotalMilliseconds); }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException) { }
            }

            // Memory is read from one new list of all processes, taken after the pause. Refreshing each process object
            // instead makes Windows build that whole list once per process: seconds on a PC with a few hundred of them.
            second = Process.GetProcesses();
            var readings = new List<ProcessReading>(second.Length);
            foreach (var p in second)
            {
                try
                {
                    if (p.Id == self || p.Id == 0) continue;
                    var name = p.ProcessName;
                    var cpuMs = used.TryGetValue(p.Id, out var u) && u.Name == name ? u.CpuMs : 0;
                    readings.Add(new ProcessReading(name, p.PrivateMemorySize64, cpuMs));
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException) { }
            }
            return new ProcessFacts(second.Length, Group(readings, elapsedMs));
        }
        finally
        {
            foreach (var p in first) p.Dispose();
            foreach (var p in second) p.Dispose();
        }
    }

    /// <summary>Adds the processes of one program together, under the name people know it by. Largest memory user first.</summary>
    /// <param name="processorMs">The length of the pause times the number of processors: what 100% would have been.</param>
    public static List<ProcessGroup> Group(IEnumerable<ProcessReading> readings, double processorMs)
    {
        var groups = new Dictionary<string, (int Count, long Bytes, double CpuMs)>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in readings)
        {
            var name = Friendly.TryGetValue(r.ProcessName, out var friendly) ? friendly : r.ProcessName;
            var g = groups.TryGetValue(name, out var cur) ? cur : (0, 0L, 0d);
            groups[name] = (g.Item1 + 1, g.Item2 + r.PrivateBytes, g.Item3 + Math.Max(0, r.CpuMs));
        }
        return groups.Select(g => new ProcessGroup(g.Key, g.Value.Count, g.Value.Bytes, Math.Round(100 * g.Value.CpuMs / Math.Max(1, processorMs), 1)))
            .OrderByDescending(g => g.PrivateBytes).ToList();
    }

    public static MemoryFacts ProbeMemory()
    {
        var status = new Native.MemoryStatusEx { Length = 64 };
        Native.GlobalMemoryStatusEx(ref status);
        bool wsl = false, capped = false;
        try
        {
            using var lxss = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
            wsl = lxss != null && lxss.GetSubKeyNames().Length > 0;
            var config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".wslconfig");
            capped = File.Exists(config) && File.ReadLines(config).Any(l => l.TrimStart().StartsWith("memory", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return new MemoryFacts((long)status.TotalPhys, (long)status.AvailPhys, (long)(status.TotalPageFile - status.AvailPageFile), (long)status.TotalPageFile, wsl, capped);
    }

    public static MemoryGraph Graph(MemoryFacts m, ProcessFacts p) => new(
        Math.Round(m.TotalBytes / 1073741824d, 1),
        Math.Round((m.TotalBytes - m.AvailableBytes) / 1073741824d, 1),
        p.Groups.Take(7).Select(g => new BarPoint(g.Name, Math.Round(g.PrivateBytes / 1073741824d, 1))).ToList());

    public static CheckResult CheckMemory(MemoryFacts m, ProcessFacts p)
    {
        var freePct = 100d * m.AvailableBytes / Math.Max(1, m.TotalBytes);
        var commitPct = 100d * m.CommitBytes / Math.Max(1, m.CommitLimitBytes);
        var top = p.Groups.FirstOrDefault();
        var topPct = top == null ? 0 : 100d * top.PrivateBytes / Math.Max(1, m.TotalBytes);
        var severity = freePct < 5 || commitPct > 95 ? Severity.Critical : freePct < 15 || commitPct > 85 || topPct > 40 ? Severity.Warning : Severity.Healthy;

        var evidence = new List<string> { $"{Fmt.Gb(m.TotalBytes - m.AvailableBytes)} GB in use of {Fmt.Gb(m.TotalBytes)} GB." };
        if (p.Groups.Count >= 2)
            evidence.Add($"{p.Groups[0].Name} ({Fmt.Gb(p.Groups[0].PrivateBytes)} GB) and {p.Groups[1].Name} ({Fmt.Gb(p.Groups[1].PrivateBytes)} GB) were the two largest.");
        evidence.Add($"Windows has promised {Fmt.Num(commitPct)}% of the memory it can hand out, page file included.");
        if (m.WslInstalled && !m.WslMemoryCapped)
            evidence.Add("WSL has no memory limit set, so Linux and Docker can take a large share when they run.");

        var raw = new List<string>
        {
            $"Physical {Fmt.Gb(m.TotalBytes)} GB · available {Fmt.Gb(m.AvailableBytes)} GB ({Fmt.Num(freePct)}%)",
            $"Commit {Fmt.Gb(m.CommitBytes)} GB of {Fmt.Gb(m.CommitLimitBytes)} GB limit ({Fmt.Num(commitPct)}%)",
            $".wslconfig memory cap: {(m.WslInstalled ? (m.WslMemoryCapped ? "set" : "not set") : "WSL not installed")}",
        };
        raw.AddRange(p.Groups.Take(6).Select(g => $"{g.Name} x{g.Count}: {Fmt.Num(g.PrivateBytes / 1048576d)} MB private"));

        var summary = severity switch
        {
            Severity.Healthy => "Memory was not under pressure during the scan, and no single app was hogging it.",
            Severity.Warning when topPct > 40 => $"{top!.Name} alone was using {Fmt.Num(topPct)}% of the memory.",
            Severity.Warning => "Memory was getting tight during the scan.",
            _ => "Memory was almost full during the scan. Windows slows down sharply at this point.",
        };
        return new CheckResult("memory", "Memory", severity, $"{Fmt.Gb(m.AvailableBytes)} GB free of {Fmt.Gb(m.TotalBytes)} GB", summary, evidence,
            "High for this moment. A slow leak only shows up when watched over time.",
            severity == Severity.Healthy ? "A later step can add background monitoring to catch spikes." : "Closing the largest app frees the most. A later step can add monitoring to find repeat offenders.",
            raw);
    }

    public static IReadOnlyList<BrowserInfo> ProbeBrowsers(ProcessFacts p)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var list = new List<BrowserInfo>();
        foreach (var (_, name, userData) in Browsers)
        {
            var group = p.Groups.FirstOrDefault(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            bool? accel = null, saver = null;
            int? extensions = null;
            if (userData != null)
            {
                var dir = Path.Combine(local, userData);
                try
                {
                    var state = Path.Combine(dir, "Local State");
                    if (File.Exists(state))
                    {
                        using var json = JsonDocument.Parse(File.ReadAllText(state));
                        // Chromium leaves the key out when the setting is at its default, which is "on".
                        accel = !(json.RootElement.TryGetProperty("hardware_acceleration_mode", out var ha) && ha.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.False);
                        if (json.RootElement.TryGetProperty("performance_tuning", out var pt) && pt.TryGetProperty("high_efficiency_mode", out var he) && he.TryGetProperty("state", out var st) && st.TryGetInt32(out var mode))
                            saver = mode != 0;
                    }
                    var ext = Path.Combine(dir, "Default", "Extensions");
                    if (Directory.Exists(ext)) extensions = Directory.GetDirectories(ext).Count(d => !Path.GetFileName(d).Equals("Temp", StringComparison.OrdinalIgnoreCase));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
            }
            if (group != null) list.Add(new BrowserInfo(name, group.Count, group.PrivateBytes, accel, saver, extensions));
        }
        return list.OrderByDescending(b => b.PrivateBytes).ToList();
    }

    public static CheckResult CheckBrowsers(IReadOnlyList<BrowserInfo> browsers, MemoryFacts m, ProcessFacts p)
    {
        if (browsers.Count == 0)
            return new CheckResult("browsers", "Browsers", Severity.Healthy, "Not running", "No browser was running during the scan.",
                ["Open your usual tabs and scan again to measure the browser."], "Not applicable: nothing was running.", "Nothing needed.", []);

        var total = browsers.Sum(b => b.PrivateBytes);
        var pct = 100d * total / Math.Max(1, m.TotalBytes);
        var main = browsers[0];
        var rank = p.Groups.ToList().FindIndex(g => g.Name == main.Name) + 1;
        var severity = pct > 35 ? Severity.Warning : Severity.Healthy;

        var evidence = new List<string>
        {
            $"{Fmt.Plural(main.Processes, "process", "processes")} using {Fmt.Gb(main.PrivateBytes)} GB, which is {Fmt.Num(100d * main.PrivateBytes / Math.Max(1, m.TotalBytes))}% of the memory.",
            rank == 1 ? $"{main.Name} was the biggest memory user." : $"{main.Name} was number {rank} by memory, behind {p.Groups[0].Name}.",
        };
        if (main.Extensions is int ext) evidence.Add($"{Fmt.Plural(ext, "extension", "extensions")} in the main profile.");
        if (main.MemorySaver is bool saver) evidence.Add(saver ? "Memory Saver is on." : "Memory Saver is off. Turning it on lets idle tabs release memory.");
        if (main.HardwareAcceleration == false) evidence.Add("Hardware acceleration is off, which moves drawing work to the processor and costs battery.");
        foreach (var other in browsers.Skip(1))
            evidence.Add($"{other.Name} was also running: {Fmt.Gb(other.PrivateBytes)} GB in {Fmt.Plural(other.Processes, "process", "processes")}.");

        var raw = browsers.Select(b =>
            $"{b.Name}: x{b.Processes} · {Fmt.Num(b.PrivateBytes / 1048576d)} MB private · hw accel {Flag(b.HardwareAcceleration)} · memory saver {Flag(b.MemorySaver)} · extensions {(b.Extensions?.ToString() ?? "n/a")}").ToList();

        return new CheckResult("browsers", browsers.Count == 1 ? main.Name : "Browsers", severity,
            $"{Fmt.Gb(total)} GB in {Fmt.Plural(browsers.Sum(b => b.Processes), "process", "processes")}",
            severity == Severity.Healthy
                ? $"{main.Name} was using a normal share of the memory for a browser."
                : $"Browsers were using {Fmt.Num(pct)}% of the memory. Tabs and extensions are the usual cause.",
            evidence, "High for this moment.",
            severity == Severity.Healthy ? "Nothing needed for memory." : "Closing unused tabs and removing extensions you do not use frees the most.",
            raw);
    }

    static string Flag(bool? v) => v == null ? "n/a" : v.Value ? "on" : "off";
}
