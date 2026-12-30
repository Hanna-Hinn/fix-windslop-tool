namespace Windslop.Core;

public enum Severity { Healthy, Warning, Critical, NotChecked }

/// <summary>One check, in the shape the UI renders: plain-language fields first, raw evidence for geek mode last.</summary>
public sealed record CheckResult(
    string Id,
    string Title,
    Severity Severity,
    string Metric,
    string Summary,
    IReadOnlyList<string> Evidence,
    string Confidence,
    string Next,
    IReadOnlyList<string> Raw)
{
    /// <summary>Which group the check is listed under: performance, security, device, logs or admin.</summary>
    public string Category { get; init; } = "performance";

    /// <summary>Warnings that come from other checks' findings and must be read before acting on Next.</summary>
    public IReadOnlyList<Caution> Cautions { get; init; } = [];
}

/// <summary>Why the advice of one check is not safe on its own. See is the id of the check the reason comes from.</summary>
public sealed record Caution(string Text, string? See = null);

public sealed record Tile(string Label, string Value, string Sub, Severity Severity);

/// <summary>Key is a stable id for the category, so the UI can keep one colour per category between scans.</summary>
public sealed record BarPoint(string Label, double Value, bool Partial = false, string? Key = null);

/// <summary>Kind is "crash", "range" (Date..EndDate) or "info".</summary>
public sealed record TimelineEvent(DateTime Date, DateTime? EndDate, string Kind, string Text);

public sealed record ShutdownRow(DateTime RebootedAt, string Bugcheck, int SleepInProgress, bool PowerButtonHeld, string LastEvent);

public sealed record BatteryGraph(double DesignWh, double FullWh, double HealthPct, int? Cycles, double? AvgWatts, int? RuntimeMinutes);

public sealed record LoadItem(string Name, string Note);

public sealed record BackgroundGraph(int Processes, int AutoServices, int BootDrivers, IReadOnlyList<LoadItem> Top);

public sealed record MemoryGraph(double TotalGb, double UsedGb, IReadOnlyList<BarPoint> Apps);

public sealed record TimelineGraph(DateTime From, DateTime To, IReadOnlyList<TimelineEvent> Events);

/// <summary>Errors per day in the two main Windows logs.</summary>
public sealed record LogDay(DateTime Date, int System, int Application);

/// <summary>One repeated error: where it comes from, how often, and what it means in plain words when that is known.</summary>
public sealed record LogGroupRow(string Log, string Source, int Id, bool Critical, int Count, DateTime Last, string Hint, string Message);

public sealed record AppFaultRow(string App, int Crashes, int Hangs, DateTime Last);

public sealed record LogsGraph(int Days, IReadOnlyList<LogDay> PerDay, IReadOnlyList<LogGroupRow> Top, IReadOnlyList<AppFaultRow> Apps);

/// <summary>One situation in which the charger was plugged in while the graphics card was away, and how the returns went.</summary>
/// <param name="Quick">Back within a minute.</param>
/// <param name="Late">Back, but later than that.</param>
/// <param name="Never">Not back before the next unplug, sleep or restart.</param>
public sealed record SwitchRow(string Label, int Quick, int Late, int Never);

public sealed record SwitchGraph(string Card, int Days, IReadOnlyList<SwitchRow> Rows, string Note);

public sealed record InfoRow(string Label, string Value);

/// <summary>A titled list of facts about the device, such as "Storage".</summary>
public sealed record InfoGroup(string Title, IReadOnlyList<InfoRow> Rows);

public sealed record Graphs(
    IReadOnlyList<BarPoint> ShutdownsPerMonth,
    string ShutdownsNote,
    IReadOnlyList<BarPoint> BeforeShutdown,
    int BeforeShutdownDays,
    BatteryGraph? Battery,
    MemoryGraph Memory,
    TimelineGraph Graphics,
    BackgroundGraph Background,
    IReadOnlyList<ShutdownRow> ShutdownTable,
    LogsGraph? Logs = null,
    SwitchGraph? Switching = null);

/// <summary>How one probe of the scan itself went: how long it took, and the kind of error when it failed.</summary>
public sealed record ProbeRun(string Id, int Milliseconds, bool Ok, string? Error = null);

public sealed record MachineInfo(string Model, string Cpu, double RamGb, IReadOnlyList<string> Gpus, string Os, string Build, string Bios);

public sealed record ScanResult(
    DateTime ScannedAt,
    bool Elevated,
    double DurationSeconds,
    MachineInfo Machine,
    IReadOnlyList<Tile> Tiles,
    IReadOnlyList<CheckResult> Checks,
    Graphs Graphs,
    IReadOnlyList<InfoGroup>? Device = null,
    string? ToolVersion = null,
    IReadOnlyList<ProbeRun>? Probes = null);
