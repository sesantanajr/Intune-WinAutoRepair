<p align="center">
  <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/actions/workflows/ci.yml"><img src="https://github.com/sesantanajr/Intune-WinAutoRepair/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest"><img src="https://img.shields.io/github/v/release/sesantanajr/Intune-WinAutoRepair?label=release&logo=windows" alt="Latest release"></a>
  <img src="https://img.shields.io/badge/Windows%2011-24H2%2B%20(build%2026100)-0078D4?logo=windows11" alt="Windows 11 24H2 or later">
  <img src="https://img.shields.io/badge/installer-MSI%20x64%20%2B%20.intunewin-0078D4?logo=windows" alt="MSI installer">
  <img src="https://img.shields.io/badge/runs%20as-NT%20AUTHORITY%5CSYSTEM-00A4EF" alt="SYSTEM service">
  <img src="https://img.shields.io/badge/managed%20by-Intune%20%26%20GPO%20(ADMX)-0078D4" alt="Intune and GPO">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-green" alt="MIT"></a>
</p>

<p align="center">
  <b>English</b> · <a href="README.pt-BR.md">Português (Brasil)</a> · <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/wiki">Wiki</a> · <a href="docs/POLICIES.md">Policy reference</a> · <a href="docs/ARCHITECTURE.md">Architecture</a> · <a href="SECURITY.md">Security</a> · <a href="CHANGELOG.md">Changelog</a>
</p>

# Intune-WinAutoRepair

**Self-healing Windows 11 endpoints, managed like any other Intune or Group Policy setting.**

WinAutoRepair is a native Windows service (`WinAutoRepair.exe`, running as `NT AUTHORITY\SYSTEM`) delivered as a 64-bit Windows Installer package (`WinAutoRepair.msi`) and configured entirely through **ADMX administrative templates** in **Microsoft Intune** or **Active Directory Group Policy**.

On the schedule you define it frees disk space in **every user profile**, then repairs the component store and system files with **DISM** and **SFC**, silently in Session 0. It writes CMTrace logs and a JSON summary to the Intune Management Extension logs folder, resumes a cycle that a restart interrupted, never restarts the device on its own, and can protect itself against uninstallation and keep itself up to date.

<p align="center"><img src="docs/images/intune/15-settings-enabled.png" alt="The eight WinAutoRepair settings in an Intune Imported Administrative templates profile" width="100%"></p>

## Contents

