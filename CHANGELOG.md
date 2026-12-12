**English** · [Português (Brasil)](CHANGELOG.pt-BR.md)

# Changelog

All notable changes to this project are documented in this file. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project uses [Semantic Versioning](https://semver.org/).

## [1.1.0] - 2026-12-12

Initial public release.

### Platform and installer

- Windows service `WinAutoRepair` (**WinAutoRepair Maintenance Agent**), running as LocalSystem with delayed automatic start and restart on failure. .NET Framework 4.8, x64.
- 64-bit `WinAutoRepair.msi` (WiX v5) for Windows 11, version 24H2 (build 26100) or later. Older or 32-bit Windows, or a missing .NET Framework 4.8, fails the installation with 1603. Downgrades are refused.
- MSI properties `INSTALL_LOCAL_ADMX=1` (copy the templates to `C:\Windows\PolicyDefinitions`) and `UNINSTALL_PASSWORD`.
- `WinAutoRepair.intunewin` for an Intune Win32 app, with the uninstall script inside.

### Policies

- Eight machine policies in one ADMX category, **WinAutoRepair**, with an English ADML: Enable automatic maintenance, Maintenance schedule, Run maintenance now (on demand), Power and network conditions, System repair (DISM and SFC), Disk cleanup, Agent self-update and Uninstall protection.
- Values under `HKLM\SOFTWARE\Policies\WinAutoRepair`, applied within about a second of a change, without a service restart. Out-of-range numbers are clamped and invalid values fall back to defaults.
- Operation modes: Full, Repair only, Disk cleanup only and Audit only.

### Scheduling

- Daily, weekly, every two weeks, monthly on a day, monthly on the Nth weekday and every N hours, in device local time.
- Deterministic random delay per device (up to 240 minutes) and catch-up after the device was off or asleep.
- On-demand runs through a run token, with an optional bypass of power and network conditions.

### Disk cleanup

- Native cleaner for every user profile on the device: temporary files, browser caches (Edge, Chrome, Brave, Firefox, new Teams), Windows Update download cache, error reports and crash dumps, shader and thumbnail caches, and the Recycle Bin of every fixed drive.
- Handle-bound deletion that never follows junctions or symbolic links.
- Windows Disk Cleanup handlers through `cleanmgr /sagerun:4242` in the SYSTEM service, including the optional removal of the previous Windows installation and old driver packages.
- Component store cleanup at most every 7 days, with an optional `/ResetBase`.
- Audit mode reports what cleanup would free.

### System repair

- `DISM /RestoreHealth`, then `SFC /scannow`, with a second SFC pass when the first one repaired files or could not repair them all.
- DISM result read from the corruption totals in `CBS.log`; SFC result from its `[SR]` entries.
- Optional WIM, ESD or folder repair source, with or without Windows Update.
- Repair deferred to the next boot while a restart is pending, and skipped with less than 1 GB free on the system drive.

### Reliability

- Checkpoints per step. A cycle interrupted by a shutdown, restart or power loss resumes after the next boot and skips the steps already done, up to three attempts.
- One cycle at a time, through a system-wide mutex that standard users cannot hold.
- Tools run hidden, at below-normal priority, inside a Job Object with time limits.
- Power and network conditions: AC power, minimum battery charge, Battery Saver, and no repair downloads on metered networks.
- The agent never restarts the device; it raises event 1004 when a restart is needed.

### Self-update

- Updates from the official GitHub releases, another repository, an HTTPS manifest or MSI, or a file share, on its own schedule.
- Version pinning and an optional pinned signer thumbprint.
- Every package is checked for a SHA-256 or pinned signature, product identity and version before `msiexec` runs. Downgrades are never installed.
- Retries for network errors and failed installations, and events 1030 to 1034.

### Uninstall protection

- Removal requires a password, stored as plain text or as `sha256:<hex>`. Upgrades are never blocked.
- The service restricts the policy key to SYSTEM and read-only Administrators while the policy is enabled.

### Command line

- `WinAutoRepair.exe status`, `policy`, `run`, `trigger`, `update`, `version` and `help`, with JSON output for `status`, `policy` and `update`.

### Logging and monitoring

- CMTrace log `WinAutoRepair.log` in the Intune Management Extension logs folder, with rotation, plus DISM and SFC logs.
- `WinAutoRepair-Summary.json` with the result of every step of the last run.
- Application event log source `WinAutoRepair`, events 1000 to 1034.
- Intune scripts: version-based detection, an uninstall script that finds the product by UpgradeCode, a Remediations pair and a custom compliance script with its rules.

### Build and release

- `tools/Build-Release.ps1` builds the MSI, the `.intunewin` package (with a pinned `IntuneWinAppUtil.exe`), the ZIP files, the self-update manifest and `SHA256SUMS.txt`.
- CI on Windows Server 2025 with unit tests, PSScriptAnalyzer and end-to-end tests that install the MSI and run real repairs as SYSTEM.

[1.1.0]: https://github.com/sesantanajr/Intune-WinAutoRepair/releases/tag/v1.1.0
