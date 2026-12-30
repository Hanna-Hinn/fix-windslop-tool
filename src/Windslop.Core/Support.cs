using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace Windslop.Core;

/// <summary>The version people quote in a bug report: the release number plus a short commit id.</summary>
public static class AppVersion
{
    public static string Current { get; } = Short(typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    public static string Short(string? informational)
    {
        if (string.IsNullOrWhiteSpace(informational)) return "unknown";
        var plus = informational.IndexOf('+');
        if (plus < 0) return informational;
        var commit = informational[(plus + 1)..];
        return informational[..plus] + "+" + (commit.Length > 7 ? commit[..7] : commit);
    }
}

public static class ScanOutput
{
    /// <summary>
    /// Writes the scan result to a file. The administrator scan is started by a standard-user process that chooses the
    /// path, so an elevated run only ever creates a new file: it never replaces one that is already there.
    /// </summary>
    public static void Write(string path, string json, bool elevated)
    {
        using var stream = new FileStream(path, elevated ? FileMode.CreateNew : FileMode.Create, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(json);
    }
}

public static class CrashLog
{
    /// <summary>
    /// Writes an unexpected error to a text file on this PC and returns its path, or "" when the file could not be
    /// written. Nothing is sent anywhere: the person decides whether to attach the file to a bug report.
    /// </summary>
    public static string Write(Exception error, string folder, string version, DateTime now)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, $"crash-{now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.txt");
            File.WriteAllText(file, string.Join(Environment.NewLine,
                $"Windslop {version}",
                $"Time: {now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}",
                $"Windows: {Environment.OSVersion.Version} ({RuntimeInformation.OSArchitecture})",
                $".NET: {Environment.Version}",
                "",
                error.ToString(),
                ""));
            return file;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return "";
        }
    }
}
