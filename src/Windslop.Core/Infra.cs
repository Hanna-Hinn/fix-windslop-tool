using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Xml.Linq;

namespace Windslop.Core;

/// <summary>Formatting that ignores the PC's regional settings, so output reads the same everywhere.</summary>
public static class Fmt
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Num(double v, int decimals = 0) => v.ToString("N" + decimals, Inv);
    public static string Gb(double bytes, int decimals = 1) => (bytes / 1024d / 1024d / 1024d).ToString("F" + decimals, Inv);
    public static string Day(DateTime d) => d.ToString("d MMM", Inv);
    public static string DayYear(DateTime d) => d.ToString("d MMM yyyy", Inv);
    public static string Stamp(DateTime d) => d.ToString("yyyy-MM-dd HH:mm", Inv);
    public static string Hex(long v) => "0x" + v.ToString("X", Inv);

    public static string Duration(int minutes) =>
        minutes < 60 ? $"{minutes} min" : minutes % 60 == 0 ? $"{minutes / 60} h" : $"{minutes / 60} h {minutes % 60} min";

    public static string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{Num(n)} {many}";
}

public sealed record Ev(DateTime Time, int Id, string Provider, IReadOnlyDictionary<string, string> Named, IReadOnlyList<string> Values)
{
    public string Get(string name) => Named.TryGetValue(name, out var v) ? v : "";
    public long GetLong(string name) => ParseLong(Get(name));

    public static long ParseLong(string s)
    {
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return long.TryParse(s.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) ? h : 0;
        return long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) ? d : 0;
    }
}

/// <summary>Read-only access to the Windows event logs. A log that cannot be read yields an empty list.</summary>
public static class EventLogs
{
    public static string Filter(string[] providers, int[] ids, int? days = null, int? maxLevel = null)
    {
        var parts = new List<string>();
        if (providers.Length > 0) parts.Add("(" + string.Join(" or ", providers.Select(p => $"Provider[@Name='{p}']")) + ")");
        if (ids.Length > 0) parts.Add("(" + string.Join(" or ", ids.Select(i => $"EventID={i}")) + ")");
        if (maxLevel is int lvl) parts.Add($"(Level>=1 and Level<={lvl})");
        if (days is int d) parts.Add($"TimeCreated[timediff(@SystemTime) <= {(long)d * 86_400_000L}]");
        return "*[System[" + string.Join(" and ", parts) + "]]";
    }

    public static List<Ev> Query(string log, string xpath, int max = 4000)
    {
        var list = new List<Ev>();
        try
        {
            var query = new EventLogQuery(log, PathType.LogName, xpath) { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            while (list.Count < max && reader.ReadEvent() is { } rec)
            {
                using (rec)
                {
                    var parsed = Parse(rec);
                    if (parsed != null) list.Add(parsed);
                }
            }
        }
        catch (EventLogException) { }
        catch (UnauthorizedAccessException) { }
        return list;
    }

    /// <summary>Walks matching events newest first, handing over only the cheap header fields. Fast enough for thousands of events.</summary>
    public static int Scan(string log, string xpath, int max, Action<string, int, int, DateTime> each)
    {
        var n = 0;
        try
        {
            using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, xpath) { ReverseDirection = true });
            while (n < max && reader.ReadEvent() is { } rec)
            {
                using (rec)
                {
                    if (rec.TimeCreated is not DateTime time) continue;
                    each(rec.ProviderName ?? "", rec.Id, rec.Level ?? 0, time);
                    n++;
                }
            }
        }
        catch (EventLogException) { }
        catch (UnauthorizedAccessException) { }
        return n;
    }

    /// <summary>How many events match, up to a limit. Reads only the headers, so it is much cheaper than <see cref="Query"/>.</summary>
    public static int Count(string log, string xpath, int max = 4000) => Scan(log, xpath, max, (_, _, _, _) => { });

    /// <summary>The text of the newest event from one source and id, squeezed onto one line. Empty when Windows cannot format it.</summary>
    public static string Message(string log, string provider, int id, int maxLength = 240)
    {
        if (provider.Contains('\'')) return "";
        try
        {
            using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, Filter([provider], [id])) { ReverseDirection = true });
            using var rec = reader.ReadEvent();
            // Some messages carry invisible text-direction marks around dates; they are dropped.
            var clean = new string((rec?.FormatDescription() ?? "").Where(c => char.GetUnicodeCategory(c) != UnicodeCategory.Format).ToArray());
            var text = string.Join(" ", clean.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return text.Length > maxLength ? text[..maxLength].TrimEnd() + "..." : text;
        }
        catch (EventLogException) { return ""; }
        catch (UnauthorizedAccessException) { return ""; }
    }

    public static (long SizeBytes, long MaxBytes)? Size(string log)
    {
        try
        {
            using var config = new EventLogConfiguration(log);
            var info = EventLogSession.GlobalSession.GetLogInformation(log, PathType.LogName);
            return (info.FileSize ?? 0, config.MaximumSizeInBytes);
        }
        catch (EventLogException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public static DateTime? OldestRecord(string log)
    {
        try
        {
            using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, "*"));
            using var rec = reader.ReadEvent();
            return rec?.TimeCreated;
        }
        catch (EventLogException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    static Ev? Parse(EventRecord rec)
    {
        if (rec.TimeCreated is not DateTime time) return null;
        var named = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var values = new List<string>();
        try
        {
            var doc = XDocument.Parse(rec.ToXml());
            XNamespace ns = "http://schemas.microsoft.com/win/2004/08/events/event";
            foreach (var data in doc.Descendants(ns + "Data"))
            {
                values.Add(data.Value);
                var name = data.Attribute("Name")?.Value;
                if (!string.IsNullOrEmpty(name)) named[name] = data.Value;
            }
        }
        catch (Exception e) when (e is System.Xml.XmlException or EventLogException) { }
        return new Ev(time, rec.Id, rec.ProviderName ?? "", named, values);
    }
}

/// <summary>Read-only WMI queries. A class or namespace that is missing or denied yields an empty list.</summary>
public static class Wmi
{
    public static List<Dictionary<string, object?>> Query(string wql, string scope = @"root\cimv2")
    {
        var rows = new List<Dictionary<string, object?>>();
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, wql);
            using var results = searcher.Get();
            foreach (ManagementBaseObject obj in results)
            {
                using (obj)
                {
                    var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    foreach (var p in obj.Properties) row[p.Name] = p.Value;
                    rows.Add(row);
                }
            }
        }
        catch (ManagementException) { }
        catch (UnauthorizedAccessException) { }
        catch (COMException) { }
        return rows;
    }

    public static string Str(this Dictionary<string, object?> row, string key) =>
        row.TryGetValue(key, out var v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture)?.Trim() ?? "" : "";

    public static double Dbl(this Dictionary<string, object?> row, string key) =>
        row.TryGetValue(key, out var v) && v != null && double.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : 0;
}

