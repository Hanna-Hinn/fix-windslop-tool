using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace Windslop.Core;

/// <summary>Runs every check and assembles the result the UI shows. Read-only: it never changes a setting.</summary>
public static class Scanner
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        WriteIndented = true,
    };

    public static string ToJson(ScanResult result) => JsonSerializer.Serialize(result, Json);

    /// <summary>Reads a saved scan back. Null when the text is not a scan result.</summary>
    public static ScanResult? FromJson(string json)
    {
        try
        {
            var scan = JsonSerializer.Deserialize<ScanResult>(json, Json);
            return scan?.Checks == null || scan.Machine == null ? null : scan;
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException) { return null; }
    }

    public static string ToolVersion => AppVersion.Current;

    /// <summary>The probes in the order the scan lists them. It no longer is the order they finish in.</summary>
    static readonly string[] ProbeOrder =
    [
        "memory", "shutdowns", "graphics", GpuSwitching.Id, "battery", "background", "network", "disk", "devices", "hardware",
        "security", "firewall", "updates", "platform", "encryption", "accounts", "exposure", "logs",
    ];

    /// <param name="progress">Told what the scan is doing.</param>
    /// <param name="parallel">How many probes may run at the same moment. Left out, the scan picks a number that suits the PC; 1 runs them one after another.</param>
    public static ScanResult Run(Action<string>? progress = null, int? parallel = null)
    {
        var clock = Stopwatch.StartNew();
        var now = DateTime.Now;
        var elevated = Elevated.IsElevated();
        var checks = new List<CheckResult>();
        var run = new ProbeRunner(ProbeOrder, parallel ?? ProbeRunner.DefaultLimit, progress);

        void Add(string category, Func<CheckResult?> build)
        {
            try { if (build() is { } c) checks.Add(c with { Category = category }); }
            catch (Exception e)
            {
                checks.Add(new CheckResult("error", "A check failed", Severity.NotChecked, "Could not be read", "This check failed to run, so it has no result.",
                    [], "Not applicable: nothing was measured.", "Scan again.", [$"{e.GetType().Name}: {e.Message}"])
                { Category = category });
            }
        }
        const string performance = "performance", security = "security", device = "device", logsGroup = "logs";
        var systemDrive = (Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? @"C:\").TrimEnd('\\');

        // Processor use is sampled first and alone, before the other probes add load of their own.
        var procs = run.Step("Measuring running programs", performance, "memory", "Memory", () => Processes.Probe()) ?? new ProcessFacts(0, []);
        var memory = Processes.ProbeMemory();

        // The rest only read, and do not depend on each other, so they run side by side. The exception is the graphics
        // chain: the graphics check needs the crashes from the shutdown history, and the switching history needs the cards.
        var chainTask = ProbeRunner.Start(() =>
        {
            var history = run.Step("Reading shutdown history", performance, "shutdowns", "Shutdowns", Shutdowns.Probe) ?? new ShutdownFacts(null, [], [], [], []);
            var cards = run.Step("Checking graphics cards", performance, "graphics", "Graphics", () => Graphics.Probe(history.Bugchecks));
            var switches = cards == null ? null : run.Step("Reading the graphics card's history", performance, GpuSwitching.Id, "Graphics card switching", () =>
            {
                var facts = GpuSwitching.Probe(cards);
                return new Switching(facts, GpuSwitching.Analyze(facts));
            });
            return (history, cards, switches);
        });
        var batteryTask = run.Start("Reading the battery", device, "battery", "Battery", () => new Box<BatteryFacts?>(Battery.Probe()));
        var backgroundTask = run.Start("Counting background software", performance, "background", "Background load", () => Background.Probe(procs));
        var networkTask = run.Start("Checking network ports", performance, "network", "Network ports", Network.Probe);
        var diskTask = run.Start("Checking drives", device, "disk", "Disk", Disk.Probe);
        var devicesTask = run.Start("Listing devices", device, "devices", "Devices and drivers", Devices.Probe);
        var hardwareTask = run.Start("Reading hardware errors", device, "hardware", "Hardware errors", Hardware.Probe);
        var antivirusTask = run.Start("Checking antivirus", security, "security", "Antivirus", Security.Probe);
        var firewallTask = run.Start("Checking the firewall", security, "firewall", "Firewall", Firewall.Probe);
        var updatesTask = run.Start("Reading update history", security, "updates", "Windows updates", Updates.Probe);
        var platformTask = run.Start("Checking boot and system protection", security, "platform", "Boot and system protection", Platform.Probe);
        var encryptionTask = run.Start("Checking drive encryption", security, "encryption", "Drive encryption", () => new Box<int?>(Encryption.Probe(systemDrive)));
        var accountsTask = run.Start("Checking accounts", security, "accounts", "Accounts and sign-in", Accounts.Probe);
        var exposureTask = run.Start("Checking remote access", security, "exposure", "Remote access and open ports", Exposure.Probe);
        var logsTask = run.Start("Reviewing the Windows logs", logsGroup, "logs", "Windows logs", () => Logs.Probe(now));
        // Not probes with a result of their own, but they wait on Windows too: the administrator readings and the PC's name plate.
        var adminTask = ProbeRunner.Start(() => Elevated.Check(elevated));
        var plateTask = ProbeRunner.Start(NamePlate);

        var (shutdowns, graphics, switching) = chainTask.GetAwaiter().GetResult();
        var battery = batteryTask.GetAwaiter().GetResult()?.Value;
        var background = backgroundTask.GetAwaiter().GetResult();
        var network = networkTask.GetAwaiter().GetResult();
        var disk = diskTask.GetAwaiter().GetResult();
        var devices = devicesTask.GetAwaiter().GetResult();
        var hardware = hardwareTask.GetAwaiter().GetResult();
        var antivirus = antivirusTask.GetAwaiter().GetResult();
        var firewall = firewallTask.GetAwaiter().GetResult();
        var updates = updatesTask.GetAwaiter().GetResult();
        var platform = platformTask.GetAwaiter().GetResult();
        var encryption = encryptionTask.GetAwaiter().GetResult();
        var accounts = accountsTask.GetAwaiter().GetResult();
        var exposure = exposureTask.GetAwaiter().GetResult();
        var logs = logsTask.GetAwaiter().GetResult();
        try { adminTask.Wait(); } catch (AggregateException) { } // reported below, as a check that failed
        var plate = plateTask.GetAwaiter().GetResult();
        progress?.Invoke("Putting the results together");

        checks.AddRange(run.Failures);
        Add(performance, () => Shutdowns.Check(shutdowns, now));
        // A card that is overdue on the charger is the switching check's finding, so the graphics check does not also call it missing.
        CheckResult? switchCheck = null;
        Add(performance, () => switchCheck = switching == null ? null : GpuSwitching.Check(switching.Facts, switching.Stats, now));
        Add(performance, () => graphics == null ? null : Graphics.Check(graphics, now, switchedOff: switchCheck?.Title == GpuSwitching.StuckTitle));
        Add(performance, () => network == null ? null : Network.Check(network, now));
        Add(performance, () => background == null ? null : Background.Check(background));
        Add(performance, () => Processes.CheckMemory(memory, procs));
        Add(performance, () => Processes.CheckBrowsers(Processes.ProbeBrowsers(procs), memory, procs));

        Add(security, () => antivirus == null || background == null ? null : Security.Check(antivirus, background));
        Add(security, () => firewall == null ? null : Firewall.Check(firewall));
        Add(security, () => updates == null ? null : Updates.Check(updates, now));
        Add(security, () => platform == null ? null : Platform.Check(platform));
        Add(security, () => encryption == null ? null : Encryption.Check(encryption.Value, systemDrive, portable: battery != null));
        Add(security, () => accounts == null ? null : Accounts.Check(accounts));
        Add(security, () => exposure == null ? null : Exposure.Check(exposure));

        Add(device, () => battery == null ? null : Battery.Check(battery));
        Add(device, () => disk == null ? null : Disk.Check(disk));
        Add(device, () => devices == null ? null : Devices.Check(devices));
        Add(device, () => hardware == null ? null : Hardware.Check(hardware));

        Add(logsGroup, () => logs == null ? null : Logs.Check(logs, now));
        Add(logsGroup, () => logs == null ? null : Logs.CheckApps(logs));

        Add("admin", () => adminTask.GetAwaiter().GetResult());

        // Advice is written per check; this is where one check's finding gets to put a caution on another's advice.
        checks = CrossChecks.Apply(checks, new CrossFacts(systemDrive, encryption?.Value, platform, hardware));

        var ordered = checks.OrderBy(c => c.Severity switch { Severity.Critical => 0, Severity.Warning => 1, Severity.Healthy => 2, _ => 3 }).ToList();
        var graphs = new Graphs(
            Shutdowns.PerMonth(shutdowns, now),
            shutdowns.LogStart is DateTime start && start > now.AddMonths(-5) ? $"The log starts on {Fmt.Day(start)}, so the first month is partial." : "",
            Shutdowns.BeforeShutdown(shutdowns, now, 60), 60,
            battery == null ? null : Battery.Graph(battery),
            Processes.Graph(memory, procs),
            graphics == null ? new TimelineGraph(now.AddDays(-120), now, []) : Graphics.Timeline(graphics, now, shutdowns.LogStart),
            background == null ? new BackgroundGraph(procs.ProcessCount, 0, 0, []) : Background.Graph(background),
            Shutdowns.Table(shutdowns, 8),
            logs == null ? null : Logs.Graph(logs),
            switching == null ? null : GpuSwitching.Graph(switching.Facts, switching.Stats, now));

        var machine = Machine(plate, memory, graphics);
        var deviceInfo = devices == null ? null : Devices.Info(devices, machine, graphics, disk, now);
        return new ScanResult(now, elevated, Math.Round(clock.Elapsed.TotalSeconds, 1), machine, Tiles(ordered, shutdowns, battery, memory, disk, now), ordered, graphs, deviceInfo, ToolVersion, run.Runs);
    }

    sealed record Box<T>(T Value);
    sealed record Switching(SwitchFacts Facts, SwitchStats Stats);

    static List<Tile> Tiles(List<CheckResult> checks, ShutdownFacts s, BatteryFacts? b, MemoryFacts m, DiskFacts? d, DateTime now)
    {
        Severity Sev(string id) => checks.FirstOrDefault(c => c.Id == id)?.Severity ?? Severity.NotChecked;
        var tiles = new List<Tile>();

        var in30 = s.Shutdowns.Count(x => x.Time >= now.AddDays(-30));
        tiles.Add(new Tile("Forced shutdowns", Fmt.Num(s.Shutdowns.Count),
            (s.LogStart is DateTime start ? $"since {Fmt.DayYear(start)} · " : "") + $"{in30} in the last 30 days", Sev("shutdowns")));

        if (checks.FirstOrDefault(c => c.Id == GpuSwitching.Id && c.Title == GpuSwitching.StuckTitle) is { } stuck)
            tiles.Add(new Tile("Graphics card", "Switched off", stuck.Metric, stuck.Severity));
        else if (checks.FirstOrDefault(c => c.Id == "graphics") is { } g)
            tiles.Add(new Tile("Graphics card", g.Title == "Graphics card not detected" ? "Not detected" : g.Severity == Severity.Healthy ? "Working" : "Crashing", g.Metric, g.Severity));

        if (b != null)
        {
            var watts = Battery.AvgWatts(b);
            tiles.Add(new Tile("Battery runtime per charge", b.RuntimeMinutes is int rt ? Fmt.Duration(rt) : "No estimate",
                (watts is double w ? $"about {Fmt.Num(w)} W average · " : "") + $"battery health {Fmt.Num(Battery.HealthPct(b), 1)}%", Sev("battery")));
        }
        else if (d?.Volumes.FirstOrDefault(v => v.IsSystem) is { } sys)
        {
            tiles.Add(new Tile($"Free space on {sys.Letter}", $"{Fmt.Gb(sys.FreeBytes, 0)} GB", $"of {Fmt.Gb(sys.SizeBytes, 0)} GB", Sev("disk")));
        }

        tiles.Add(new Tile("Memory in use", $"{Fmt.Gb(m.TotalBytes - m.AvailableBytes)} GB", $"of {Fmt.Gb(m.TotalBytes)} GB · {Fmt.Gb(m.AvailableBytes)} GB free", Sev("memory")));
        return tiles;
    }

    sealed record Plate(string Model, string Cpu, string Os, string Build, string Bios);

    /// <summary>What the PC says it is: maker and model, processor, Windows version, firmware version.</summary>
    static Plate NamePlate()
    {
        var cs = Wmi.Query("SELECT Manufacturer, Model, SystemFamily FROM Win32_ComputerSystem").FirstOrDefault() ?? [];
        var family = cs.Str("SystemFamily");
        var model = family is "" or "To be filled by O.E.M." or "Default string" ? cs.Str("Model") : family;
        var cpu = Wmi.Query("SELECT Name FROM Win32_Processor").FirstOrDefault()?.Str("Name") ?? "";
        var os = Wmi.Query("SELECT Caption FROM Win32_OperatingSystem").FirstOrDefault()?.Str("Caption").Replace("Microsoft ", "") ?? "Windows";
        var bios = Wmi.Query("SELECT SMBIOSBIOSVersion FROM Win32_BIOS").FirstOrDefault()?.Str("SMBIOSBIOSVersion") ?? "";
        string display = "", build = "";
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            display = key?.GetValue("DisplayVersion") as string ?? "";
            build = $"{key?.GetValue("CurrentBuild")}.{key?.GetValue("UBR")}";
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException) { }
        return new Plate($"{cs.Str("Manufacturer")} {model}".Trim(), cpu, $"{os} {display}".Trim(), build, bios);
    }

    static MachineInfo Machine(Plate plate, MemoryFacts memory, GraphicsFacts? graphics)
    {
        var gpus = graphics?.Adapters.Select(a => a.Name).Distinct().ToList() ?? [];
        return new MachineInfo(plate.Model, plate.Cpu, Math.Round(memory.TotalBytes / 1073741824d, 1), gpus, plate.Os, plate.Build, plate.Bios);
    }
}
