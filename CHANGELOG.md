**English** · [Português (Brasil)](CHANGELOG.pt-BR.md)

# Changelog

All notable changes to this project are documented in this file. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project uses [Semantic Versioning](https://semver.org/).

## [1.2.0] - 2026-12-25

Two new policies, three new settings in the existing ones, a history of the last runs, and fixes for every defect found in a full review of the agent, the templates and the scripts. The agent stays a small C# program on the .NET Framework of Windows 11; [the decision record](docs/decisions/0001-csharp-or-rust.md) explains why it was not rewritten in Rust.

### Upgrading from 1.1.0

- Install the new MSI over the old one, update the Intune app, or let **Agent self-update** do it: devices with that policy enabled and no pinned version update by themselves. The schedule, the state and the policies are kept, and no run starts because of the upgrade.
- The 1.1 templates keep working. The new templates are needed only to change the new settings; until then the agent uses their defaults. Intune does not accept a changed ADMX over an imported one: follow [Update the templates](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Deploy-with-Intune#update-the-templates).
- Two things are different without any policy change. A run on AC power now keeps the device awake. And an update source that is not a GitHub repository, an HTTPS address or a folder fails with event 1033, instead of being replaced by the official repository.

### Added

- Policy **Wait until nobody is using the device**: a run that is due waits while somebody is signed in with an unlocked session, and starts when the device has been left alone for 5 minutes, or after the longest wait that you set.
- Policy **Clean up when disk space is low**: a cleanup outside the schedule when the free space of the system drive falls below a threshold. It never changes the result of the last maintenance run that the Intune scripts read.
- **Power and network conditions**: *Keep the device awake during maintenance (on AC power)*, on by default.
- **System repair**: *Check the file system first*, which runs `chkdsk /scan` before DISM. Off by default.
- **Disk cleanup**: *Never clean these folders or files*, a list of paths that cleanup leaves alone, with wildcards and the folders of every user.
- `WinAutoRepair.exe history`: the last 10 runs with their results, also as JSON and in `WinAutoRepair-Summary.json` (`schemaVersion` 1.1).
- Warnings, in the log and in `WinAutoRepair.exe policy`, about settings that do not do what they seem to: an empty run token, a relative path, a hash or thumbprint of the wrong length, an update source with a typo.
- `status` shows the free space, the low disk space policy and the last cleanup.
- The `Policy applied` line of the log also names the two new policies and the run token, so you see at once what a change turned on.
- What to do for 12 more DISM errors, in the log and in event 1002.
- Event 1024 and a line in the log when an unexpected error ends the service, with the error and the place in the code. Windows starts the service again after a minute.
- The web cache of the new Outlook is part of the browser caches.

### Fixed

- A run that waited for the battery kept one processor core fully busy until the charger was connected. The service now rests between two checks.
- SFC results were read by their English or Portuguese text. In other languages a repaired or damaged system could be reported as healthy. The agent now uses the messages of the language files on the device, and a result that it does not recognize is a warning.
- Files with a path longer than 260 characters were never cleaned.
- Folders that contained an old junction or symbolic link stayed forever. The old link itself is now removed; its target is still never touched.
- A new empty folder, which an installer may have just created, was removed. Folders now have to be older than the minimum file age, like files.
- A device whose clock was ahead once stopped its schedule until that date. It now goes on from the corrected clock.
- A trip to another time zone could repeat a run, a time zone change was noticed only after a restart of the service, and a run at a time that daylight saving skips was reported as missed.
- A cycle interrupted by a restart forgot what its finished steps had found: the second SFC pass was skipped, and the summary lost their results.
- A clock correction could look like a restart or hide one. A restart is now recognized by a registry key that Windows drops at every start.
- A policy that Group Policy or Intune was writing again could be read half written and cancel a run that was due. The agent now waits until the policy has not changed for 10 seconds.
- Time limits counted the time that the device was asleep, so DISM or SFC could be ended right after a wake-up.
- A repair source that ended with a backslash broke the DISM command line.
- Log lines could be lost when the service and a console command wrote at the same time, and `WinAutoRepair-Summary.json` was missing for a moment while it was replaced.
- `update --now` waited behind a maintenance run that was itself waiting. `update --check` cancelled the retries of the service and could delete the package that it was installing.
- `status` kept showing an old reason to wait, showed a cancelled run with the reason of the run before it, and said *Off* for the uninstall protection when it was not allowed to read it.
- With catch-up off, a scheduled run or update check that came due while the agent was busy with another run was dropped as missed.
- A run token that ignores the conditions waited behind an interrupted run that was itself waiting for the battery.
- `run` was sometimes refused because the service was looking at the lock at that moment.
- An error while the agent looked at the power state during a run could end the service. An error inside the service loop is now logged with the place in the code.

### Security

- A **Signer certificate thumbprint** that cannot be a thumbprint now blocks every update until it is corrected. Up to 1.1.0 it was ignored, and the package was accepted by its hash alone.
- An update source with a typo is refused. No package comes from a place that you did not choose.
- **Run token** and **Password** are required fields in the policy editors, so an empty password cannot be saved by mistake.
- The files of the release have a [build provenance attestation](https://docs.github.com/actions/security-for-github-actions/using-artifact-attestations) that ties them to the commit and the workflow that built them.

### Build and tests

- .NET 10 (LTS) replaces .NET 8, which left support in November 2026. The unit tests run on .NET Framework 4.8, the runtime of the agent, and on .NET 10.
- 275 unit tests (63 in 1.1.0). The end-to-end tests also update a device from the published 1.1.0.
- The end-to-end tests check that the service runs as a 64-bit x64 process. They also run on Windows 11 on Arm, where Windows emulates x64.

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

[1.2.0]: https://github.com/sesantanajr/Intune-WinAutoRepair/releases/tag/v1.2.0
[1.1.0]: https://github.com/sesantanajr/Intune-WinAutoRepair/releases/tag/v1.1.0
