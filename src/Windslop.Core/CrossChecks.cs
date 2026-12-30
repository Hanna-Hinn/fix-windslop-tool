namespace Windslop.Core;

/// <summary>The facts more than one check needs. Null means that probe did not run or could not read its answer.</summary>
/// <param name="Encryption">System.Volume.BitLockerProtection for the system drive, as in <see cref="Encryption.Check"/>.</param>
public sealed record CrossFacts(string Drive, int? Encryption, PlatformFacts? Platform, HardwareFacts? Hardware);

/// <summary>
/// Each check writes its advice from its own facts. This step runs afterwards and adds a caution wherever
/// following one check's advice would be unsafe, or would have to wait, because of what another check found.
/// It never changes a finding or its severity, and an unknown fact adds nothing.
/// </summary>
public static class CrossChecks
{
    const string KeyOffPc = "somewhere off this PC, such as your Microsoft account or a printout";

    public static List<CheckResult> Apply(IReadOnlyList<CheckResult> checks, CrossFacts f)
    {
        var cautions = new Dictionary<string, List<Caution>>();
        var next = new Dictionary<string, string>();
        void Warn(string id, string text, string see)
        {
            if (!cautions.TryGetValue(id, out var list)) cautions[id] = list = [];
            list.Add(new Caution(text, see));
        }
        string Advice(string id) => checks.FirstOrDefault(c => c.Id == id)?.Next ?? "";

        var unencrypted = f.Encryption is 2 or 4;
        var encrypted = f.Encryption is 1 or 3 or 5 or 6;
        var chipErrors = f.Hardware is { } h && Hardware.TpmNoisy(h) ? h.TpmErrors30 : 0;
        var memoryFault = f.Hardware?.MemoryTestFailures > 0;
        var secureBootOff = f.Platform?.SecureBoot == false;
        var noChip = f.Platform?.TpmVersion == 0;
        // Any hardware finding ends in the same advice: update the firmware.
        var firmwareAdvised = checks.Any(c => c.Id == "hardware" && c.Severity is Severity.Warning or Severity.Critical);

        // The drive key lives in the security chip. Anything that makes the chip fail, or changes what it measures at
        // startup, leaves Windows asking for the recovery key; so those things come before encrypting, not after.
        if (unencrypted)
        {
            var first = new List<string>();
            if (chipErrors > 0)
            {
                Warn("encryption", $"The security chip (TPM) reported a hardware error {Fmt.Plural(chipErrors, "time", "times")} in 30 days. Drive encryption keeps its key in that chip. "
                    + "If the chip fails once the drive is encrypted, Windows stops at startup and asks for the 48-digit recovery key, and without that key the files cannot be read.", "hardware");
                first.Add("sort out the security chip errors");
            }
            if (memoryFault)
            {
                Warn("encryption", "The Windows memory test found errors. Encrypting passes every file on the drive through memory, so faulty memory can damage files while it runs.", "hardware");
                first.Add("get the memory fault fixed");
            }
            if (noChip)
                Warn("encryption", "This PC has no security chip (TPM). Device encryption needs one. BitLocker on Windows Pro works without it, but then asks for a password or a USB key at every start.", "platform");
            if (secureBootOff)
                Warn("encryption", "Secure Boot is off. Switching it on after the drive is encrypted can make Windows ask for the recovery key at the next start, so switch it on before.", "platform");

            if (first.Count > 0)
            {
                if (secureBootOff) first.Add("turn Secure Boot on");
                next["encryption"] = $"Not yet. First {List(first)}. When you do turn encryption on, save the recovery key {KeyOffPc}.";
            }
            else if (noChip)
                next["encryption"] = "Without a security chip, only BitLocker on Windows Pro can encrypt the drive, with a password or a USB key at each start.";
            else if (secureBootOff)
                next["encryption"] = $"Turn Secure Boot on first, then turn on device encryption or BitLocker in Windows Settings. Save the recovery key {KeyOffPc}.";
        }

        if (encrypted)
        {
            if (chipErrors > 0)
            {
                Warn("encryption", $"The security chip (TPM) that holds this drive's key reported a hardware error {Fmt.Plural(chipErrors, "time", "times")} in 30 days. "
                    + "If the chip fails, Windows stops at startup and asks for the 48-digit recovery key, and without that key the files cannot be read.", "hardware");
                // A suspended drive still needs its own advice: restart, then resume.
                next["encryption"] = $"Check now that the recovery key is saved {KeyOffPc}." + (f.Encryption == 5 ? " " + Advice("encryption") : "");
            }
            if (firmwareAdvised)
            {
                Warn("hardware", $"Drive {f.Drive} is encrypted" + (chipErrors > 0 ? ", and its key is kept in the security chip that is reporting errors" : "")
                    + ". A firmware (BIOS) update can make Windows ask for the 48-digit recovery key at the next start.", "encryption");
                next["hardware"] = $"First make sure the recovery key is saved {KeyOffPc}, and suspend BitLocker before any firmware update. " + Advice("hardware");
            }
            if (secureBootOff)
                Warn("platform", $"Drive {f.Drive} is encrypted. Switching Secure Boot on can make Windows ask for the 48-digit recovery key at the next start. Have the key ready before you change it.", "encryption");
        }

        return [.. checks.Select(c => cautions.TryGetValue(c.Id, out var list) ? c with { Cautions = list, Next = next.GetValueOrDefault(c.Id, c.Next) } : c)];
    }

    /// <summary>"a", "a and b", "a, b and c".</summary>
    static string List(IReadOnlyList<string> items) =>
        items.Count <= 1 ? string.Concat(items) : string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1];
}
