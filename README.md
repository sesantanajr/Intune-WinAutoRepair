<p align="center">
  <img src="docs/images/cover.png" alt="Intune-WinAutoRepair - 64-bit MSI installer, SYSTEM service and ADMX/ADML policies for SFC, DISM and Disk Cleanup" width="100%">
</p>

<p align="center">
  <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/actions/workflows/ci.yml"><img src="https://github.com/sesantanajr/Intune-WinAutoRepair/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest"><img src="https://img.shields.io/github/v/release/sesantanajr/Intune-WinAutoRepair?label=release&logo=windows" alt="Latest release"></a>
  <img src="https://img.shields.io/badge/installer-MSI%20x64%20%2B%20.intunewin-0078D4?logo=windows" alt="MSI installer">
  <img src="https://img.shields.io/badge/runs%20as-NT%20AUTHORITY%5CSYSTEM-00A4EF" alt="SYSTEM service">
  <img src="https://img.shields.io/badge/managed%20by-Intune%20%26%20GPO%20(ADMX)-0078D4" alt="Intune and GPO">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-green" alt="MIT"></a>
</p>

<p align="center">
  <b>English</b> · <a href="README.pt-BR.md">Português (Brasil)</a> · <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/wiki">Wiki</a> · <a href="docs/POLICIES.md">Policy reference</a> · <a href="CHANGELOG.md">Changelog</a>
</p>

# Intune-WinAutoRepair

**Self-healing Windows endpoints, managed like any other Intune or Group Policy setting.**

Intune-WinAutoRepair is a native Windows service (`WinAutoRepair.exe`, running as `NT AUTHORITY\SYSTEM`) delivered as a 64-bit Windows Installer package (`WinAutoRepair.msi`) and configured entirely through **ADMX/ADML administrative templates** in **Microsoft Intune** or **Active Directory Group Policy**.

On the schedule you define, it runs **DISM**, **SFC** and a **silent Disk Cleanup (`cleanmgr`)** in Session 0 — no windows, no prompts, no PowerShell execution-policy dependencies — writes **CMTrace logs and a JSON summary to the Intune Management Extension logs folder**, and **resumes exactly where it stopped** if the device was off, asleep or restarted in the middle of a cycle. Starting with **v2.1** it can also **keep itself up to date** on its own schedule.

---

## Contents

