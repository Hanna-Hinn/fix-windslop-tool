using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Windslop.Core;

public sealed record BatteryFacts(string Name, double DesignMwh, double FullMwh, int? Cycles, int? RuntimeMinutes);

/// <summary>Battery wear and runtime, read from the report Windows itself produces (powercfg /batteryreport).</summary>
public static class Battery
{
    /// <summary>Returns null on a PC without a battery.</summary>
    public static BatteryFacts? Probe()
    {
        Native.GetSystemPowerStatus(out var status);
        if ((status.BatteryFlag & 128) != 0) return null; // 128 = no system battery

        // powercfg can only write its report to a file. It goes to the temp folder and is deleted straight away.
        var path = Path.Combine(Path.GetTempPath(), $"windslop-battery-{Guid.NewGuid():N}.xml");
        try
        {
            var (exit, _) = Shell.Run("powercfg.exe", $"/batteryreport /xml /output \"{path}\" /duration 1");
            return exit == 0 && File.Exists(path) ? Parse(File.ReadAllText(path)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        finally
        {
            try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public static BatteryFacts? Parse(string xml)
    {
        XDocument doc;
        try { doc = XDocument.Parse(xml); }
        catch (XmlException) { return null; }
        XNamespace ns = "http://schemas.microsoft.com/battery/2012";
        var battery = doc.Descendants(ns + "Battery").FirstOrDefault();
        if (battery == null) return null;

        double Num(string name) => double.TryParse(battery.Element(ns + name)?.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0;
        var design = Num("DesignCapacity");
        var full = Num("FullChargeCapacity");
        if (design <= 0 || full <= 0) return null;

        int? cycles = (int)Num("CycleCount") is > 0 and var c ? c : null;
        int? runtime = null;
        var active = doc.Descendants(ns + "RuntimeEstimates").Elements(ns + "FullChargeCapacity").Elements(ns + "ActiveRuntime").FirstOrDefault()?.Value;
        if (!string.IsNullOrEmpty(active))
        {
            try { if (XmlConvert.ToTimeSpan(active).TotalMinutes is > 0 and var m) runtime = (int)Math.Round(m); }
            catch (FormatException) { }
        }
        return new BatteryFacts(battery.Element(ns + "Id")?.Value ?? "", design, full, cycles, runtime);
    }

    public static double HealthPct(BatteryFacts f) => Math.Round(100 * f.FullMwh / f.DesignMwh, 1);

    public static double? AvgWatts(BatteryFacts f) =>
        f.RuntimeMinutes is int m && m > 0 ? Math.Round(f.FullMwh / 1000 / (m / 60d), 0) : null;

    public static BatteryGraph Graph(BatteryFacts f) =>
        new(Math.Round(f.DesignMwh / 1000, 1), Math.Round(f.FullMwh / 1000, 1), HealthPct(f), f.Cycles, AvgWatts(f), f.RuntimeMinutes);

    public static CheckResult Check(BatteryFacts f)
    {
        var health = HealthPct(f);
        var watts = AvgWatts(f);
        var shortRuntime = f.RuntimeMinutes is int m && m < 120;
        var severity = health < 50 ? Severity.Critical : health < 70 || shortRuntime ? Severity.Warning : Severity.Healthy;
        var fullWh = Fmt.Num(f.FullMwh / 1000, 1);
        var designWh = Fmt.Num(f.DesignMwh / 1000, 1);

        var evidence = new List<string>
        {
            $"A full charge holds {fullWh} Wh of the original {designWh} Wh ({Fmt.Num(health, 1)}%)" + (f.Cycles is int c ? $" after {Fmt.Num(c)} charge cycles." : "."),
        };
        if (f.RuntimeMinutes is int rt)
            evidence.Add($"Windows estimates {Fmt.Duration(rt)} from a full charge" + (watts is double w ? $", about {Fmt.Num(w)} W on average." : "."));
        else
            evidence.Add("Windows has no runtime estimate yet. It needs some time on battery to build one.");

        var raw = new List<string>
        {
            $"powercfg /batteryreport /xml · battery id {f.Name}",
            $"DesignCapacity {Fmt.Num(f.DesignMwh)} mWh · FullChargeCapacity {Fmt.Num(f.FullMwh)} mWh · CycleCount {(f.Cycles?.ToString(CultureInfo.InvariantCulture) ?? "n/a")}",
            $"ActiveRuntime at full charge: {(f.RuntimeMinutes is int r ? r + " min" : "n/a")}",
        };

        if (health < 70)
            return new CheckResult("battery", "Battery is worn", severity, $"{Fmt.Num(health, 0)}% of original capacity",
                "The battery holds much less than when it was new, so every charge runs out sooner.", evidence,
                "High.", "Only a new battery restores capacity. Lowering the power draw still helps.", raw);

        if (shortRuntime)
            return new CheckResult("battery", "Battery drains fast", severity, $"{Fmt.Duration(f.RuntimeMinutes!.Value)} per charge",
                "The battery itself is in good shape. It runs down fast because the PC draws a lot of power even for light work.", evidence,
                "High for the numbers. What draws the power is not measured yet.",
                "An administrator scan can produce a power report by app and device.", raw);

        return new CheckResult("battery", "Battery", severity,
            f.RuntimeMinutes is int ok ? $"{Fmt.Duration(ok)} per charge" : $"{Fmt.Num(health, 0)}% of original capacity",
            "The battery is in good shape.", evidence, "High.", "Nothing needed.", raw);
    }
}
