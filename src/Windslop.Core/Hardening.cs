using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Claims;
using System.Security.Principal;
using System.Text.RegularExpressions;

namespace Windslop.Core;

// Security checks beyond the antivirus. Each probe only reads settings; each check is a pure function of what was read.

public sealed record FirewallFacts(bool? Domain, bool? Private, bool? Public, bool? ServiceRunning, IReadOnlyList<string> ThirdParty);

public static class Firewall
{
    public static FirewallFacts Probe()
    {
        // A setting pushed by an organisation's policy wins over the local one.
        static bool? Profile(string name) =>
            (Reg.Dword($@"SOFTWARE\Policies\Microsoft\WindowsFirewall\{name}", "EnableFirewall")
             ?? Reg.Dword($@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\{name}", "EnableFirewall")) is int v ? v != 0 : null;

        var service = Wmi.Query("SELECT State FROM Win32_Service WHERE Name='mpssvc'").FirstOrDefault()?.Str("State");
        var thirdParty = Wmi.Query("SELECT displayName, productState FROM FirewallProduct", @"root\SecurityCenter2")
            .Where(r => (((long)r.Dbl("productState") >> 8) & 0x10) != 0).Select(r => r.Str("displayName")).Where(n => n != "").ToList();
        return new FirewallFacts(Profile("DomainProfile"), Profile("StandardProfile"), Profile("PublicProfile"),
            string.IsNullOrEmpty(service) ? null : service == "Running", thirdParty);
    }

    public static CheckResult Check(FirewallFacts f)
    {
        string State(bool? on) => on switch { true => "on", false => "off", _ => "unknown" };
        var raw = new List<string>
        {
            $"EnableFirewall: Domain {State(f.Domain)} · Private {State(f.Private)} · Public {State(f.Public)}",
            $"Windows Defender Firewall service (mpssvc): {f.ServiceRunning switch { true => "running", false => "not running", _ => "unknown" }}",
        };
        if (f.ThirdParty.Count > 0) raw.Add("SecurityCenter2 FirewallProduct (on): " + string.Join(", ", f.ThirdParty));

        if (f.Domain == null && f.Private == null && f.Public == null)
            return new CheckResult("firewall", "Firewall", Severity.NotChecked, "Could not be read", "The firewall settings could not be read.",
                [], "Not applicable: nothing was measured.", "Check Windows Security by hand.", raw);

        if (f.ThirdParty.Count > 0)
            return new CheckResult("firewall", "Firewall", Severity.Healthy, $"{f.ThirdParty[0]} is on",
                $"{f.ThirdParty[0]} manages the firewall on this PC.", [$"{f.ThirdParty[0]} reports its firewall as switched on."],
                "High. This is what the product reports to Windows.", "Nothing needed.", raw);

        var off = new List<string>();
        if (f.ServiceRunning == false) off.AddRange(["public networks", "private networks", "work networks"]);
        else
        {
            if (f.Public == false) off.Add("public networks");
            if (f.Private == false) off.Add("private networks");
            if (f.Domain == false) off.Add("work networks");
        }
        if (off.Count == 0)
            return new CheckResult("firewall", "Firewall", Severity.Healthy, "On for every network type",
                "The Windows firewall is on, so other devices on the network cannot reach this PC unless a rule allows it.",
                ["On for public, private and work networks."], "High.", "Nothing needed.", raw);

        var publicOff = off.Contains("public networks");
        return new CheckResult("firewall", "Firewall is off", publicOff ? Severity.Critical : Severity.Warning, $"Off for {string.Join(", ", off)}",
            "The Windows firewall is switched off for some networks. Other devices on those networks can reach programs on this PC directly.",
            [
                f.ServiceRunning == false ? "The firewall service is not running." : $"Off for {string.Join(" and ", off)}.",
                publicOff ? "Public networks include cafe, hotel and airport Wi-Fi, where this matters most." : "It is still on for public networks.",
            ],
            "High.", "Turn it on in Windows Security, under Firewall and network protection. A later step can offer this.", raw);
    }
}

public sealed record FailedUpdate(string Title, int Count);
public sealed record UpdateFacts(DateTime? LastInstall, DateTime? LastWindowsUpdate, int Failures30, IReadOnlyList<FailedUpdate> Failed, bool RestartPending, int Build);

public static partial class Updates
{
    [GeneratedRegex(@"KB\d{6,8}")]
    private static partial Regex Kb();

    /// <summary>A numbered Windows update, as opposed to an antivirus definition or a Store app.</summary>
    public static bool IsWindowsUpdate(string title) => Kb().IsMatch(title) && !title.Contains("KB2267602", StringComparison.OrdinalIgnoreCase);

    public static UpdateFacts Probe()
    {
        const string source = "Microsoft-Windows-WindowsUpdateClient";
        var installed = EventLogs.Query("System", EventLogs.Filter([source], [19], days: 180), max: 3000);
        var failed = EventLogs.Query("System", EventLogs.Filter([source], [20], days: 30), max: 1000);
        var failures = failed.GroupBy(e => e.Get("updateTitle")).Where(g => g.Key != "")
            .Select(g => new FailedUpdate(g.Key, g.Count())).OrderByDescending(x => x.Count).Take(3).ToList();
        var windows = installed.Where(e => IsWindowsUpdate(e.Get("updateTitle"))).Select(e => (DateTime?)e.Time).Max();
        var pending = Reg.KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired")
            || Reg.KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
        _ = int.TryParse(Reg.Text(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuild"), out var build);
        return new UpdateFacts(installed.Count > 0 ? installed.Max(e => e.Time) : null, windows, failed.Count, failures, pending, build);
    }

    public static CheckResult Check(UpdateFacts f, DateTime now)
    {
        var raw = new List<string>
        {
            $"WindowsUpdateClient 19 (installed): last {(f.LastInstall is DateTime a ? Fmt.Stamp(a) : "none in 180 d")} · last KB update {(f.LastWindowsUpdate is DateTime b ? Fmt.Stamp(b) : "none in 180 d")}",
            $"WindowsUpdateClient 20 (failed, 30 d): {f.Failures30}" + (f.Failed.Count > 0 ? " · " + string.Join(" · ", f.Failed.Select(x => $"{x.Title} x{x.Count}")) : ""),
            $"Restart pending: {(f.RestartPending ? "yes" : "no")} · build {f.Build}",
        };
        if (f.LastInstall == null && f.Failures30 == 0)
            return new CheckResult("updates", "Windows updates", Severity.NotChecked, "No update history found",
                "The log holds no record of updates, so their state is unknown.", ["No update events in the System log."],
                "Not applicable: nothing was measured.", "Check Windows Update by hand.", raw);

        var windows10 = f.Build is >= 10240 and < 22000;
        var last = f.LastWindowsUpdate ?? f.LastInstall;
        var age = last is DateTime t ? (int)(now - t).TotalDays : (int?)null;
        var stale = age is null or > 60;
        var failing = f.Failures30 >= 10;
        var severity = windows10 || stale || failing ? Severity.Warning : Severity.Healthy;

        var evidence = new List<string>();
        if (windows10) evidence.Add("This is Windows 10. Microsoft stopped its free security updates on 14 October 2025.");
        evidence.Add(last is DateTime l
            ? $"The last Windows update was installed on {Fmt.DayYear(l)}, {(age == 0 ? "today" : Fmt.Plural(age ?? 0, "day", "days") + " ago")}."
            : "No Windows update was installed in the last 180 days.");
        if (f.Failures30 > 0)
            evidence.Add($"{Fmt.Plural(f.Failures30, "update failed", "update installs failed")} in 30 days" + (f.Failed.Count > 0 ? $", most often: {f.Failed[0].Title} ({Fmt.Plural(f.Failed[0].Count, "time", "times")})." : "."));
        if (f.RestartPending) evidence.Add("A restart is waiting to finish installing updates.");

        var title = windows10 ? "Windows 10 is out of support" : stale ? "Windows updates are behind" : failing ? "Updates keep failing" : "Windows updates";
        return new CheckResult("updates", title, severity,
            age is int d ? (d == 0 ? "Last update today" : $"Last update {Fmt.Plural(d, "day", "days")} ago") : "No recent update",
            severity == Severity.Healthy ? "Windows is receiving and installing updates."
                : windows10 ? "This version of Windows no longer gets security fixes unless it is enrolled in the paid or extended programme."
                : stale ? "Windows has not installed an update for a long time, so known security holes stay open."
                : "Windows keeps trying and failing to install updates. Each retry costs time, battery and network.",
            evidence, "High for the dates and counts, which come from the Windows log.",
            severity == Severity.Healthy ? (f.RestartPending ? "Restart when convenient." : "Nothing needed.")
                : failing ? "A later step can offer to reset the updates that fail." : "Open Windows Update and install what is offered.", raw);
    }
}

public sealed record PlatformFacts(bool? SecureBoot, int? TpmVersion, bool? MemoryIntegrity, bool? Uac, int? UacPrompt, bool? LsaProtection);

/// <summary>Protections built into the PC's firmware and the Windows core.</summary>
public static class Platform
{
    public static PlatformFacts Probe()
    {
        static bool? Flag(string path, string name) => Reg.Dword(path, name) is int v ? v != 0 : null;
        int? tpm = null;
        try
        {
            var code = Native.Tbsi_GetDeviceInfo((uint)Marshal.SizeOf<Native.TpmDeviceInfo>(), out var info);
            tpm = code == 0 ? (int)info.TpmVersion : code == Native.TpmNotFound ? 0 : null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }

        return new PlatformFacts(
            Flag(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled"),
            tpm,
            Flag(@"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled"),
            Flag(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA"),
            Reg.Dword(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "ConsentPromptBehaviorAdmin"),
            Flag(@"SYSTEM\CurrentControlSet\Control\Lsa", "RunAsPPL"));
    }

    public static CheckResult Check(PlatformFacts f)
    {
        var uacSilent = f.Uac == true && f.UacPrompt == 0;
        var evidence = new List<string>
        {
            f.SecureBoot switch
            {
                true => "Secure Boot is on: only trusted software can start before Windows does.",
                false => "Secure Boot is off, so software that loads before Windows is not checked.",
                _ => "Secure Boot state is not reported. PCs that start in the older BIOS mode do not have it.",
            },
            f.TpmVersion switch
            {
                0 => "No security chip (TPM) was found. Drive encryption and Windows Hello rely on it.",
                1 => "The security chip is the older TPM 1.2.",
                2 => "A TPM 2.0 security chip is present.",
                _ => "The security chip (TPM) could not be queried.",
            },
            f.Uac switch
            {
                false => "User Account Control is off, so any program can make system-wide changes without asking.",
                true when uacSilent => "User Account Control is set to never ask, so programs can make system-wide changes silently.",
                true => "User Account Control is on: system-wide changes need your approval.",
                _ => "User Account Control state could not be read.",
            },
            f.MemoryIntegrity switch
            {
                true => "Memory integrity is on: Windows blocks drivers that try to tamper with its core.",
                _ => "Memory integrity is off. Some games and older drivers require that.",
            },
            f.LsaProtection == true ? "Sign-in secrets are protected from other programs." : "Extra protection for sign-in secrets (LSA protection) is off.",
        };
        var raw = new List<string>
        {
            $"UEFISecureBootEnabled: {Show(f.SecureBoot)} · Tbsi_GetDeviceInfo tpmVersion: {f.TpmVersion?.ToString() ?? "n/a"}",
            $"EnableLUA: {Show(f.Uac)} · ConsentPromptBehaviorAdmin: {f.UacPrompt?.ToString() ?? "n/a"}",
            $"HypervisorEnforcedCodeIntegrity Enabled: {Show(f.MemoryIntegrity)} · Lsa RunAsPPL: {Show(f.LsaProtection)}",
        };

        var title = f.Uac == false ? "User Account Control is off"
            : f.SecureBoot == false ? "Secure Boot is off"
            : f.TpmVersion == 0 ? "No security chip (TPM)"
            : uacSilent ? "User Account Control never asks" : "Boot and system protection";
        var severity = f.Uac == false ? Severity.Critical : f.SecureBoot == false || f.TpmVersion == 0 || uacSilent ? Severity.Warning : Severity.Healthy;
        var off = new[] { f.SecureBoot == false, f.TpmVersion == 0, f.Uac == false || uacSilent, f.MemoryIntegrity != true, f.LsaProtection != true }.Count(x => x);

        return new CheckResult("platform", title, severity, off == 0 ? "All 5 protections on" : $"{off} of 5 protections off",
            severity == Severity.Healthy
                ? "The protections built into the firmware and the Windows core are in place."
                : "One of the protections built into the firmware or the Windows core is switched off.",
            evidence, "High. These are settings, read directly.",
            f.Uac == false || uacSilent ? "Turn User Account Control back on in Control Panel. A later step can offer this."
                : f.SecureBoot == false ? "Secure Boot is switched on in the PC's firmware (BIOS) settings, not in Windows. A later step can guide you through it."
                : "Nothing needed.", raw);

        static string Show(bool? v) => v switch { true => "1", false => "0", _ => "n/a" };
    }
}

/// <summary>Whether the system drive is encrypted, as Windows Explorer reports it.</summary>
public static class Encryption
{
    public static int? Probe(string drive)
    {
        try
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type == null) return null;
            dynamic shell = Activator.CreateInstance(type)!;
            try
            {
                object? value = shell.NameSpace(drive)?.Self.ExtendedProperty("System.Volume.BitLockerProtection");
                return value == null ? null : Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }
        catch (Exception e) when (e is COMException or InvalidCastException or FormatException or MissingMethodException
            or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or System.Reflection.TargetInvocationException)
        { return null; }
    }

    /// <param name="state">System.Volume.BitLockerProtection: 1 on, 2 off, 3 encrypting, 4 decrypting, 5 suspended, 6 on and locked.</param>
    public static CheckResult Check(int? state, string drive, bool portable)
    {
        var raw = new List<string> { $"System.Volume.BitLockerProtection for {drive}: {state?.ToString() ?? "n/a"}" };
        CheckResult Result(string title, Severity severity, string metric, string summary, string line, string next) =>
            new("encryption", title, severity, metric, summary, [line], "High. This is the state Windows itself shows for the drive.", next, raw);

        return state switch
        {
            1 or 6 => Result("Drive encryption", Severity.Healthy, "On", $"Drive {drive} is encrypted. If the PC is lost or stolen, the files cannot be read without signing in.",
                $"Drive {drive} is protected by BitLocker or device encryption.", "Nothing needed. Keep the recovery key somewhere safe."),
            3 => Result("Drive encryption", Severity.Healthy, "Encrypting", $"Drive {drive} is being encrypted right now.", "Encryption is in progress.", "Nothing needed."),
            5 => Result("Drive encryption is paused", Severity.Warning, "Suspended", $"Encryption on drive {drive} is suspended, so the drive is readable without the key until it is resumed.",
                "Protection is suspended. Windows does this during some updates and normally resumes after a restart.", "Restart the PC. If it stays suspended, resume it in the BitLocker settings."),
            2 or 4 when portable => Result("Drive is not encrypted", Severity.Warning, "Off", $"Drive {drive} is not encrypted. Anyone who gets hold of this laptop can read its files by removing the drive, without a password.",
                state == 4 ? "The drive is being decrypted." : "Neither BitLocker nor device encryption is on.", "Turn on device encryption or BitLocker in Windows Settings. A later step can guide you through it."),
            2 or 4 => Result("Drive encryption", Severity.Healthy, "Off", $"Drive {drive} is not encrypted. That matters less for a PC that stays at home, but the files are readable by anyone who takes the drive.",
                "Neither BitLocker nor device encryption is on.", "Optional: turn on BitLocker in Windows Settings."),
            _ => new CheckResult("encryption", "Drive encryption", Severity.NotChecked, "Could not be read", "Windows did not report whether the drive is encrypted.",
                [], "Not applicable: nothing was measured.", "Check the BitLocker settings by hand.", raw),
        };
    }
}

public sealed record AccountFacts(bool Readable, int EnabledAccounts, bool GuestEnabled, bool BuiltInAdminEnabled, int PasswordOptional, bool AutoSignIn, bool AutoSignInPasswordStored, bool CurrentIsAdmin);

public static class Accounts
{
    const string Winlogon = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon";

    public static AccountFacts Probe()
    {
        var rows = Wmi.Query("SELECT SID, Disabled, PasswordRequired FROM Win32_UserAccount WHERE LocalAccount=True");
        static bool Enabled(Dictionary<string, object?> r) => !r.Str("Disabled").Equals("True", StringComparison.OrdinalIgnoreCase);
        // -500 is the built-in Administrator, -501 Guest; -503 and -504 are accounts Windows keeps for itself.
        var people = rows.Where(r => !r.Str("SID").EndsWith("-503") && !r.Str("SID").EndsWith("-504")).ToList();

        var isAdmin = false;
        try
        {
            const string admins = "S-1-5-32-544";
            using var me = WindowsIdentity.GetCurrent();
            // With User Account Control on, an administrator's everyday token carries the group as "deny only".
            isAdmin = (me.Groups?.Any(g => g.Value == admins) ?? false) || me.Claims.Any(c => c.Type == ClaimTypes.DenyOnlySid && c.Value == admins);
        }
        catch (System.Security.SecurityException) { }

        return new AccountFacts(rows.Count > 0,
            people.Count(Enabled),
            people.Any(r => r.Str("SID").EndsWith("-501") && Enabled(r)),
            people.Any(r => r.Str("SID").EndsWith("-500") && Enabled(r)),
            people.Count(r => Enabled(r) && r.Str("PasswordRequired").Equals("False", StringComparison.OrdinalIgnoreCase)),
            Reg.Text(Winlogon, "AutoAdminLogon") == "1",
            Reg.HasValue(Winlogon, "DefaultPassword"),
            isAdmin);
    }

    public static CheckResult Check(AccountFacts f)
    {
        var raw = new List<string>
        {
            $"Win32_UserAccount (local, enabled): {f.EnabledAccounts} · Guest enabled: {f.GuestEnabled} · built-in Administrator enabled: {f.BuiltInAdminEnabled}",
            $"PasswordRequired=False on enabled accounts: {f.PasswordOptional}",
            $"Winlogon AutoAdminLogon: {(f.AutoSignIn ? 1 : 0)} · DefaultPassword value present: {f.AutoSignInPasswordStored}",
            $"Current user in BUILTIN\\Administrators: {f.CurrentIsAdmin}",
        };
        if (!f.Readable)
            return new CheckResult("accounts", "Accounts and sign-in", Severity.NotChecked, "Could not be read", "The list of accounts on this PC could not be read.",
                [], "Not applicable: nothing was measured.", "Check the accounts in Windows Settings by hand.", raw);

        var storedPassword = f.AutoSignIn && f.AutoSignInPasswordStored;
        var issues = new List<string>();
        if (storedPassword) issues.Add("Windows signs in automatically, and the password is stored on the PC where other programs can read it.");
        if (f.GuestEnabled) issues.Add("The Guest account is switched on, so anyone can sign in without a password.");
        if (f.BuiltInAdminEnabled) issues.Add("The built-in Administrator account is switched on. It is a common target and is normally left off.");

        var evidence = new List<string>(issues) { $"{Fmt.Plural(f.EnabledAccounts, "account", "accounts")} on this PC can sign in." };
        if (!f.GuestEnabled && !f.BuiltInAdminEnabled) evidence.Add("The Guest and built-in Administrator accounts are off.");
        if (f.PasswordOptional > 0)
            evidence.Add($"{Fmt.Plural(f.PasswordOptional, "account is", "accounts are")} allowed to have an empty password. This does not show whether one is set.");
        evidence.Add(f.CurrentIsAdmin
            ? "You are signed in with an administrator account. A standard account for everyday use limits what malware can change."
            : "You are signed in with a standard account, which limits what malware can change.");

        var title = storedPassword ? "Sign-in password is stored on the PC" : f.GuestEnabled ? "Guest account is on" : f.BuiltInAdminEnabled ? "Built-in Administrator is on" : "Accounts and sign-in";
        return new CheckResult("accounts", title, issues.Count > 0 ? Severity.Warning : Severity.Healthy, Fmt.Plural(f.EnabledAccounts, "account can sign in", "accounts can sign in"),
            issues.Count > 0 ? "An account setting makes it easier than it should be to get into this PC." : "The accounts on this PC are set up sensibly.",
            evidence, "High for the settings. Password strength is not checked.",
            issues.Count > 0 ? "A later step can offer to switch these off, with undo." : "Nothing needed.", raw);
    }
}

public sealed record ExposureFacts(bool? RemoteDesktop, bool Smb1, IReadOnlyList<int> OpenPorts, IReadOnlyList<string> HostsNames, bool ProxyOn, bool ProxyScript);

/// <summary>Ways into the PC from the network, and settings that can redirect its traffic.</summary>
public static class Exposure
{
    static readonly Dictionary<int, string> Risky = new()
    {
        [21] = "file transfer (FTP)",
        [23] = "Telnet",
        [2375] = "the Docker control port",
        [3389] = "Remote Desktop",
        [5900] = "VNC remote control",
        [5985] = "Windows Remote Management",
    };
    static readonly Dictionary<int, string> Notable = new()
    {
        [22] = "SSH",
        [80] = "a web server",
        [443] = "a web server",
        [1433] = "SQL Server",
        [3306] = "MySQL",
        [5432] = "PostgreSQL",
        [6379] = "Redis",
        [8080] = "a web server",
        [9200] = "Elasticsearch",
        [27017] = "MongoDB",
    };

    public static ExposureFacts Probe()
    {
        bool? remoteDesktop = (Reg.Dword(@"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services", "fDenyTSConnections")
            ?? Reg.Dword(@"SYSTEM\CurrentControlSet\Control\Terminal Server", "fDenyTSConnections")) is int deny ? deny == 0 : null;
        // The SMB1 client driver is absent on current Windows; when present, start type 4 means disabled.
        var smb1 = Reg.Dword(@"SYSTEM\CurrentControlSet\Services\mrxsmb10", "Start") is int start && start != 4;

        var ports = new List<int>();
        try
        {
            ports = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
                .Where(e => e.Address.Equals(IPAddress.Any) || e.Address.Equals(IPAddress.IPv6Any)).Select(e => e.Port).Distinct().Order().ToList();
        }
        catch (NetworkInformationException) { }

        const string internet = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
        return new ExposureFacts(remoteDesktop, smb1, ports, HostsNames(),
            Reg.Dword(internet, "ProxyEnable", currentUser: true) == 1 && !string.IsNullOrWhiteSpace(Reg.Text(internet, "ProxyServer", currentUser: true)),
            !string.IsNullOrWhiteSpace(Reg.Text(internet, "AutoConfigURL", currentUser: true)));
    }

    static List<string> HostsNames()
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts");
            return ParseHosts(File.ReadAllLines(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Names the hosts file redirects, ignoring comments and the standard localhost lines.</summary>
    public static List<string> ParseHosts(IEnumerable<string> lines) =>
        lines.Select(l => l.Split('#')[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length >= 2).SelectMany(parts => parts.Skip(1))
            .Where(name => !name.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public static CheckResult Check(ExposureFacts f)
    {
        var risky = f.OpenPorts.Where(p => Risky.ContainsKey(p) && !(p == 3389 && f.RemoteDesktop == true)).ToList();
        var notable = f.OpenPorts.Where(Notable.ContainsKey).ToList();
        var severity = f.RemoteDesktop == true || f.Smb1 || risky.Count > 0 ? Severity.Warning : Severity.Healthy;

        var evidence = new List<string>
        {
            f.RemoteDesktop switch
            {
                true => "Remote Desktop is on, so this PC accepts remote sign-ins.",
                false => "Remote Desktop is off.",
                _ => "The Remote Desktop setting could not be read.",
            },
        };
        if (f.Smb1) evidence.Add("The old SMB1 file-sharing protocol is switched on. It has known security holes and is off by default on current Windows.");
        foreach (var p in risky) evidence.Add($"A program is listening for {Risky[p]} on port {p}.");
        evidence.Add(f.OpenPorts.Count == 0
            ? "No program is listening for connections from the network."
            : $"{Fmt.Plural(f.OpenPorts.Count, "port accepts", "ports accept")} connections from the network. The firewall decides who can actually reach them.");
        if (notable.Count > 0) evidence.Add("Among them: " + string.Join(", ", notable.Select(p => $"{Notable[p]} ({p})").Distinct()) + ".");
        if (f.HostsNames.Count > 0)
            evidence.Add($"The hosts file redirects {Fmt.Plural(f.HostsNames.Count, "name", "names")}. Docker and ad blockers do this, and so does some malware.");
        if (f.ProxyOn || f.ProxyScript) evidence.Add("Web traffic for this account goes through a proxy. If you did not set one up, check it.");

        var raw = new List<string>
        {
            $"fDenyTSConnections: {f.RemoteDesktop switch { true => "0", false => "1", _ => "n/a" }} · mrxsmb10 enabled: {f.Smb1}",
            "TCP listeners on all interfaces: " + (f.OpenPorts.Count == 0 ? "none" : string.Join(", ", f.OpenPorts)),
            "hosts entries: " + (f.HostsNames.Count == 0 ? "none" : string.Join(", ", f.HostsNames.Take(10)) + (f.HostsNames.Count > 10 ? ", ..." : "")),
            $"Proxy enabled: {f.ProxyOn} · automatic configuration script: {f.ProxyScript}",
        };

        var title = f.RemoteDesktop == true ? "Remote Desktop is on" : f.Smb1 ? "Old file sharing (SMB1) is on" : risky.Count > 0 ? "A risky port is open" : "Remote access and open ports";
        return new CheckResult("exposure", title, severity, Fmt.Plural(f.OpenPorts.Count, "open port", "open ports"),
            severity == Severity.Healthy ? "Nothing on this PC is set up to let people in from the network."
                : "This PC is set up to accept connections that are a common way in for attackers.",
            evidence, "Medium. The settings are certain; whether a port is reachable from outside depends on firewall rules that were not read.",
            severity == Severity.Healthy ? "Nothing needed." : "Switch off what you do not use. A later step can offer this, with undo.", raw);
    }
}