/// <summary>Read-only registry lookups. A key or value that is missing or denied yields null.</summary>
public static class Reg
{
    static T? Read<T>(Microsoft.Win32.RegistryKey hive, string path, Func<Microsoft.Win32.RegistryKey, T?> read)
    {
        try
        {
            using var key = hive.OpenSubKey(path);
            return key == null ? default : read(key);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return default; }
    }

    public static int? Dword(string path, string name, bool currentUser = false) =>
        Read<int?>(currentUser ? Microsoft.Win32.Registry.CurrentUser : Microsoft.Win32.Registry.LocalMachine, path, k => k.GetValue(name) is int v ? v : null);

    public static string? Text(string path, string name, bool currentUser = false) =>
        Read(currentUser ? Microsoft.Win32.Registry.CurrentUser : Microsoft.Win32.Registry.LocalMachine, path, k => k.GetValue(name)?.ToString());

    /// <summary>Whether a value exists, without reading what it holds.</summary>
    public static bool HasValue(string path, string name) =>
        Read<bool?>(Microsoft.Win32.Registry.LocalMachine, path, k => k.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase)) ?? false;

    public static bool KeyExists(string path) => Read<bool?>(Microsoft.Win32.Registry.LocalMachine, path, _ => true) ?? false;
}

public static class Files
{
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> CompanyCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Pulls the executable path out of a service or Run-key command line.</summary>
    public static string ExePath(string commandLine)
    {
        var s = Environment.ExpandEnvironmentVariables(commandLine.Trim());
        if (s.StartsWith('"'))
        {
            var end = s.IndexOf('"', 1);
            return end > 1 ? s[1..end] : s.Trim('"');
        }
        foreach (var ext in new[] { ".exe", ".sys", ".dll" })
        {
            var i = s.IndexOf(ext, StringComparison.OrdinalIgnoreCase);
            if (i > 0) return s[..(i + ext.Length)];
        }
        return s;
    }

    /// <summary>Turns a driver path such as \SystemRoot\System32\drivers\x.sys into a normal path.</summary>
    public static string DriverPath(string raw)
    {
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var s = raw.Trim().Trim('"');
        if (s.StartsWith(@"\??\")) s = s[4..];
        if (s.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) s = Path.Combine(win, s[12..]);
        else if (s.StartsWith(@"System32\", StringComparison.OrdinalIgnoreCase) || s.StartsWith(@"SysWOW64\", StringComparison.OrdinalIgnoreCase)) s = Path.Combine(win, s);
        return s;
    }

    public static string Company(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        return CompanyCache.GetOrAdd(path, static p =>
        {
            try { return File.Exists(p) ? FileVersionInfo.GetVersionInfo(p).CompanyName?.Trim() ?? "" : ""; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return ""; }
        });
    }

    public static bool IsMicrosoft(string company) => company.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);
}

public static class Shell
{
    /// <summary>Runs a built-in Windows command and returns its output. Used only for commands that read.</summary>
    public static (int ExitCode, string Output) Run(string file, string args, int timeoutMs = 20_000)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (p == null) return (-1, "");
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch (InvalidOperationException) { } return (-1, ""); }
            return (p.ExitCode, output.Result);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return (-1, ""); }
    }
}

static partial class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct DevPropKey { public Guid FmtId; public uint Pid; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    public const uint LocatePhantom = 1;

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)]
    public static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)]
    public static extern int CM_Get_DevNode_PropertyW(uint devInst, ref DevPropKey key, out uint type, byte[] buffer, ref uint size, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    [StructLayout(LayoutKind.Sequential)]
    public struct TpmDeviceInfo { public uint StructVersion, TpmVersion, InterfaceType, ImpRevision; }

    public const uint TpmNotFound = 0x8028400F;

    /// <summary>Asks Windows which security chip (TPM) is present. Reads only.</summary>
    [DllImport("tbs.dll")]
    public static extern uint Tbsi_GetDeviceInfo(uint size, out TpmDeviceInfo info);

    [StructLayout(LayoutKind.Sequential)]
    public struct SystemPowerStatus { public byte AcLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }
}
