# fix-windslop-tool

[![CI](https://github.com/Hanna-Hinn/fix-windslop-tool/actions/workflows/ci.yml/badge.svg)](https://github.com/Hanna-Hinn/fix-windslop-tool/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

A tool to clear Windows slop, improve performance and extend the life of the machine, without breaking it. It is meant to work on any Windows PC.

"Windslop" is a working name.

## The goal

**The final goal is a tool that fixes the PC, not one that only describes it.** Windslop is meant to apply fixes and updates on the machine automatically: to repair the problems it finds, and to improve the system and its performance in the way the person using it wants. It has to do this without turning off Windows Update and without side effects.

**The first step is getting the diagnosis right.** A fix is only as safe as the diagnosis behind it, and Windows PCs differ a great deal from one another. So the short-term goal is to gather information and improve the diagnostic step, using feedback from as many different devices as possible. That is the stage the project is at now.

| Step | What it means | Where it stands |
| --- | --- | --- |
| 1. Diagnose | Scan the PC, explain what was found, show the evidence, and learn from feedback across many devices. | Built, and being improved with every feedback note. |
| 2. Fix | Apply the fixes and updates the person chooses, automatically, without disabling Windows Update or causing side effects. | Not started. It begins when the diagnosis is reliable enough to act on. |

## What it looks like

These pictures show the app's own screens with an invented PC ("Contoso Aero 15"). They are not a scan of a real machine.

![The results of a scan: four tiles with the main readings, the list of checks, and one check opened with its evidence, how sure it is, and what to do next.](docs/images/results.png)

| | |
| --- | --- |
| ![A check with a caution box: the advice to encrypt the drive comes with a warning, because another check found errors in the security chip.](docs/images/caution.png) | ![The first start: a welcome step that says what Windslop does, before the terms of use.](docs/images/welcome.png) |
| **Advice that is safe in context.** When another check makes a piece of advice risky, the result says so before you act. | **First start.** Welcome steps and the terms of use come before the first scan. |
| ![The feedback window: a short form on the left and the whole note on the right, with buttons to copy, save, e-mail or post it.](docs/images/feedback.png) | |
| **Feedback.** The app writes the note and shows all of it. You decide whether to send it. | |

## Where it stands

Step 1 is built: **observe and check**. The app scans the PC, lists what it found in plain language, draws graphs, and shows the raw evidence when "Geek details" is on.

The scan is read-only. It changes no setting, service, driver or file on the PC. Today's version fixes nothing. Fixes come in step 2, each one opt-in and reversible.

This is early software (version 0.x). So far it has been run on few PCs, so a result can be wrong on hardware it has not met. If it is, the app's **Feedback** button writes a note about it for you to [post](#help-make-it-better).

New here? [docs/USING.md](docs/USING.md) explains how to run it, how to read a result, and how to behave with what it finds.

## What it promises

- **It only looks.** A scan changes nothing on the PC.
- **Nothing about your PC leaves it.** No telemetry. A scan result, a crash file or a feedback note is only shared if you share it. Feedback is text the app writes and shows you; you post it yourself. The app goes online for one thing only: to look for a new version of Windslop, when you click "Check for updates" or after you switched automatic checks on. The [terms of use](TERMS.md) say exactly what that request holds.
- **It does not guess.** When something cannot be read, the result says "Not checked". Every result shows its evidence and how sure it is.
- **It asks before it gets more rights.** The window runs as a standard user. "Scan as administrator" starts one small helper through the normal Windows permission prompt.

## Get it

The newest release is on the [Releases page](https://github.com/Hanna-Hinn/fix-windslop-tool/releases/latest), under "Assets".

Each release has two kinds of download:

| File | What it is |
| --- | --- |
| `Windslop-<version>-win-x64-setup.exe` | The setup program for most PCs. It installs the app, adds it to the Start menu, and lists it under "Installed apps" so it can be removed there. |
| `Windslop-<version>-win-arm64-setup.exe` | The setup program for ARM PCs, such as Snapdragon laptops. |
| `Windslop-<version>-win-x64.zip`, `...-win-arm64.zip` | The same app without installing. Unzip it anywhere and start `Windslop.exe`. |

With the setup program:

1. Download it and start it. Windows may first show "Windows protected your PC", because the files are not code-signed yet (see [Code signing policy](#code-signing-policy)): click "More info", then "Run anyway". The setup program asks whether to install for all users (recommended; Windows asks for permission) or only for you. .NET does not have to be installed.
2. Start Windslop from the Start menu.
3. The first start shows four short steps: what the app does, the [terms of use](TERMS.md) and [Code of Conduct](CODE_OF_CONDUCT.md) to accept, how to read a result, and what the PC needs. The last step also asks whether Windslop may look for a new version when it starts; that is off unless you tick it. The first scan starts after that. Later starts go straight to the scan.
4. To remove it, open Settings, Apps, Installed apps, and uninstall Windslop. With the zip, delete the folder instead. Either way the app's settings, a small cache, any crash files and saved feedback notes stay in `%LOCALAPPDATA%\Windslop` until you delete that folder.

### Updates

"Check for updates" at the bottom of the window asks GitHub for the newest release of Windslop. When there is one, "Install it" downloads the setup program from that release, compares it with the checksum published there, and starts it. The app closes and starts again when the update is installed. A copy from the zip does not replace itself: it shows the download page.

Nothing is looked up unless you click, or ticked "Look for a new version each time Windslop starts" (in the Guide, at most once a day). The request names the Windslop version and nothing about your PC.

Needs Windows 10 or 11 with the WebView2 Runtime, which Windows 11 includes. When it is missing, the app says so and offers a button that opens Microsoft's download page; `Windslop.Cli.exe --setup` lists what a PC has and lacks. So far it has only been run on Windows 11 on x64. Windows 10 and the ARM download are built but untested: reports are welcome.

The files are not code-signed yet, so Windows SmartScreen may show a warning the first time: see [Code signing policy](#code-signing-policy). Each release lists SHA-256 checksums and has a build provenance attestation. [SECURITY.md](SECURITY.md) shows how to check it.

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
                    also the feedback note (Feedback.cs), the setup check (Setup.cs), the terms (Support.cs)
                    and the update check (Updates.cs), the only code that goes online
src/Windslop.Cli    command-line scan that prints or saves the result as JSON; also --setup, --terms, --feedback
src/Windslop.App    the Windows app: a WPF window that shows the UI in WebView2
  wwwroot/          the UI: plain HTML, CSS and JavaScript, no build step
                    app.js (results), guide.js (welcome steps), feedback.js (feedback widget),
                    updates.js (looking for a new version), dom.js (shared helpers)
tests/              unit tests for the check logic, the feedback note, the terms and the setup check
docs/USING.md       how to run Windslop and how to behave with what it finds
TERMS.md            the terms of use the app asks a person to accept before the first scan
AGENTS.md           the guide an AI assistant follows when it runs Windslop for a person
scripts/setup.ps1   checks for the .NET SDK and WebView2 and offers to install what is missing, then builds and runs
scripts/package.ps1 builds what people download: the setup program, the zip and the checksums
scripts/make-icon.ps1  draws the app icon (src/Windslop.App/app.ico)
installer/          the script of the setup program (Inno Setup)
```

How the pieces talk:

```
Windslop.exe (standard user)
  ├─ first start: welcome steps and terms ──► accepted ──► remembered in %LOCALAPPDATA%\Windslop\settings.json
  ├─ runs the scan in Windslop.Core ──► result as JSON ──► wwwroot UI draws it
  ├─ "Feedback" ──► note built in Windslop.Core, shown in full ──► copied, saved, or pasted by the person into the issue form or an e-mail
  └─ "Scan as administrator" ──► Windows permission prompt ──► Windslop.Cli.exe (elevated)
                                                              └─ writes the same JSON to a temp file, the app loads it
```

Only the small command-line helper is ever elevated. The window itself always runs as a standard user.

## Build, test, run

Needs the .NET 10 SDK on Windows. The app also needs the WebView2 Runtime, which Windows 11 includes.

`scripts/setup.ps1` checks for both, asks before it installs what is missing (with winget), then builds and starts the app:

```
powershell -ExecutionPolicy Bypass -File scripts\setup.ps1
```

By hand:

```
dotnet build Windslop.sln
dotnet test Windslop.sln
dotnet format Windslop.sln --verify-no-changes
dotnet run --project src/Windslop.App
dotnet run --project src/Windslop.Cli -- --accept-terms --out scan.json
```

The first scan asks for the [terms of use](TERMS.md). `--accept-terms` accepts them from a script; without it the command line asks you to type `yes`.

Other things the command line does (`--help` lists everything):

```
Windslop.Cli --setup                 what this PC has, and what is missing
Windslop.Cli --terms                 print the terms of use
Windslop.Cli --feedback --scan scan.json --kind false-alarm --check battery --note "..."
                                     build a feedback note; it prints the note and sends nothing
Windslop.Cli --agent-guide           the guide for AI assistants
```

Switches for working on the UI (none is needed for normal use):

```
Windslop.exe --load scan.json          show a saved scan instead of scanning
Windslop.exe --capture window.png      save a picture of the window once results are shown, then exit
Windslop.exe --width 420 --height 800  window size
Windslop.exe --geek --select graphics  start with geek details on and one check open
Windslop.exe --onboarding              show the welcome steps even when the terms are already accepted
```

The UI also opens in a normal browser for layout work: serve `src/Windslop.App/wwwroot` from a local web server and put a saved scan next to it as `dev-scan.json`. That file describes a real PC, so git ignores it.

## Rules for this codebase

- A check never changes the PC. Anything that writes belongs to the later "fix" step and must be undoable.
- Nothing is hard-coded to one machine or one brand.
- A check says how sure it is. When something could not be read, the result is "Not checked", never a guess.
- Text from the PC (service, program and driver names) is shown as text, never as HTML.
- Nothing is sent. A feedback note is built on the PC, shown in full, and posted by the person.

[CONTRIBUTING.md](CONTRIBUTING.md) has the full list and the steps for adding a check.

## Feedback

Windslop has met few PCs. The feedback module is how it learns about the rest, without anything being sent behind anyone's back.

- **In the app:** the **Feedback** button (and "Wrong on this PC? Tell us" inside each check) writes a note: your words, the device, the result of every check, how each part of the scan went, and a block a program can read. The app shows the whole note. "Post on GitHub" copies it and opens the project's [Device feedback form](.github/ISSUE_TEMPLATE/device_feedback.yml) in your browser, where you paste and submit it. No GitHub account? "Send by e-mail" copies the note and opens a new message to the project in your mail program. "Copy" and "Save as a file" are there too.
- **From the command line:** `Windslop.Cli --feedback` builds the same note from a saved scan.
- **With an AI assistant:** [AGENTS.md](AGENTS.md) tells an assistant how to run Windslop, how to explain results safely, and how to prepare a note. It has to show the person the note and get a yes before anything is posted. `Windslop.Cli --agent-guide` prints it, and `.claude/skills/windslop` makes it a skill for assistants that read skills. The guide is not shown in the app window, because the window is for people; nothing in it is secret.
- **What is taken out:** the user name, the PC's name, the user folder, network addresses, account ids and e-mail addresses. This works on patterns and can miss something, which is why the person reads the note first.
- **What each note adds:** `probes` in the scan result records how long each part of the scan took and what kind of error stopped it. A note carries that, so a probe that fails on one maker's hardware shows up as a pattern across notes.

## Help make it better

Feedback from many different PCs is what the project needs most right now: it is how the diagnosis becomes reliable enough for the fixes that come next. See [The goal](#the-goal).

- **A result is wrong on your PC, or right on unusual hardware:** use the **Feedback** button in the app.
- **Something broke:** [open an issue](https://github.com/Hanna-Hinn/fix-windslop-tool/issues/new/choose). Reports of wrong or unsafe results are the most useful ones.
- **Send a change:** fork, branch, pull request. Nobody pushes to `main` directly, and the "Build and test" check has to pass. See [CONTRIBUTING.md](CONTRIBUTING.md).
- **Security problem:** report it privately, as described in [SECURITY.md](SECURITY.md).

A saved scan, a screenshot or a crash file describes a real PC. Read it before you attach it anywhere.

Everyone taking part is expected to follow the [Code of Conduct](CODE_OF_CONDUCT.md).

## Releases

For maintainers, a release is two steps. The rest is done by workflows.

1. **Start it.** Actions, "Prepare a release", "Run workflow". Leave the version at `auto`, or type `patch`, `minor`, `major` or a version such as `0.3.0`. With `auto` the number follows the changelog: anything listed under "Unreleased" as Added, Changed, Deprecated or Removed raises the middle number (0.2.0 to 0.3.0), and fixes alone raise the last one (0.2.0 to 0.2.1). The workflow sets `<Version>` in `Directory.Build.props`, moves the "Unreleased" part of `CHANGELOG.md` under that version, and pushes this to a branch such as `release/v0.3.0`. It refuses a release with nothing listed under "Unreleased".
2. **Merge it.** Open the pull request from the link in that run's summary, read the changelog in it, and merge it when its checks have passed. **Merging is the release.** The merge tags the commit and starts the Release workflow, which runs the tests, runs `scripts/package.ps1` to build the setup programs and zips for x64 and ARM64, installs, runs, updates and uninstalls the x64 setup program on the build server (`scripts/test-installer.ps1`), attaches checksums and a provenance attestation, and publishes the release with the changelog as its notes.

Nothing is published when a test or the install check fails: fix it on `main`, then start the Release workflow again for the same tag (Actions, "Release", "Run workflow", pick the tag). To call a release off before it happens, close its pull request and delete the branch.

There is no separate "publish" step, so the pull request is the place to look twice: from the moment it is merged and the workflow is green, installed copies are offered that version. A release that turns out to be bad is taken back by deleting it under Releases (installed copies then no longer see it) and releasing a fixed version with a higher number.

`scripts/release.ps1 -Version auto` makes the edits of step 1 on your own PC, if you would rather open that pull request yourself. Merging it has the same effect.

Installed copies find a release through "Check for updates" only once it is published: a draft or a pre-release is never offered. The app looks for the files `Windslop-<version>-win-<arch>-setup.exe` and `SHA256SUMS.txt` in the release, so do not rename or remove them.

To build the same files on your own PC: `powershell -ExecutionPolicy Bypass -File scripts\package.ps1 -GetInnoSetup`. They land in `dist`.

The branch rules for `main` are kept in [.github/rulesets/main.json](.github/rulesets/main.json).

## Code signing policy

Releases are not code-signed yet. The project is applying for free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

- Committers and reviewers: [Hanna-Hinn](https://github.com/Hanna-Hinn)
- Approvers: [Hanna-Hinn](https://github.com/Hanna-Hinn)

Every release is built by GitHub Actions from a tagged commit on `main`, with nothing added by hand: [Releases](#releases) describes how.

Privacy: this program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it. The [terms of use](TERMS.md) say exactly what the update check sends.

## Licence

[MIT](LICENSE). The components the app ships with are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

The software is provided as it is, without warranty. It reports what it finds and suggests what to do. You decide what to change on your PC.
