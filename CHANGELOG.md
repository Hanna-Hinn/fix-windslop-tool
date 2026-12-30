# Changelog

Changes that matter to people using the app. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## Unreleased

### Added

- Read-only health check: about 20 checks for stability and performance, security, the device and its logs, each with evidence, a confidence line and the raw readings.
- Cautions where one check's advice would be unsafe because of what another check found (for example drive encryption while the security chip reports errors).
- Graphics card switching check for laptops that switch a card off on battery.
- "Scan as administrator", which runs the same read-only scan in a small elevated helper.
- The app version in "Geek details", and a crash file saved on the PC when the app fails unexpectedly.

### Security

- The elevated helper only creates a new result file and never replaces an existing one.