- [What's new in 3.0](#whats-new-in-30)
- [Requirements](#requirements)
- [Quick start with Microsoft Intune](#quick-start-with-microsoft-intune)
- [The eight policies](#the-eight-policies)
- [Disk cleanup](#disk-cleanup)
- [System repair](#system-repair)
- [Uninstall protection](#uninstall-protection)
- [Agent self-update](#agent-self-update)
- [Logs and events](#logs-and-events)
- [Command line](#command-line)
- [Group Policy](#group-policy)
- [How it is tested](#how-it-is-tested)
- [Building from source](#building-from-source)
- [Documentation](#documentation)

---

## What's new in 3.0

- **Windows 11, version 24H2 (build 26100) or later, 64-bit only.** The MSI refuses older builds; Windows 10 and Windows Server 2022 and earlier are not supported.
- **Disk cleanup that really cleans.** In 2.x the default cleanup was `cleanmgr`, which runs as SYSTEM and therefore only sees the SYSTEM profile (a separate, opt-in profile cleanup covered just temp folders, the Recycle Bin and the update cache). In 3.0 a native cleaner is the core of the **Disk cleanup** policy: it walks **every user profile** (temp files, Edge/Chrome/Brave/Firefox caches, crash dumps, Windows Error Reporting, thumbnail and shader caches, Recycle Bin by deletion date) and still drives the Disk Cleanup handlers of the enabled groups.
- **Verified repair.** `DISM /RestoreHealth`, `SFC /scannow` and a second SFC pass when needed, deferred while a restart is pending, with the component store cleaned afterwards. Tools run hidden in a Job Object: stopping the service ends the whole process tree, and the cycle resumes from its checkpoints.
- **Uninstall protection.** A password (or its SHA-256 hash) delivered by policy is required to uninstall the agent, including from an Intune Win32 app.
- **Eight policies instead of sixteen**, in one flat category, English only. The 2.x options that were never worth tuning became fixed engine defaults.
- **CI proves it end to end** on a real Windows build 26100 as SYSTEM: real cleanup, a corrupted system file repaired by SFC after the service was stopped mid-DISM, self-update and uninstall protection.

> **Upgrading from 2.x:** the ADMX was rewritten. **2.x policy values are ignored** and the settings must be configured again with the new templates. Intune cannot replace an imported ADMX in place: remove the profiles that use the old template, delete it, then import the 3.0 files. See the [Upgrading page in the wiki](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Upgrading-from-2.0) and the [changelog](CHANGELOG.md#300---2026-12-11).

## Requirements

| Item | Requirement |
|---|---|
| Operating system | Windows 11, version 24H2 (build 26100) or later, 64-bit. The MSI checks the build number, not the edition (CI runs on Windows Server 2025, which is also build 26100). |
| Runtime | .NET Framework 4.8 or later (in-box on Windows 11; the MSI checks it) |
| Management | Microsoft Intune (*Imported Administrative templates*) or Active Directory Group Policy |
| Rights | Installs per machine; the service runs as `LocalSystem` with delayed automatic start and automatic restart on failure |

---

## Quick start with Microsoft Intune

Download the latest **[release](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest)**: `WinAutoRepair.intunewin`, `WinAutoRepair.msi`, `WinAutoRepair-ADMX.zip`, `WinAutoRepair-IntuneScripts.zip`, `WinAutoRepair-update.json` and `SHA256SUMS.txt`.

**1. Import the templates.** *Devices › Configuration › Import ADMX*: upload `ADMX/WinAutoRepair.admx` together with `ADMX/en-US/WinAutoRepair.adml` (both are in `WinAutoRepair-ADMX.zip`). Wait for the status *Available*.

<p align="center"><img src="docs/images/intune/01-import-admx.png" alt="WinAutoRepair.admx 3.0 imported and available in Intune" width="80%"></p>

**2. Create the configuration profile.** *Create › New policy › Windows 10 and later › Templates › Imported Administrative templates* (Intune uses that platform name for Windows 11 too). Under **Computer Configuration › WinAutoRepair** enable at least:

| Setting | Suggested baseline |
|---|---|
| **Enable automatic maintenance** | Enabled, Operation mode *Full* |
| **Maintenance schedule** | Enabled, Weekly, Wednesday 02:00, random delay 30 min, catch-up on (these are also the defaults) |
| **Disk cleanup** | Enabled with the defaults, or Not configured |
| **Agent self-update** | Optional. Enabled with an empty source follows the official GitHub releases |
| **Uninstall protection** | Optional. Enabled with a `sha256:<hex>` value (see below) |

Everything you leave *Not configured* uses the built-in defaults described in the [policy reference](docs/POLICIES.md). Assign the profile to **device** groups.

<p align="center"><img src="docs/images/intune/03-settings-list.png" alt="The WinAutoRepair category with its eight settings" width="80%"></p>

**3. Deploy the agent as a Win32 app** with `WinAutoRepair.intunewin`:

| Setting | Value |
|---|---|
| Install command | `msiexec /i "WinAutoRepair.msi" /qn /norestart` |
| Uninstall command | `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Uninstall-WinAutoRepair.ps1 -Password "<uninstall password>"` (script included in the `.intunewin`; drop `-Password` when uninstall protection is off) |
| Install behavior | System |
| Requirements | Operating system architecture: 64-bit (the MSI itself refuses builds older than 26100) |
| Detection rule | **Custom script** `Intune/Win32App/Detect-WinAutoRepair.ps1` (from `WinAutoRepair-IntuneScripts.zip`), run as 64-bit, no signature check. It accepts any version at or above the baseline, so it keeps working after a self-update. |
| Assignment | Required, device groups |

> Do not use MSI product-code detection together with self-update: every version has a new product code. The Intune uninstall script removes the product through the fixed `UpgradeCode`, so it also keeps working after self-updates.

**4. Monitor (optional).** *Remediations* with `Intune/Remediation/*.ps1` and *Custom compliance* with `Intune/Compliance/*` surface the last result, failures and stale devices in the portal.

Step by step with screenshots: **[Wiki › Deploy with Intune](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Deploy-with-Intune)**.

---

## The eight policies

All policies live in one category, **Computer Configuration › Administrative Templates › WinAutoRepair**, and write to `HKLM\SOFTWARE\Policies\WinAutoRepair`. The agent reads them live (within seconds, no restart). *Disabled* and *Not configured* behave the same: built-in defaults apply, which for policies 1, 3, 7 and 8 means the feature is off.

| # | Policy | Purpose | Key defaults |
|---|---|---|---|
| 1 | **Enable automatic maintenance** | Turns scheduled maintenance on; Operation mode *Full* (cleanup, then repair), *Repair only*, *Disk cleanup only* or *Audit only*; verbose logging | Off. Mode Full, verbose off |
| 2 | **Maintenance schedule** | Daily, weekly, every two weeks, monthly on a day, monthly on the Nth weekday, or every N hours; hour and minute; random delay; catch-up | Weekly, Wednesday 02:00, delay up to 30 min, catch-up on |
| 3 | **Run maintenance now (on demand)** | One run per new *Run token*, with a scope, even when scheduled maintenance is off; optionally ignores the power and network conditions | Off. Scope Full, conditions respected |
| 4 | **Power and network conditions** | Require AC power, minimum battery, pause during Battery Saver, no repair download on metered networks | AC not required, minimum 20 %, Battery Saver ignored, metered networks skip downloads |
| 5 | **System repair (DISM and SFC)** | DISM repair source (WIM, ESD or folder) and *use only the source* (`/LimitAccess`) | Empty: Windows Update or WSUS |
| 6 | **Disk cleanup** | Cleanup groups, Recycle Bin age, minimum file age | Everything on except Windows.old, driver packages and Reset base; Recycle Bin items older than 30 days; files newer than 2 days kept |
| 7 | **Agent self-update** | Source, version pin, signer thumbprint and its own schedule | Off. Empty source = official GitHub releases; weekly, Tuesday 12:00, delay up to 120 min |
| 8 | **Uninstall protection** | Password, or `sha256:<hex>`, required to uninstall | Off |

Every option, registry value, range and default: **[docs/POLICIES.md](docs/POLICIES.md)** (generated from the ADMX/ADML) and the **[wiki policy reference](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Policy-Reference)**.

---

## Disk cleanup

<table><tr>
<td width="46%"><img src="docs/images/intune/09-cleanup.png" alt="Disk cleanup policy with its default values"></td>
<td valign="top">

The cleanup runs first in a *Full* cycle, as SYSTEM, in two parts:

1. A **native cleaner** that visits every profile listed in the registry (local, domain and Entra ID accounts), the Windows and system-service temp folders and the Recycle Bin of every fixed drive.
2. **`cleanmgr /sagerun:4242`** with only the Disk Cleanup handlers that belong to the enabled groups (Delivery Optimization, setup logs, Defender history, Windows.old and so on).

Groups: temporary files, browser caches, Windows Update files and component store cleanup, error reports and crash dumps, system caches, Recycle Bin, and the opt-in *Previous Windows installation*, *Old driver packages* and *Reset base*.

</td></tr></table>

What it never does: follow links or junctions, delete files in use, touch files newer than the minimum age (2 days by default; measured by the newer of creation and last write time), or touch cookies, passwords, bookmarks, history and extensions. The Recycle Bin is cleaned by deletion date: items deleted more recently than the configured number of days (30 by default) stay. *Audit only* measures what would be freed and deletes nothing. Details: **[Wiki › Disk Cleanup](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Disk-Cleanup)**.

---

## System repair

Every repair runs in this order:

1. `DISM /Online /Cleanup-Image /RestoreHealth` (with your repair source and `/LimitAccess` when configured).
2. `SFC /scannow`.
3. A second SFC pass when the first one repaired files or could not repair everything.
4. In cycles that include cleanup and have the *Windows Update files* group (or *Reset base*) enabled: component store cleanup (`DISM /StartComponentCleanup`, plus `/ResetBase` when enabled), at most every 7 days and never with a restart pending.

Guardrails: a **pending restart defers the repair** to just after the next boot; on a **metered network** without a local source DISM only runs `/ScanHealth`; less than 1 GB free on the system drive fails the repair instead of starting it; the agent **never restarts the device** and raises event 1004 when a restart is needed. DISM and SFC run hidden, at below-normal priority, inside a Job Object. Details: **[Wiki › Repair: DISM and SFC](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Repair-DISM-and-SFC)**.

If a restart, shutdown or power loss interrupts a cycle, the service stops the tool tree, keeps a checkpoint per step and resumes at the unfinished step after the next boot (at most 3 attempts, so a failing cycle cannot loop).

---

## Uninstall protection

<table><tr>
<td width="46%"><img src="docs/images/intune/14-uninstall-protection.png" alt="Uninstall protection policy with a sha256 value"></td>
<td valign="top">

With the policy enabled and a password set, removing the agent without the password fails with Windows Installer error **1603**, the uninstall is rolled back and event **1022** is logged. Upgrades and self-updates are never blocked.

```powershell
# Intune Win32 app uninstall command
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Uninstall-WinAutoRepair.ps1 -Password "your password"

# Without Intune
msiexec /x {ProductCode} UNINSTALL_PASSWORD="your password" /qn
```

To mass-uninstall without a password, set the policy to *Disabled* for the group, wait for it to apply, then uninstall.

</td></tr></table>

Store the policy value as `sha256:<64 hex characters>` so the plain password never sits on the devices; the uninstall command still carries the plain password. The service restricts the registry key to SYSTEM (full) and Administrators (read). This is **tamper resistance against users and accidental removal, not a boundary against local administrators**. Read the caveats in [SECURITY.md](SECURITY.md#uninstall-protection) and the [wiki page](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Uninstall-Protection).

---

## Agent self-update

The service can update itself on its own schedule. Source (empty = official GitHub releases): `owner/repo`, an HTTPS URL to `WinAutoRepair-update.json` or `WinAutoRepair.msi`, or a UNC path or folder. Optionally pin a version and a signer thumbprint.

Every package is verified before installation: **SHA-256** from the release (`SHA256SUMS.txt` or the manifest) and/or an **Authenticode** signature from the pinned thumbprint, the MSI `UpgradeCode`, and a version newer than the installed one (or equal to the pin). Downgrades are never installed. The update waits while maintenance runs, honors the power and network conditions and is confirmed after the service restarts (events 1030 to 1034). Details: **[Wiki › Agent Self-Update](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Agent-Self-Update)**.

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

**Event Log** (*Application*, source `WinAutoRepair`): `1000` success · `1001` warning · `1002` failure · `1003` deferred · `1004` restart required · `1010` cycle started · `1011` interrupted, checkpoint saved · `1020` service started · `1021` uninstalled · `1022` uninstall blocked · `1023` uninstall authorized · `1030` update available · `1031` updated · `1032` installing update · `1033` update failed · `1034` update package rejected.

---

## Command line

`C:\Program Files\WinAutoRepair\WinAutoRepair.exe` (also registered in *App Paths*; output is in English):

```powershell
WinAutoRepair.exe status [--json]      # service, schedule, next run, last result, self-update state
WinAutoRepair.exe policy [--json]      # effective policy read from the registry (never prints the password)
WinAutoRepair.exe trigger              # ask the SYSTEM service to start a cycle now
WinAutoRepair.exe run [--force] [--audit | --repair-only | --cleanup-only] [--verbose]   # run in this console (administrator)
WinAutoRepair.exe update [--check] [--json]   # check the source, download and verify, never install (0 = current, 10 = update available, 1 = failure)
WinAutoRepair.exe update --now         # ask the service to download, verify and install the update now
WinAutoRepair.exe version
```

`run` honors the power conditions unless you add `--force`, which also ignores the *Enable automatic maintenance* policy. Full reference: **[Wiki › Command Line](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Command-Line)**.

---

## Group Policy

1. Copy `ADMX/WinAutoRepair.admx` and `ADMX/en-US/WinAutoRepair.adml` to the Central Store (`\\<domain>\SYSVOL\<domain>\Policies\PolicyDefinitions` and its `en-US` folder).
2. Assign `WinAutoRepair.msi` with *Computer Configuration › Policies › Software Settings › Software installation*, or with your software distribution tool: `msiexec /i WinAutoRepair.msi /qn /norestart`.
3. Configure **Computer Configuration › Policies › Administrative Templates › WinAutoRepair**.

On stand-alone machines `msiexec /i WinAutoRepair.msi /qn INSTALL_LOCAL_ADMX=1` also copies the templates to `C:\Windows\PolicyDefinitions` (remembered across upgrades). Details: **[Wiki › Deploy with Group Policy](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Deploy-with-Group-Policy)**.

---

## How it is tested

CI runs on every push to `main` and every pull request (documentation-only pushes are skipped), on GitHub Actions `windows-2025` runners (Windows build 26100):

- **25 xUnit tests**: schedule math, policy loading, cleanup rules, uninstall protection, self-update state machine, and parity between the ADMX/ADML and the C# schema. They also run on Linux.
- **End-to-end tests as SYSTEM**: MSI install and service configuration; live policy reload, including a burst of 40 changes; a **real cleanup across a second user profile** (temp, browser caches, crash dumps, thumbnails, Recycle Bin) that keeps recent files, files in use, bookmarks and cookies, data behind junctions and new Recycle Bin items; *Audit only* changes nothing; a **real repair**: a protected system file is corrupted, the service is stopped in the middle of DISM (the process tree is killed), the cycle resumes after the restart and SFC restores the original file; one cycle at a time; **self-update 3.0.0 to 3.0.1** from a folder, with a tampered package rejected first; **uninstall protection** (`msiexec /x` without and with a wrong password returns 1603, the password never appears in the MSI log, the Intune script with the password removes everything).
- A negative test: on Windows Server 2022 (build 20348) the MSI refuses to install (1603).
- PSScriptAnalyzer on the PowerShell scripts.

---

## Building from source

Prerequisites on Windows: **.NET 8 SDK** (WiX Toolset v5 and `IntuneWinAppUtil.exe` are restored or downloaded automatically).

```powershell
dotnet test .\WinAutoRepair.sln -c Release      # unit tests + ADMX/ADML/C# parity
.\tools\Build-Release.ps1                       # dist\: MSI, .intunewin, ADMX and Intune ZIPs, update manifest, SHA256SUMS.txt
python3 tools/New-PolicyReference.py            # regenerate docs/POLICIES.md and docs/POLICIES.pt-BR.md from the ADMX/ADML
```

The product version lives only in `Directory.Build.props`; tests fail if the assemblies, the MSI or the detection script drift. Details: **[Wiki › Building from Source](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Building-from-Source)**.

---

## Documentation

| | English | Português |
|---|---|---|
| Wiki | [Home](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki) | [Início](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Inicio) |
| Deploy with Intune | [Deploy with Intune](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Deploy-with-Intune) | [Implantação no Intune](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Implantacao-Intune) |
| Policy reference | [Wiki](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Policy-Reference) · [docs/POLICIES.md](docs/POLICIES.md) | [Wiki](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Referencia-de-Politicas) · [docs/POLICIES.pt-BR.md](docs/POLICIES.pt-BR.md) |
| Topics | [Uninstall Protection](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Uninstall-Protection) · [Disk Cleanup](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Disk-Cleanup) · [Repair: DISM and SFC](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Repair-DISM-and-SFC) · [Agent Self-Update](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Agent-Self-Update) | [pt-BR wiki index](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Inicio) |
| Troubleshooting | [Troubleshooting](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Troubleshooting) | [Solução de problemas](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Solucao-de-Problemas) |
| Architecture | [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | [docs/ARCHITECTURE.pt-BR.md](docs/ARCHITECTURE.pt-BR.md) |
| Security | [SECURITY.md](SECURITY.md) | [SECURITY.md](SECURITY.md#português) |
| Changelog | [CHANGELOG.md](CHANGELOG.md) | [CHANGELOG.md](CHANGELOG.md) |

---

## License

Released under the **[MIT License](LICENSE)** © Sérgio Sant'Ana Júnior.
