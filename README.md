# fix-windslop-tool

A tool to clear Windows slop, improve performance and extend the life of the machine, without breaking it. It is meant to work on any Windows PC.

"Windslop" is a working name.

## Where it stands

Step 1 is built: **observe and check**. The app scans the PC, lists what it found in plain language, draws graphs, and shows the raw evidence when "Geek details" is on.

The scan is read-only. It changes no setting, service, driver or file on the PC. Fixes come in a later step, each one opt-in and reversible.

### What the scan checks

About 20 checks, listed in four groups. Each one gives a plain-language result, the evidence behind it, how sure it is, and the raw readings.

| Group | Check | Where the facts come from |
| --- | --- | --- |
| Stability and performance | Forced shutdowns and freezes around sleep | System event log (Kernel-Power, bugchecks) |
| | Graphics cards and driver crashes | Device tree, Application and System event logs |
| | Graphics card switching: on laptops that switch a card off on battery, whether it comes back on the charger | PCI log of the card's slot, charger, hibernate and startup events |
| | Network ports running out | System event log (Tcpip) |
| | Background load: services, startup apps, boot drivers | Service list, Run keys, driver list |
| | Memory, and the browsers' share of it | Process list |
| Security | Antivirus in charge, its drivers, whether it is up to date | Windows Security Center, driver list |
| | Firewall | Firewall settings and service state |
| | Windows updates: last install, failures, pending restart | System event log (WindowsUpdateClient), registry |
| | Boot and system protection: Secure Boot, TPM, User Account Control, memory integrity | Registry, TPM service |
| | Drive encryption | The state Windows Explorer reports for the system drive |
| | Accounts and sign-in: Guest, built-in Administrator, stored sign-in password | Local account list, Winlogon settings |
| | Remote access and open ports: Remote Desktop, SMB1, listening ports, hosts file, proxy | Registry, TCP listener list, hosts file |
| Device | Battery wear and runtime | `powercfg /batteryreport` |
| | Disk space and health | Volume and physical disk information |
| | Devices and drivers that are not working | Device list (the same data as Device Manager) |
| | Hardware errors: processor, memory, security chip, throttling | System event log (WHEA, TPM, Kernel-Processor-Power, memory test) |
| Logs | Errors that keep repeating, with what each one means | System and Application logs, last 30 days |
| | Apps that crash or freeze | Application log (Application Error, Application Hang) |
| Administrator scan only | Temperatures, drive wear, what keeps the PC awake, crash dumps, failed sign-ins, start-up time | Needs elevation |

The app also shows a device inventory (system, processor and memory, storage, graphics, screen, network) and a Logs section with errors per day.

### Checks that depend on each other

Each check writes its advice from its own facts. Afterwards a cross-check step (`CrossChecks.cs`) adds a caution wherever following one check's advice would be unsafe, or has to wait, because of what another check found. The app shows it as "Before you act on this", above the advice, with a link to the other check.

| Advice | Held back or qualified when | Why |
| --- | --- | --- |
| Turn on drive encryption | The security chip (TPM) reports errors, the memory test failed, Secure Boot is off, or there is no security chip | The drive key lives in the chip. If the chip fails or its startup measurements change, Windows asks for the recovery key |
| Update the firmware (BIOS) | The drive is encrypted | A firmware update can make Windows ask for the recovery key |
| Switch Secure Boot on | The drive is encrypted | Same reason |

A caution never changes a finding or its severity, and an unknown fact adds nothing. Any new advice that touches startup, firmware or encryption needs a rule here and a test.

## Layout

```
src/Windslop.Core   the scanner: probes collect facts, check functions turn facts into results
src/Windslop.Cli    command-line scan that prints or saves the result as JSON
src/Windslop.App    the Windows app: a WPF window that shows the UI in WebView2
  wwwroot/          the UI: plain HTML, CSS and JavaScript, no build step
tests/              unit tests for the check logic
```

How the pieces talk:

```
Windslop.exe (standard user)
  ├─ runs the scan in Windslop.Core ──► result as JSON ──► wwwroot UI draws it
  └─ "Scan as administrator" ──► Windows permission prompt ──► Windslop.Cli.exe (elevated)
                                                              └─ writes the same JSON to a temp file, the app loads it
```

Only the small command-line helper is ever elevated. The window itself always runs as a standard user.

## Build, test, run

Needs the .NET 10 SDK on Windows. The app also needs the WebView2 Runtime, which Windows 11 includes.

```
dotnet build Windslop.sln
dotnet test tests/Windslop.Core.Tests
dotnet run --project src/Windslop.App
dotnet run --project src/Windslop.Cli -- --out scan.json
```

Switches for working on the UI (none is needed for normal use):

```
Windslop.exe --load scan.json          show a saved scan instead of scanning
Windslop.exe --capture window.png      save a picture of the window once results are shown, then exit
Windslop.exe --width 420 --height 800  window size
Windslop.exe --geek --select graphics  start with geek details on and one check open
```

The UI also opens in a normal browser for layout work: serve `src/Windslop.App/wwwroot` from a local web server and put a saved scan next to it as `dev-scan.json`. That file describes a real PC, so git ignores it.

## Rules for this codebase

- A check never changes the PC. Anything that writes belongs to the later "fix" step and must be undoable.
- Nothing is hard-coded to one machine or one brand.
- A check says how sure it is. When something could not be read, the result is "Not checked", never a guess.
- Text from the PC (service, program and driver names) is shown as text, never as HTML.
