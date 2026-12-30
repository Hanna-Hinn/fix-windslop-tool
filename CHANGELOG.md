# Changelog

Changes that matter to people using the app. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## Unreleased

### Changed

- The scan is several times faster: about 4 seconds instead of 16 to 20 on the laptop it was measured on. The parts of the scan that only wait for Windows to answer now run side by side, a few at a time, after the processor has been measured on its own. The result lists the same checks in the same order.

### Fixed

- "Used about X% of the processor during the scan" was too high, about four times too high on a PC with a few hundred processes. The scan read each program's processor time in a slow loop that ran for seconds after the measuring pause, and then divided by the length of the pause alone. The figures now match what Windows' own counter shows.

## 0.1.0 - 2026-12-30

The first release.

### Added

- Read-only health check: about 20 checks for stability and performance, security, the device and its logs, each with evidence, a confidence line and the raw readings.
- Cautions where one check's advice would be unsafe because of what another check found (for example drive encryption while the security chip reports errors).
- Graphics card switching check for laptops that switch a card off on battery.
- "Scan as administrator", which runs the same read-only scan in a small elevated helper.
- The app version in "Geek details", and a crash file saved on the PC when the app fails unexpectedly.
- Welcome steps at the first start: what the app does, the terms of use and Code of Conduct to accept, how to read a result, and what the PC needs. No scan runs before the terms are accepted. The "Guide" button shows the steps again.
- A setup check: the app and `Windslop.Cli --setup` list what Windslop needs on a PC and what to do about anything missing. When the WebView2 Runtime is missing, the app offers a button that opens Microsoft's download page.
- Feedback: a button in the app, and `Windslop.Cli --feedback`, write a note about what a check got right or wrong on a PC. The note is shown in full, and the person posts it on GitHub themselves, or sends it by e-mail when they have no GitHub account. Nothing is sent by the app.
- The scan result records how each part of the scan went (`probes`): how long it took, and what kind of error stopped it.
- A guide for AI assistants that run Windslop for a person (`AGENTS.md`, `Windslop.Cli --agent-guide`), a guide for people (`docs/USING.md`), and `scripts/setup.ps1` for building from source.

### Changed

- The first scan from the command line asks for the terms of use. `--accept-terms` accepts them from a script.

### Security

- The elevated helper only creates a new result file and never replaces an existing one.