- [What's new in 2.1](#whats-new-in-21)
- [Highlights](#highlights)
- [How it works](#how-it-works)
- [Requirements](#requirements)
- [Quick start with Microsoft Intune](#quick-start-with-microsoft-intune)
- [Deploying with Group Policy](#deploying-with-group-policy)
- [Policy catalog](#policy-catalog)
- [Power behavior](#power-behavior)
- [Scheduling](#scheduling)
- [Agent self-update](#agent-self-update)
- [Resilience and checkpoints](#resilience-and-checkpoints)
- [Logs, events and monitoring](#logs-events-and-monitoring)
- [Command line](#command-line)
- [Screenshots](#screenshots)
- [Building from source](#building-from-source)
- [Troubleshooting](#troubleshooting)
- [Documentation](#documentation)
- [License](#license)

---

## What's new in 2.1

| Area | Change |
|---|---|
| ⚡ **Power** | **No longer requires AC power by default.** When the *Safeguards* policy is not configured (or disabled), maintenance runs on battery as well and waits only while the charge is **below 20%**. *Require AC power* is still available, plus a new *Pause while Battery Saver is on* option. |
| 🔄 **Agent self-update** | New policy category **08 - Agent Self-Update**: the service checks, downloads, validates (SHA-256 and/or Authenticode, UpgradeCode, ProductVersion) and installs newer `WinAutoRepair.msi` versions **on its own schedule** — by time, weekdays, weekly, biweekly, monthly or every N hours — from **GitHub Releases**, an **HTTPS URL / JSON manifest** or a **file share**. |
| 🗓️ **Scheduling** | New **Every N hours** frequency (1–168 h). *Monthly (fixed day)* is now exact (day 30 runs on the 30th; shorter months use their last day). `status` shows the **real** next run including the device's jitter. |
| 📶 **Metered networks** | Detection now uses the Windows connection cost (metered Wi-Fi/Ethernet, phone hotspot, cellular, roaming, over data limit) — the same signal used by Windows Update — instead of only cellular adapters. |
| 📦 **MSI** | Delayed automatic start (as documented), `.NET Framework 4.8` and 64-bit Windows launch conditions, version single-sourced from `Directory.Build.props`, Windows-1252 codepage, `INSTALL_LOCAL_ADMX` remembered across upgrades, IME logs folder never removed, update-manifest asset published with every release. |
| 🧾 **Logs** | Deferral messages no longer repeat for every 1% of battery change. New events **1030–1034** for self-update. |

Full details: **[CHANGELOG.md](CHANGELOG.md)** · Upgrade notes: **[Wiki › Upgrading from 2.0](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Upgrading-from-2.0)**.

---

## Highlights

- 🛠️ **Integrity repair** — `DISM /Online /Cleanup-Image` (`RestoreHealth`, `Smart`, `ScanHealth`, `CheckHealth`) with optional `/Source` + `/LimitAccess` for WSUS/offline environments, `sfc /scannow` or `/verifyonly` with language-independent `CBS.log` parsing and automatic escalation (SFC fails → DISM RestoreHealth → second SFC pass), optional WinSxS `StartComponentCleanup` (with `/ResetBase`), and an **Audit-only** mode for pilot rings.
- 🧹 **Silent Disk Cleanup** — every one of the **28 “Clean up system files” categories**, selectable per policy (`cleanmgr /sagerun:4242` in Session 0), with exact freed-bytes measurement, plus optional multi-user cleanup of `%TEMP%`, Recycle Bin, `C:\Windows\Temp` and the Windows Update download cache.
- 🗓️ **Flexible scheduling** — daily, weekly (any weekdays), biweekly, monthly on a fixed day, monthly on the Nth weekday (e.g. *3rd Wednesday*, after Patch Tuesday) and every N hours, with deterministic per-device jitter and an optional maintenance window.
- 🔁 **Resilience** — runs missed windows at the next boot/wake, saves a **step-level checkpoint journal** on shutdown and resumes only the unfinished step, with an anti-loop limit.
- 🛡️ **Safeguards** — battery threshold or AC requirement, Battery Saver, metered networks, minimum free space, pending-restart deferral, CPU priority and a global timeout.
- 🔄 **Self-update** — scheduled, verified, transactional MSI upgrades without re-uploading the app (v2.1+).
- ⚡ **Real-time policy** — `RegNotifyChangeKeyValue` applies Intune/GPO changes and on-demand run tokens in under a second.
- 📄 **Intune-native logs** — CMTrace log, DISM/SFC logs and a JSON summary in `C:\ProgramData\Microsoft\IntuneManagementExtension\Logs` (included in *Collect diagnostics*), plus Windows Event Log entries.
- 🧩 **Zero dependencies** — C# on .NET Framework 4.8 (in-box on Windows 10 1903+/11), no PowerShell at runtime, works under AppLocker/WDAC script restrictions.

---

## How it works

```mermaid
flowchart LR
    subgraph Admin["Microsoft Intune / Group Policy"]
        ADMX["WinAutoRepair.admx / .adml<br/>configuration profile"]
        PKG["WinAutoRepair.msi<br/>(or .intunewin)"]
    end

    subgraph Device["Windows 10 / 11 / Server — Session 0 (SYSTEM)"]
        POL[("HKLM\\SOFTWARE\\Policies\\WinAutoRepair")]
        SVC["WinAutoRepair service<br/>WinAutoRepair.exe (x64)"]
        STATE[("HKLM\\SOFTWARE\\WinAutoRepair<br/>state + checkpoint journal")]
        RUN["Cleanmgr · DISM · SFC<br/>(Below Normal priority)"]
        LOGS["IME\\Logs\\WinAutoRepair*.log<br/>Summary.json · Event Log"]
        UPD["Self-update<br/>GitHub · HTTPS · UNC"]
    end

    PKG -->|installs| SVC
    ADMX -->|writes| POL
    POL ==>|RegNotifyChangeKeyValue| SVC
    SVC <--> STATE
    SVC --> RUN --> LOGS
    SVC -.->|scheduled, verified msiexec| UPD
```

Architecture, state machine and MSI internals: **[docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)**.

---

## Requirements

| Item | Requirement |
|---|---|
| Operating system | Windows 10 / 11 (x64) or Windows Server 2016 – 2025 |
| Runtime | .NET Framework 4.8 or later (in-box on Windows 10 1903+, Windows 11 and Server 2022+; the MSI checks it) |
| Management | Microsoft Intune (*Imported Administrative templates*) or Active Directory Group Policy |
| Rights | Installs per-machine; the service runs as `LocalSystem` |

---

## Quick start with Microsoft Intune

Download the latest **[release](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest)**: `WinAutoRepair.intunewin`, `WinAutoRepair.msi`, `WinAutoRepair-ADMX.zip`, `WinAutoRepair-IntuneScripts.zip`, `WinAutoRepair-update.json` and `SHA256SUMS.txt`.

**1. Deploy the agent** — *Apps › Windows › Add › Windows app (Win32)* with `WinAutoRepair.intunewin`:

| Setting | Value |
|---|---|
| Install command | `msiexec /i "WinAutoRepair.msi" /qn /norestart` |
| Uninstall command | `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Uninstall-WinAutoRepair.ps1` (included in the `.intunewin`; removes the product by UpgradeCode, so it keeps working after self-updates) |
| Install behavior | System |
| Detection rule | **Custom script** `Intune/Win32App/Detect-WinAutoRepair.ps1` (version ≥ baseline) — recommended, required if you enable self-update. MSI product-code detection also works when you do **not** use self-update. |
| Assignment | Required, device groups |

> A line-of-business (LOB) MSI upload also works (`/qn /norestart`), but LOB apps detect by product code — do not combine them with self-update. See **[Deploy with Intune](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Deploy-with-Intune)**.

**2. Import the templates** — *Devices › Configuration › Import ADMX*: `ADMX/WinAutoRepair.admx` + `ADMX/en-US/WinAutoRepair.adml` (Intune accepts only the en-US ADML).

**3. Create the profile** — *Create › New policy › Windows 10 and later › Templates › Imported Administrative templates*, open **Computer Configuration › WinAutoRepair (SFC, DISM and Disk Cleanup)**. A good production baseline:

| Category | Setting |
|---|---|
| 01 - Agent and Activation | **Enable WinAutoRepair automatic maintenance agent** = Enabled, *Full Maintenance + Configured Cleanups* |
| 02 - Schedule | **Maintenance schedule** = Enabled, Weekly, Wednesday 02:00, jitter 30 min |
| 03 - Resilience | Enabled, catch-up + resume + checkpoints (defaults) |
| 04 - Safeguards | Not configured (runs on battery ≥ 20%) — or Enabled with *Require AC power* for strict laptop policies |
| 05 - Repair | Cleanup → DISM → SFC · DISM `RestoreHealth` (or `Smart`) · SFC `/scannow` |
| 06 - Cleanup | **Disk Cleanup (cleanmgr)** = Enabled (default categories) |
| 07 - Logs | Not configured (IME logs folder, CMTrace, JSON, Event Log) |
| 08 - Self-Update | **Agent self-update** = Enabled, GitHub Releases, stable · **Self-update schedule** = Weekly, Tuesday 12:00, jitter 120 min |

**4. (Optional) Monitor** — *Remediations* with `Intune/Remediation/*.ps1` and *Custom compliance* with `Intune/Compliance/*`. Step-by-step: **[Wiki › Deploy with Intune](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Deploy-with-Intune)**.

---

## Deploying with Group Policy

1. Copy `ADMX/WinAutoRepair.admx` to the Central Store (`\\<domain>\SYSVOL\<domain>\Policies\PolicyDefinitions`) and the `en-US` / `pt-BR` ADML files to their language folders.
2. Assign `WinAutoRepair.msi` with *Computer Configuration › Policies › Software Settings › Software installation* (**Assigned**), or deploy it with your software distribution tool (`msiexec /i WinAutoRepair.msi /qn /norestart`).
3. Configure **Computer Configuration › Policies › Administrative Templates › WinAutoRepair (SFC, DISM and Disk Cleanup)**.

For stand-alone machines, `msiexec /i WinAutoRepair.msi /qn INSTALL_LOCAL_ADMX=1` also copies the templates into `C:\Windows\PolicyDefinitions` (remembered on upgrades). Details: **[Wiki › Deploy with Group Policy](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Deploy-with-Group-Policy)**.

---

## Policy catalog

All policies are machine policies under `HKLM\SOFTWARE\Policies\WinAutoRepair`. Every policy is tri-state: *Not configured* = engine default, *Enabled* = your values, *Disabled* = explicit off (where applicable).

| Category | Policy | Registry |
|---|---|---|
| **01 - Agent and Activation** | Enable WinAutoRepair automatic maintenance agent | `Enabled`, `OperationMode` |
| | Immediate on-demand execution (remote trigger token) | `OnDemand\*` |
| **02 - Schedule and Maintenance Window** | Maintenance schedule (6 frequencies, days, time, jitter) | `Schedule\*` |
| | Allowed hours (maintenance window) | `MaintenanceWindow\*` |
| **03 - Resilience** | Powered-off catch-up and post-restart resume | `Resilience\*` |
| **04 - Safeguards** | Power, metered network, disk space and CPU priority | `Safeguards\*` |
| **05 - System Integrity Repair** | Execution strategy and order · DISM · WinSxS cleanup · SFC | `Repair\*`, `DISM\*`, `WinSxSCleanup\*`, `SFC\*` |
| **06 - Silent Disk Cleanup** | Disk Cleanup (28 categories) · Multi-user profile cleanup | `Cleanmgr\*`, `ProfileCleanup\*` |
| **07 - Logs and Post-Execution** | Intune (IME) logs, JSON and Event Log · Post-repair restart | `Logging\*`, `Reboot\*` |
| **08 - Agent Self-Update** *(2.1)* | Agent self-update (WinAutoRepair.msi) · Self-update schedule | `SelfUpdate\*`, `SelfUpdate\Schedule\*` |

Every value, range and default: **[docs/POLICIES.md](docs/POLICIES.md)** (generated from the ADMX/ADML and verified by unit tests).

---

## Power behavior

| Configuration | On AC power | On battery |
|---|---|---|
| *Safeguards* **Not configured / Disabled** (default) | Runs | Runs while battery ≥ **20%**; waits below it |
| *Minimum battery charge* = `0` | Runs | Always runs |
| *Require AC power* checked | Runs | Waits for the charger (starts as soon as it is plugged in) |
| *Pause while Battery Saver is on* checked | Runs | Waits while Battery Saver / Energy Saver is on |

Desktops and VMs without a battery are never affected. An on-demand token with *Bypass safeguards* ignores all of these. Read more: **[Wiki › Power and Safeguards](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Power-and-Safeguards)**.

---

## Scheduling

| Frequency | Example |
|---|---|
| Daily | Every day at 02:00 |
| Weekly | Monday, Wednesday and Friday at 02:00 |
| Biweekly | Every other week on Wednesday |
| Monthly (fixed day) | Day 15 at 03:00 (day 31 runs on the last day of shorter months) |
| Monthly (Nth weekday) | 3rd Wednesday at 02:00 — one week after Patch Tuesday |
| Every N hours *(2.1)* | Every 6 hours from 00:30 → 00:30, 06:30, 12:30, 18:30 |

Add up to 240 minutes of deterministic jitter per device and an optional maintenance window (e.g. 18:00–07:00). Read more: **[Wiki › Scheduling](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Scheduling)**.

---

## Agent self-update

Enable **08 - Agent Self-Update › Agent self-update** and the service keeps `WinAutoRepair.msi` current by itself, on its own **Self-update schedule** (same frequencies as maintenance, default *Tuesday 12:00 + up to 120 min jitter*).

```mermaid
sequenceDiagram
    participant S as WinAutoRepair service (SYSTEM)
    participant R as Source (GitHub / HTTPS / UNC)
    participant M as Windows Installer
    S->>S: scheduled window reached, safeguards OK, no maintenance running
    S->>R: read WinAutoRepair-update.json (or API / manifest / share)
    R-->>S: version, MSI URL, SHA-256
    S->>R: download WinAutoRepair.msi → %ProgramData%\WinAutoRepair\Updates (SYSTEM/Admins ACL)
    S->>S: verify SHA-256 / Authenticode, UpgradeCode, ProductVersion > installed
    S->>M: msiexec /i /qn /norestart (event 1032)
    M->>S: stop service → MajorUpgrade → start new version
    S->>S: new version confirms success (event 1031) or records failure (1033)
```

| Option | Values |
|---|---|
| Mode | Download, validate and install · Check and report only |
| Source type | GitHub Releases (official repo or `owner/repo`) · HTTPS URL (`.msi` or JSON manifest) · File share / UNC |
| Channel | Stable · Stable + pre-releases (GitHub) |
| Pin to version | e.g. `2.1.0` for ring-based rollouts; blank = latest |
| Integrity | SHA-256 (policy, `SHA256SUMS.txt`, `.sha256`, manifest) **or** valid Authenticode; optional *Require signature* and signer thumbprint pinning |
| Network | Machine proxy or explicit proxy URL · optional *Defer on metered networks* |
| Power / timing | Respect safeguards (policy 04) · catch up after missed windows |

Manual control: `WinAutoRepair.exe update --check` (exit code `10` = update available) and `WinAutoRepair.exe update --now`. A version that fails twice is skipped until a newer one exists; downgrades are blocked by the MSI. Full guide, enterprise hosting (Azure Blob, internal web, file share) and Intune detection guidance: **[Wiki › Agent Self-Update](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Agent-Self-Update)**.

---

## Resilience and checkpoints

| Situation | What the service does |
|---|---|
| Device off at the scheduled time | At the next boot, waits `BootDelayMinutes` (default 5) and runs the missed window (*CatchUp*), up to `CatchUpMaxAgeDays`. |
| Asleep / hibernated | Wakes on the power-resume event and runs the missed window. |
| Restart, shutdown or power loss mid-cycle | `OnShutdown` stops child processes, saves completed steps and marks the run `Interrupted` (event 1011); the next boot resumes **only the unfinished step**, up to `MaxResumeAttempts`. |
| Restart pending (Windows Update) | Runs cleanup, defers DISM/SFC (avoids CBS `0x800F082F`) and repairs right after the reboot. |
| Low battery / AC required | Defers (event 1003) and starts on the power-status-change event. |
| Metered connection | Runs DISM `ScanHealth` instead of downloading repair content (unless a local `/Source` is set). |

---

## Logs, events and monitoring

Default folder: `C:\ProgramData\Microsoft\IntuneManagementExtension\Logs` (collected by Intune *Collect diagnostics*).

| File | Content |
|---|---|
| `WinAutoRepair.log` | Main CMTrace/OneTrace log (UTF-8 BOM, rotation) |
| `WinAutoRepair-DISM.log` | DISM session log (`/LogLevel:3`) |
| `WinAutoRepair-SFC.log` | `[SR]` lines extracted from `CBS.log` |
| `WinAutoRepair-Summary.json` | Machine-readable result of the last cycle |
| `WinAutoRepair-SelfUpdate-msiexec.log` | Verbose msiexec log of the last self-update *(2.1)* |

**Event Log** (*Application*, source `WinAutoRepair`): `1000` success · `1001` warning · `1002` failure · `1003` deferred · `1010` cycle started · `1011` interrupted/checkpoint saved · `1020` service started · `1021` uninstalled · `1030` update available · `1031` updated · `1032` installing update · `1033` update failed · `1034` update package rejected.

Ready-made **Remediations** (`Intune/Remediation`) and **Custom compliance** (`Intune/Compliance`) scripts surface health in the Intune portal. Read more: **[Wiki › Logs, Events and Monitoring](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Logs-Events-and-Monitoring)**.

---

## Command line

`C:\Program Files\WinAutoRepair\WinAutoRepair.exe` (also registered in *App Paths*):

```powershell
WinAutoRepair.exe status [--json]      # service, schedule, next run, last result, self-update state
WinAutoRepair.exe policy [--json]      # effective policy read from the registry
WinAutoRepair.exe trigger              # ask the SYSTEM service to start a cycle now
WinAutoRepair.exe run [--force] [--audit | --repair-only | --cleanup-only]   # interactive run (admin)
WinAutoRepair.exe update [--check] [--json]   # check the update source (0 = current, 10 = update available, 1 = failure)
WinAutoRepair.exe update --now         # ask the service to download, verify and install the update now
WinAutoRepair.exe version
```

Full reference: **[Wiki › Command Line](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Command-Line)**.

---

## Screenshots

<details>
<summary><b>Show real screenshots (Group Policy editor, services, registry, CMTrace, console)</b></summary>

<p align="center"><img src="docs/images/screens/gpedit-tree.png" alt="WinAutoRepair policy tree in the Group Policy editor" width="100%"></p>
<p align="center"><img src="docs/images/screens/gpedit-schedule.png" alt="Maintenance schedule policy" width="100%"></p>
<p align="center"><img src="docs/images/screens/gpedit-resilience.png" alt="Resilience and checkpoint policy" width="100%"></p>
<p align="center"><img src="docs/images/screens/gpedit-cleanmgr.png" alt="Disk Cleanup category selection" width="100%"></p>
<p align="center"><img src="docs/images/screens/services-msi.png" alt="WinAutoRepair Maintenance Agent service" width="100%"></p>
<p align="center"><img src="docs/images/screens/regedit.png" alt="Policy values under HKLM\SOFTWARE\Policies\WinAutoRepair" width="100%"></p>
<p align="center"><img src="docs/images/screens/cmtrace.png" alt="WinAutoRepair.log in CMTrace" width="100%"></p>
<p align="center"><img src="docs/images/screens/console-run.png" alt="Interactive maintenance run" width="100%"></p>
<p align="center"><img src="docs/images/screens/console-status.png" alt="Agent status" width="100%"></p>

<sub>Screenshots were captured on v2.0; the 2.1 templates add category 08 and the new options described above.</sub>
</details>

---

## Building from source

Prerequisites on Windows: **.NET 8 SDK** (WiX Toolset v5 and `IntuneWinAppUtil.exe` are restored/downloaded automatically).

```powershell
dotnet test .\WinAutoRepair.sln -c Release      # unit tests + ADMX/ADML/C# parity
.\tools\Build-Release.ps1                       # dist\: MSI, .intunewin, ADMX/Intune ZIPs, update manifest, SHA256SUMS.txt
```

The product version lives only in **`Directory.Build.props`**; tests fail if `WarConstants.Version`, the MSI or the detection script drift. CI builds the MSI and runs end-to-end Pester tests (install, service, real SYSTEM runs, self-update validation, uninstall) on Windows Server 2022 and 2025. Read more: **[Wiki › Building from Source](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Building-from-Source)**.

---

## Troubleshooting

| Symptom | Check |
|---|---|
| Scheduled cycle did not start | `WinAutoRepair.exe status`: *Política Habilitada* must be *Sim (Ativo)*; *Adiamento Ativo* shows battery, window or Battery Saver reasons. (Console and log messages are in Portuguese; field names are listed in the [Command Line](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Command-Line) page.) |
| DISM `0x800F081F` / `0x800F0906` / `0x800F0954` | No access to repair content: set **DISM › Repair source** to `WIM:\\server\share\install.wim:1` (+ *Limit access*). |
| Self-update says *no integrity evidence* | Publish `SHA256SUMS.txt` / `.sha256` next to the MSI, use a JSON manifest with `sha256`, set *Expected SHA-256* or sign the MSI. |
| Intune shows the app as *failed* after a self-update | Switch the Win32 detection rule to `Detect-WinAutoRepair.ps1` (version ≥ baseline). |
| Importing the new ADMX in Intune fails | Intune does not replace an imported ADMX in place: remove the profiles that use it, delete the old template, then import `WinAutoRepair.admx` + `en-US` ADML again. |

More: **[Wiki › Troubleshooting](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Troubleshooting)** · **[FAQ](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/FAQ)**.

---

## Documentation

| | English | Português |
|---|---|---|
| Wiki | [Home](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki) | [Início](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Inicio) |
| Policy reference | [docs/POLICIES.md](docs/POLICIES.md) | [docs/POLICIES.pt-BR.md](docs/POLICIES.pt-BR.md) |
| Architecture | [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | [docs/ARCHITECTURE.pt-BR.md](docs/ARCHITECTURE.pt-BR.md) |
| Security | [SECURITY.md](SECURITY.md) | [SECURITY.md](SECURITY.md#português) |
| Changelog | [CHANGELOG.md](CHANGELOG.md) | [CHANGELOG.md](CHANGELOG.md) |

---

## License

Released under the **[MIT License](LICENSE)** © Sérgio Sant'Ana Júnior.
