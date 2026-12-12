<p align="center">
  <b>English</b> · <a href="README.pt-BR.md">Português (Brasil)</a> · <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/wiki">Wiki</a> · <a href="docs/POLICIES.md">Policy reference</a> · <a href="docs/ARCHITECTURE.md">Architecture</a> · <a href="SECURITY.md">Security</a> · <a href="CHANGELOG.md">Changelog</a>
</p>

<p align="center"><img src="docs/images/cover.png" alt="Intune-WinAutoRepair 3.0: silent Windows repair and real disk cleanup, driven by Intune" width="100%"></p>

<p align="center">
  <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/actions/workflows/ci.yml"><img src="https://github.com/sesantanajr/Intune-WinAutoRepair/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest"><img src="https://img.shields.io/github/v/release/sesantanajr/Intune-WinAutoRepair?label=release&logo=windows" alt="Latest release"></a>
  <img src="https://img.shields.io/badge/Windows%2011-24H2%2B%20(build%2026100)-0078D4?logo=windows11" alt="Windows 11 24H2 or later">
  <img src="https://img.shields.io/badge/installer-MSI%20x64%20%2B%20.intunewin-0078D4?logo=windows" alt="MSI installer">
  <img src="https://img.shields.io/badge/runs%20as-NT%20AUTHORITY%5CSYSTEM-00A4EF" alt="SYSTEM service">
  <img src="https://img.shields.io/badge/managed%20by-Intune%20%26%20GPO%20(ADMX)-0078D4" alt="Intune and GPO">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-green" alt="MIT"></a>
</p>

# Intune-WinAutoRepair

**A maintenance agent for Windows 11 24H2 and later that cleans every user profile, repairs the component store and system files with DISM and SFC, and is configured only through ADMX policies in Microsoft Intune or Group Policy.**

WinAutoRepair is a native Windows service (`WinAutoRepair.exe`, .NET Framework 4.8, x64, running as `NT AUTHORITY\SYSTEM`) installed by a 64-bit Windows Installer package (`WinAutoRepair.msi`). There is no console to log in to and no script to schedule: you import two template files, set eight policies, and deploy the MSI as a Win32 app. On the schedule you define, the service frees disk space in **every user profile**, runs **DISM** and **SFC**, writes CMTrace logs and a JSON summary to the Intune Management Extension logs folder, and goes back to sleep. It never restarts the device.

## Why 3.0

| | 3.0 |
|---|---|
| **Cleanup that really cleans** | 2.x relied on `cleanmgr`, which when run as SYSTEM only sees the SYSTEM profile, so users' temp folders, browser caches, crash dumps and Recycle Bins stayed on disk. In 3.0 a native cleaner walks **every profile** (local, domain and Entra ID) and the Disk Cleanup handlers of the enabled groups still run in the SYSTEM service. |
| **Verified repair** | `DISM /RestoreHealth`, then `SFC /scannow`, then a second SFC pass when the first one repaired files or could not repair everything. CI proves it end to end: it corrupts a protected system file, stops the service in the middle of DISM, and checks that the cycle resumes and SFC restores the original file. |
| **Uninstall protection that works with Intune** | With a password set by policy, `msiexec /x` without it fails with error 1603 and rolls back. The Intune Win32 uninstall command takes the password, so a mass uninstall still works. Upgrades and self-updates are never blocked. |
| **Self-update driven by ADMX** | Source, version pin, signer thumbprint and schedule are policy settings. Every package is verified (SHA-256 and/or Authenticode, product identity, version) before `msiexec` runs, and downgrades are never installed. |
| **100% silent** | A service in Session 0. DISM, SFC and `cleanmgr` run hidden, at below-normal priority, inside a Job Object. No user interface and no prompts, and the agent never restarts the device (event 1004 reports that a restart is needed). |
| **One supported platform** | Windows 11, version 24H2 (build 26100) or later, 64-bit. The MSI refuses anything older, so there is one behavior to test and CI tests it. |

> **Upgrading from 2.x:** the ADMX was rewritten (8 policies in one category instead of 16 in 8), so **2.x policy values are ignored** and the settings must be configured again. Remove the profiles that use the 2.x template and the 2.x template itself before importing the 3.0 files (replacing an imported ADMX in place is not something this project tests). See the [upgrade page in the wiki](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Upgrading-from-2.x) and the [changelog](CHANGELOG.md#300---2026-12-12).

## Download

Version **3.0.0**. Direct links to the files of the [latest release](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest):

| File | What it is for |
|---|---|
| [**WinAutoRepair.msi**](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/WinAutoRepair.msi) | The agent: 64-bit Windows Installer package (silent: `msiexec /i WinAutoRepair.msi /qn`) |
| [**WinAutoRepair.intunewin**](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/WinAutoRepair.intunewin) | The same MSI packaged for an Intune Win32 app, with the uninstall script |
| [**WinAutoRepair.admx**](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/WinAutoRepair.admx) | Policy template: upload it in Intune (*Import ADMX*) or copy it to `PolicyDefinitions` |
| [**WinAutoRepair.adml**](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/WinAutoRepair.adml) | English (en-US) language file for the template, uploaded together with the ADMX |
| [WinAutoRepair-ADMX.zip](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/WinAutoRepair-ADMX.zip) | The ADMX and `en-US\WinAutoRepair.adml` in their folder layout |
| [WinAutoRepair-IntuneScripts.zip](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/WinAutoRepair-IntuneScripts.zip) | Detection, uninstall, remediation and custom compliance scripts |
| [SHA256SUMS.txt](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/SHA256SUMS.txt) | SHA-256 of every file, to verify the download |

## Contents

- [Download](#download)
- [Requirements](#requirements)
- [Quick start with Microsoft Intune](#quick-start-with-microsoft-intune)
- [The eight policies](#the-eight-policies)
- [How a maintenance cycle works](#how-a-maintenance-cycle-works)
- [Uninstall protection](#uninstall-protection)
- [Agent self-update](#agent-self-update)
- [What it looks like on a device](#what-it-looks-like-on-a-device)
- [Command line](#command-line)
- [Logs and events](#logs-and-events)
- [Group Policy](#group-policy)
- [Security](#security)
- [How it is tested](#how-it-is-tested)
- [Building from source](#building-from-source)
- [Documentation](#documentation)

---

## Requirements

| Item | Requirement |
|---|---|
| Operating system | Windows 11, version 24H2 (build 26100) or later, 64-bit. The MSI checks the build number, not the edition (CI runs on Windows Server 2025, which is also build 26100). On an older build the installation fails with error 1603; CI verifies this on Windows Server 2022, build 20348. |
| Runtime | .NET Framework 4.8 or later (in the box on Windows 11; the MSI checks it) |
| Management | Microsoft Intune (*Imported Administrative templates*) or Active Directory Group Policy |
| What is installed | Per machine, in `C:\Program Files\WinAutoRepair`: the service `WinAutoRepair` ("WinAutoRepair Maintenance Agent", `LocalSystem`, delayed automatic start, restart after 60 seconds on failure), the templates in `C:\Program Files\WinAutoRepair\PolicyDefinitions`, and the `App Paths` entry for `WinAutoRepair.exe` |

Installing the MSI on its own does nothing yet: until the **Enable automatic maintenance** policy is *Enabled* there are no scheduled runs, and self-update and uninstall protection are off by default too.

---

## Quick start with Microsoft Intune

Download the latest **[release](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest)**. It contains `WinAutoRepair.intunewin`, `WinAutoRepair.msi`, `WinAutoRepair.admx`, `WinAutoRepair.adml`, `WinAutoRepair-ADMX.zip`, `WinAutoRepair-IntuneScripts.zip`, `WinAutoRepair-update.json` and `SHA256SUMS.txt`.

**1. Import the templates.** *Devices › Configuration › Import ADMX*: upload `ADMX/WinAutoRepair.admx` together with `ADMX/en-US/WinAutoRepair.adml` (both are in `WinAutoRepair-ADMX.zip`) and wait for the status *Available*. Only the en-US ADML is shipped, so policy and option names are in English in Intune and in Group Policy.

<p align="center"><img src="docs/images/intune/01-import-admx.png" alt="WinAutoRepair.admx 3.0 imported and Available in Intune" width="80%"></p>

**2. Create the configuration profile.** *Create › New policy › Windows 10 and later › Templates › Imported Administrative templates* (Intune uses that platform name for Windows 11 too). The settings are under **Computer Configuration › WinAutoRepair**. A sensible first baseline:

| Setting | Suggested baseline |
|---|---|
| **Enable automatic maintenance** | Enabled, Operation mode *Full* |
| **Maintenance schedule** | Enabled, Weekly, Wednesday 02:00, random delay 30 minutes, catch-up on (these are also the defaults) |
| **Disk cleanup** | Enabled with the defaults, or Not configured |
| **Agent self-update** | Optional. Enabled with an empty source follows the official GitHub releases |
| **Uninstall protection** | Optional. Enabled with a `sha256:<hex>` value (see below) |

Everything you leave *Not configured* uses the built-in defaults listed in the [policy reference](docs/POLICIES.md). The settings are device settings: assign the profile to **device** groups.

<p align="center"><img src="docs/images/intune/03-settings-list.png" alt="The WinAutoRepair category with its eight settings, all Not configured" width="80%"></p>

<p align="center"><img src="docs/images/intune/15-settings-enabled.png" alt="The same eight settings with the state Enabled" width="80%"></p>

**3. Deploy the agent as a Win32 app** with `WinAutoRepair.intunewin`:

| Setting | Value |
|---|---|
| Install command | `msiexec /i "WinAutoRepair.msi" /qn /norestart` |
| Uninstall command | `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Uninstall-WinAutoRepair.ps1 -Password "<uninstall password>"`. The script is inside the `.intunewin`; drop `-Password` when uninstall protection is off. |
| Install behavior | System |
| Requirements | Operating system architecture: 64-bit. The MSI itself refuses builds older than 26100 (the install attempt fails with error 1603), so no further requirement rule is needed for correctness. |
| Detection rule | **Custom script** `Intune/Win32App/Detect-WinAutoRepair.ps1` (from `WinAutoRepair-IntuneScripts.zip`). It accepts any version at or above the `$RequiredVersion` set in the script (edit it to the version of the package you upload), so it keeps working after a self-update. |
| Assignment | Required, device groups |

> Do not use MSI product-code detection together with self-update: every version has a new product code. The uninstall script finds the product through the fixed `UpgradeCode`, so it also keeps working after self-updates.

**4. Monitor (optional).** *Remediations* with `Intune/Remediation/*.ps1` and *Custom compliance* with `Intune/Compliance/*` surface the last result, failures and stale devices in the portal.

Step by step with every screen: **[Wiki › Deploy with Intune](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Deploy-with-Intune)**.

---

## The eight policies

All policies live in one category, **Computer Configuration › Administrative Templates › WinAutoRepair**, and write to `HKLM\SOFTWARE\Policies\WinAutoRepair`. The agent reads them live (within seconds, no restart). *Disabled* and *Not configured* behave the same: the built-in defaults apply, which for policies 1, 3, 7 and 8 means the feature is off.

| # | Policy | Purpose | Key defaults |
|---|---|---|---|
| 1 | **Enable automatic maintenance** | Turns scheduled maintenance on. Operation mode *Full* (cleanup, then repair), *Repair only*, *Disk cleanup only* or *Audit only*; verbose logging | Off. Mode Full, verbose off |
| 2 | **Maintenance schedule** | Daily, weekly, every two weeks, monthly on a day, monthly on the Nth weekday, or every N hours; hour and minute; random delay; catch-up | Weekly, Wednesday 02:00, random delay up to 30 min, catch-up on |
| 3 | **Run maintenance now (on demand)** | One run per new *Run token*, with a scope, even when scheduled maintenance is off; optionally ignores the power and network conditions | Off. Scope Full, conditions respected |
| 4 | **Power and network conditions** | Require AC power, minimum battery charge, pause during Battery Saver, no repair download on metered networks | AC not required, minimum 20 %, Battery Saver ignored, metered networks skip the repair download |
| 5 | **System repair (DISM and SFC)** | DISM repair source (WIM, ESD or folder) and *use only the repair source* (`/LimitAccess`) | Empty: Windows Update, or WSUS as configured |
| 6 | **Disk cleanup** | Cleanup groups, Recycle Bin age, minimum file age | Every group on except Previous Windows installation, Old driver packages and Reset base; Recycle Bin items deleted more than 30 days ago; files newer than 2 days kept |
| 7 | **Agent self-update** | Source, version pin, signer thumbprint and its own schedule | Off. Empty source = official GitHub releases; weekly, Tuesday 12:00, delay up to 120 min |
| 8 | **Uninstall protection** | Password, or `sha256:<hex>`, required to uninstall | Off |

Every option, registry value, range and default is in the **[policy reference](docs/POLICIES.md)** (generated from the ADMX/ADML) and in the **[wiki policy reference](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Policy-Reference)**.

---

## How a maintenance cycle works

A cycle starts from one of five sources, in this priority order: resuming an interrupted cycle, a repair that was deferred for a pending restart, an on-demand run (**Run maintenance now**, a new *Run token*), a local `trigger`, and the schedule (including catch-up of an occurrence missed while the device was off). Only one cycle runs at a time on a device.

Before it starts, the cycle checks the **power and network conditions** (policy 4). Then, in *Full* mode:

1. **Disk cleanup**, as SYSTEM, in two parts: a **native cleaner** over every profile, the Windows and system-service temp folders and the Recycle Bin of every fixed drive; then the **Disk Cleanup handlers** (`cleanmgr /sagerun:4242`) of the enabled groups.
2. **Repair**: `DISM /RestoreHealth`, `SFC /scannow`, and a second SFC pass when needed.
3. **Component store cleanup** (`DISM /StartComponentCleanup`), at most every 7 days, never with a restart pending.
4. **Result**: event 1000 (success), 1001 (warning) or 1002 (failure), the CMTrace log and `WinAutoRepair-Summary.json`. Event 1004 is added when a restart is needed.

### Disk cleanup

<table><tr>
<td width="46%"><img src="docs/images/intune/09-cleanup.png" alt="Disk cleanup policy in Intune with its default values"></td>
<td valign="top">

The native cleaner visits every profile listed in the registry (local, domain and Entra ID accounts), so it also reaches users who are not signed in.

Groups: temporary files, browser caches (Edge, Chrome, Brave, Firefox, the new Teams cache, INetCache), Windows Update files and component store cleanup, error reports and crash dumps, system caches (thumbnails, shaders, Defender history), the Recycle Bin, and the opt-in *Previous Windows installation*, *Old driver packages* and *Reset base*.

**The Disk Cleanup handlers (`cleanmgr`) run only inside the SYSTEM service.** `cleanmgr` is built for an interactive user and can wait forever on a hidden window outside SYSTEM, so a console `WinAutoRepair.exe run` skips that step ("Disk Cleanup handlers run only in the SYSTEM service") and still runs the native cleaner and the component store cleanup. The opt-in groups *Previous Windows installation* and *Old driver packages* are carried out by those handlers, so they take effect only for runs started by the service (schedule, on demand, `trigger`).

</td></tr></table>

What the cleanup never does: follow links or junctions, delete files in use, touch files newer than the minimum age (2 days by default, measured by the newer of creation and last write time), or touch cookies, passwords, bookmarks, history and extensions. The Recycle Bin is cleaned by deletion date: items deleted more recently than the configured number of days (30 by default) stay. *Audit only* measures what would be freed and deletes nothing. Details: **[Wiki › Disk Cleanup](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Disk-Cleanup)**.

### System repair

1. `DISM /Online /Cleanup-Image /RestoreHealth` (with your repair source and `/LimitAccess` when configured).
2. `SFC /scannow`.
3. A second SFC pass when the first one repaired files or could not repair everything.

Guardrails: a **pending restart defers the repair** to just after the next boot; on a **metered network** without a local source DISM only runs `/ScanHealth`; less than 1 GB free on the system drive fails the repair instead of starting it; the agent **never restarts the device** and raises event 1004 when a restart is needed. *Ignore power and network conditions* (policy 3, or `run --force`) also skips the pending-restart deferral and the free-space check. Details: **[Wiki › Repair: DISM and SFC](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Repair-DISM-and-SFC)**.

### Interruptions

If a restart, shutdown or power loss interrupts a cycle, the service ends the tool tree, keeps a checkpoint per step and resumes at the unfinished step after the next boot (at most 3 attempts, so a failing cycle cannot loop). An on-demand run started with *Ignore power and network conditions* resumes with the same bypass; a scheduled run resumes under the normal conditions.

---

## Uninstall protection

<table><tr>
<td width="46%"><img src="docs/images/intune/14-uninstall-protection.png" alt="Uninstall protection policy in Intune with a sha256 value"></td>
<td valign="top">

With the policy enabled and a password set, removing the agent without the password fails with Windows Installer error **1603**, the uninstall is rolled back and event **1022** is logged. A correct password logs event **1023**. Upgrades and self-updates are never blocked.

```powershell
# Intune Win32 app uninstall command
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Uninstall-WinAutoRepair.ps1 -Password "your password"

# Without Intune
msiexec /x {ProductCode} UNINSTALL_PASSWORD="your password" /qn
```

To mass-uninstall without a password, set the policy to *Disabled* for the group, wait for it to apply, then uninstall.

</td></tr></table>

The check runs inside the MSI as a deferred SYSTEM custom action (`WinAutoRepair.exe uninstall-check`) before anything is removed. The `UNINSTALL_PASSWORD` property and the action's command line are hidden, so the password is not written to the MSI log. The service restricts `HKLM\SOFTWARE\Policies\WinAutoRepair\UninstallProtection` to SYSTEM (full control) and Administrators (read).

Store the policy value as `sha256:<64 hex characters>` so the plain password never sits on the devices; the uninstall command still carries the plain password, which Intune keeps in the app definition and which can appear in the Intune Management Extension logs. This is **tamper resistance against users and accidental removal, not a boundary against local administrators**. Read the caveats in [SECURITY.md](SECURITY.md#uninstall-protection) and the [wiki page](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Uninstall-Protection).

---

## Agent self-update

The service can update itself on its own schedule (policy 7). The **Source** (empty = the official GitHub releases) can be `owner/repo`, an HTTPS URL to `WinAutoRepair-update.json` or `WinAutoRepair.msi`, or a UNC path or folder. Optionally pin a version and a signer thumbprint.

Before `msiexec` runs, every package is verified:

- **Integrity evidence is mandatory**: a SHA-256 from the release (`SHA256SUMS.txt`, a `.sha256` file or the manifest) that matches, and/or a valid **Authenticode** signature. With a signer thumbprint set, the signature is mandatory and its certificate must match.
- **Product identity**: the MSI `ProductName` is `WinAutoRepair`, its `UpgradeCode` is this product's, and its `ProductVersion` equals the version the source announced.
- **Version**: newer than the installed version, or exactly the pinned version. **Downgrades are never installed.**

A scheduled update waits while maintenance runs, waits for an unmetered network and honors the power conditions, and it is confirmed after the service restarts (events 1030 to 1034). `WinAutoRepair.exe update --now` starts an update immediately, even when the policy is not enabled; it skips the power and metered-network conditions but still waits for a running maintenance cycle. The official releases are **not Authenticode-signed**, so with the default source the evidence is the SHA-256 published in the same release; to pin a signer, sign the MSI with your own certificate and host it on a source you control (see [SECURITY.md](SECURITY.md#self-update-integrity)). Details: **[Wiki › Agent Self-Update](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Agent-Self-Update)**.

---

## What it looks like on a device

These screenshots were captured on a Windows Server 2025 runner (build 26100, the same servicing base as Windows 11 24H2) with the 3.0.0 MSI and templates installed; the capture is automated by the [screenshots workflow](.github/workflows/screenshots.yml), which refreshes them whenever the capture tool changes.

**Local Group Policy Editor.** The templates add one category with eight settings. The help pane shows the same text Intune shows.

<p align="center"><img src="docs/images/screens/gpedit-tree.png" alt="Local Group Policy Editor with the WinAutoRepair category and its eight settings" width="80%"></p>

**A policy dialog.** *Disk cleanup* with every option, its default and the full help text. The other dialogs follow the same layout; the next two show the schedule and the self-update settings.

<p align="center"><img src="docs/images/screens/gpedit-cleanup.png" alt="The Disk cleanup policy dialog" width="70%"></p>

<table><tr>
<td width="50%"><img src="docs/images/screens/gpedit-schedule.png" alt="The Maintenance schedule policy dialog"></td>
<td width="50%"><img src="docs/images/screens/gpedit-selfupdate.png" alt="The Agent self-update policy dialog"></td>
</tr></table>

**The service.** `WinAutoRepair Maintenance Agent` in the Services console, with its description. It runs as LocalSystem and starts with a delayed automatic start.

<p align="center"><img src="docs/images/screens/services-msi.png" alt="Services console with the WinAutoRepair Maintenance Agent selected" width="80%"></p>

**The policy in the registry.** Every setting is a plain value under `HKLM\SOFTWARE\Policies\WinAutoRepair` (here the `Schedule` key with its default values), written by Intune or Group Policy and read live by the service.

<p align="center"><img src="docs/images/screens/regedit.png" alt="Registry Editor showing HKLM\SOFTWARE\Policies\WinAutoRepair\Schedule" width="80%"></p>

---

## Command line

`C:\Program Files\WinAutoRepair\WinAutoRepair.exe` (also registered in *App Paths*; output is in English):

```powershell
WinAutoRepair.exe status [--json]      # service, schedule, next run, last result, self-update state
WinAutoRepair.exe policy [--json]      # effective policy read from the registry (never prints the password)
WinAutoRepair.exe trigger              # ask the SYSTEM service to start a cycle now (administrator)
WinAutoRepair.exe run [--force] [--audit | --repair-only | --cleanup-only] [--verbose]   # run in this console (administrator)
WinAutoRepair.exe update [--check] [--json]   # check the source, download and verify, never install (0 = current, 10 = update available, 1 = failure)
WinAutoRepair.exe update --now         # ask the service to download, verify and install the update now
WinAutoRepair.exe version
WinAutoRepair.exe help
```

- `trigger`, `run` and `update` need an elevated prompt (otherwise exit code 5). `status` and `policy` do not.
- `trigger` starts a cycle in the service with the effective Operation mode, even when *Enable automatic maintenance* is not enabled. It honors the power and network conditions.
- `run` executes in the console you are in, so the Disk Cleanup handlers are skipped (see [Disk cleanup](#disk-cleanup)). It requires *Enable automatic maintenance* to be enabled and honors the power and network conditions, unless you add `--force`, which ignores both. `--audit`, `--repair-only` and `--cleanup-only` override the Operation mode.

<p align="center"><img src="docs/images/screens/console-run.png" alt="An elevated PowerShell running WinAutoRepair.exe run --cleanup-only --force" width="90%"></p>

The run above freed 307.8 MB across the profiles on the device, skipped the Disk Cleanup handlers because it is not the SYSTEM service, cleaned the component store and finished in 15 seconds.

<p align="center"><img src="docs/images/screens/console-status.png" alt="Output of WinAutoRepair.exe status" width="80%"></p>

`status` shows the effective configuration and state: whether maintenance is enabled, the schedule and the next run, the last run and its result, the space freed, any deferral or pending restart, whether uninstall protection is on, and the self-update source, schedule and next check. Full reference: **[Wiki › Command Line](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Command-Line)**.

---

## Logs and events

Folder: `C:\ProgramData\Microsoft\IntuneManagementExtension\Logs` (collected by Intune *Collect diagnostics*).

| File | Content |
|---|---|
| `WinAutoRepair.log` | Main CMTrace log (UTF-8 with BOM), rotated at 5 MB, 4 archives kept |
| `WinAutoRepair-Summary.json` | Machine-readable result of the last cycle (`schemaVersion` 3.0) |
| `WinAutoRepair-DISM.log` | DISM log (`/LogLevel:3`) |
| `WinAutoRepair-SFC.log` | `[SR]` lines taken from `CBS.log` |
| `WinAutoRepair-SelfUpdate-msiexec.log` | Verbose msiexec log of the last self-update |

<p align="center"><img src="docs/images/screens/cmtrace.png" alt="WinAutoRepair.log in a CMTrace-style viewer: a repair cycle that resumed after a restart" width="90%"></p>

The entries above are taken from the agent's real log (a repair cycle that resumed after the service restarted: DISM, SFC, the second SFC pass and the summary); the window is a CMTrace-style rendering.

**Event Log** (*Application*, source `WinAutoRepair`): `1000` success · `1001` warning · `1002` failure · `1003` deferred · `1004` restart required · `1010` cycle started · `1011` interrupted, checkpoint saved · `1020` service started · `1021` uninstalled · `1022` uninstall blocked · `1023` uninstall authorized · `1030` update available · `1031` updated · `1032` installing update · `1033` update failed · `1034` update package rejected.

---

## Group Policy

1. Copy `ADMX/WinAutoRepair.admx` and `ADMX/en-US/WinAutoRepair.adml` to the Central Store (`\\<domain>\SYSVOL\<domain>\Policies\PolicyDefinitions` and its `en-US` folder).
2. Assign `WinAutoRepair.msi` with *Computer Configuration › Policies › Software Settings › Software installation*, or with your software distribution tool: `msiexec /i WinAutoRepair.msi /qn /norestart`.
3. Configure **Computer Configuration › Policies › Administrative Templates › WinAutoRepair** (see [the Group Policy Editor screenshots](#what-it-looks-like-on-a-device)).

On stand-alone machines `msiexec /i WinAutoRepair.msi /qn INSTALL_LOCAL_ADMX=1` also copies the templates to `C:\Windows\PolicyDefinitions` (the choice is remembered across upgrades). Details: **[Wiki › Deploy with Group Policy](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Deploy-with-Group-Policy)**.

---

## Security

The agent runs as SYSTEM, so what it executes is tightly bounded: configuration only from the policy key (range-checked), fixed binaries from `System32` started without a shell, children in a Job Object, a cleanup limited to well-known cache, temp, dump and Recycle Bin locations that never follows links, and self-update packages downloaded to a SYSTEM-and-Administrators-only folder and installed only after verification. The full threat model, including what uninstall protection does and does not defend against, is in **[SECURITY.md](SECURITY.md)**. Report vulnerabilities privately through GitHub (*Security › Report a vulnerability*), not in a public issue.

---

## How it is tested

CI runs on every push to `main` (documentation-only pushes are skipped) and every pull request, on GitHub Actions `windows-2025` runners (Windows build 26100):

- **26 xUnit tests**: schedule math, policy loading, cleanup rules, uninstall protection, the self-update state machine, and parity between the ADMX/ADML and the C# policy schema. They also run on Linux.
- **End-to-end tests as SYSTEM** (Pester): MSI install and service configuration; live policy reload, including a burst of 40 changes; a **real cleanup across a second user profile** (temp files, Edge, Chrome and Firefox caches, INetCache, crash dumps, error reports, thumbnails, shader caches, Recycle Bin) that keeps recent files, files in use, bookmarks and cookies, data behind junctions and new Recycle Bin items; *Audit only* changes nothing; a **real repair**: a protected system file (`tree.com`) is corrupted, the service is stopped in the middle of DISM (the process tree is killed), the cycle resumes after the restart and SFC restores the original file; one cycle at a time; **self-update 3.0.0 to 3.0.1** from a folder, with a tampered package rejected first; **uninstall protection** (`msiexec /x` without and with a wrong password returns 1603, the password never appears in the MSI log, the Intune uninstall script with the password removes everything).
- A negative test: on Windows Server 2022 (build 20348) the MSI refuses to install (1603).
- PSScriptAnalyzer on the PowerShell scripts.

What CI cannot prove: Intune portal behavior (the Win32 app and profile steps above follow the screenshots taken in a real admin center, but no automated test drives the portal), and behavior on physical laptops (battery and metered-network conditions are unit tested with simulated inputs).

---

## Building from source

Prerequisites on Windows: **.NET 8 SDK** (WiX Toolset v5 and `IntuneWinAppUtil.exe` are restored or downloaded automatically).

```powershell
dotnet test .\WinAutoRepair.sln -c Release      # unit tests + ADMX/ADML/C# parity
.\tools\Build-Release.ps1                       # dist\: MSI, .intunewin, ADMX and Intune ZIPs, update manifest, SHA256SUMS.txt
.\tools\Build-Release.ps1 -Version 3.0.1 -OutputDirectory .\dist-next -SkipIntuneWin   # a newer test package (used by the self-update test)
python3 tools/New-PolicyReference.py            # regenerate docs/POLICIES.md and docs/POLICIES.pt-BR.md from the ADMX/ADML
python3 tools/New-PolicyReference.py --check    # fail when those two files are out of date
```

The product version lives only in `Directory.Build.props`; tests fail if the assemblies, the MSI or the detection script drift. The release workflow publishes the assets when a `v*` tag is pushed. Details: **[Wiki › Building from Source](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Building-from-Source)**.

---

## Documentation

| | English | Português |
|---|---|---|
| Wiki | [Home](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki) | [Início](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Inicio) |
| Deploy with Intune | [Deploy with Intune](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Deploy-with-Intune) | [Implantação no Intune](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Implantacao-Intune) |
| Policy reference | [Wiki](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Policy-Reference) · [docs/POLICIES.md](docs/POLICIES.md) | [Wiki](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Referencia-de-Politicas) · [docs/POLICIES.pt-BR.md](docs/POLICIES.pt-BR.md) |
| Topics | [Uninstall Protection](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Uninstall-Protection) · [Disk Cleanup](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Disk-Cleanup) · [Repair: DISM and SFC](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Repair-DISM-and-SFC) · [Agent Self-Update](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Agent-Self-Update) | [Proteção da desinstalação](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Protecao-da-Desinstalacao) · [Limpeza de disco](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Limpeza-de-Disco) · [Reparo: DISM e SFC](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Reparo-DISM-e-SFC) · [Autoatualização](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Autoatualizacao) |
| Upgrading from 2.x | [Upgrading from 2.x](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Upgrading-from-2.x) | [Atualizando da 2.x](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Atualizando-da-2x) |
| Troubleshooting | [Troubleshooting](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Troubleshooting) | [Solução de problemas](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Solucao-de-Problemas) |
| Architecture | [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | [docs/ARCHITECTURE.pt-BR.md](docs/ARCHITECTURE.pt-BR.md) |
| Security | [SECURITY.md](SECURITY.md) | [SECURITY.md](SECURITY.md#português) |
| Changelog | [CHANGELOG.md](CHANGELOG.md) | [CHANGELOG.md](CHANGELOG.md) |

---

## License

Released under the **[MIT License](LICENSE)** © Sérgio Sant'Ana Júnior.
