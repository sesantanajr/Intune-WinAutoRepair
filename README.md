<p align="center">
  <b>English</b> · <a href="README.pt-BR.md">Português (Brasil)</a> · <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/wiki">Wiki</a> · <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest">Latest release</a>
</p>

<p align="center"><img src="docs/images/cover.png" alt="WinAutoRepair: Windows repair and disk cleanup managed by Intune policy"></p>

<p align="center">
  <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/actions/workflows/ci.yml"><img src="https://github.com/sesantanajr/Intune-WinAutoRepair/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest"><img src="https://img.shields.io/github/v/release/sesantanajr/Intune-WinAutoRepair?label=release" alt="Latest release"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-green" alt="MIT license"></a>
</p>

# Intune-WinAutoRepair

WinAutoRepair is a maintenance agent for Windows 11 that you deploy and configure from Microsoft Intune or Group Policy. It runs as a Windows service under LocalSystem and, on the schedule you set, frees disk space in every user profile, repairs the component store with DISM and the system files with SFC, and reports the result in a CMTrace log, a JSON summary and the Application event log. It never shows a window, never prompts the user and never restarts the device. Eight ADMX policies control everything it does.

The [wiki](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki) is the administrator's manual. This page is a short overview.

## Download

Version 1.1.0. Direct links to the files of the latest release:

| File | What it is for |
|---|---|
| [WinAutoRepair.msi](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/WinAutoRepair.msi) | The agent, as a 64-bit Windows Installer package. |
| [WinAutoRepair.intunewin](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/WinAutoRepair.intunewin) | The Intune Win32 app: the MSI and the uninstall script. |
| [WinAutoRepair.admx](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/WinAutoRepair.admx) | Policy definitions, for Intune or the Group Policy central store. |
| [WinAutoRepair.adml](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/WinAutoRepair.adml) | English (en-US) policy text that goes with the ADMX. |
| [WinAutoRepair-ADMX.zip](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/WinAutoRepair-ADMX.zip) | Both template files in central store layout. |
| [WinAutoRepair-IntuneScripts.zip](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/WinAutoRepair-IntuneScripts.zip) | Detection and uninstall scripts for the Win32 app, a Remediations pair and a custom compliance script. |
| [SHA256SUMS.txt](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/SHA256SUMS.txt) | SHA-256 hash of every release file. |

## Requirements

- Windows 11, version 24H2 (build 26100) or later, 64-bit. The MSI refuses older builds with error 1603.
- .NET Framework 4.8 or later, which Windows 11 includes.
- Microsoft Intune (Win32 apps and Imported Administrative templates) or Active Directory Group Policy.

## Quick start with Intune

1. In the Intune admin center, go to **Devices** > **Configuration** > **Import ADMX** and import `WinAutoRepair.admx` with `WinAutoRepair.adml`.
2. Go to **Apps** > **Windows** > **Create** > **Windows app (Win32)** and upload `WinAutoRepair.intunewin`. Set the install command to `msiexec /i "WinAutoRepair.msi" /qn /norestart`, the uninstall command to `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Uninstall-WinAutoRepair.ps1`, the install behavior to **System**, the minimum operating system to **Windows 11 24H2**, and the detection rule to the custom script `Detect-WinAutoRepair.ps1` from the scripts ZIP.
3. Create a configuration profile from **Imported Administrative templates**. Under **Computer Configuration** > **WinAutoRepair**, enable **Enable automatic maintenance** with **Operation mode** set to **Audit only (report, change nothing)** for a first pilot.
4. Assign the app and the profile to a pilot device group.
5. On a pilot device, run `"C:\Program Files\WinAutoRepair\WinAutoRepair.exe" status` from an elevated prompt.

![The WinAutoRepair settings in an Intune configuration profile](docs/images/intune/15-settings-enabled.png)

The full procedure, with every field of the Win32 app, Remediations and compliance, is in [Getting started](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Getting-Started) and [Deploy with Intune](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Deploy-with-Intune). For Active Directory, see [Deploy with Group Policy](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Deploy-with-Group-Policy).

## The eight policies

| Policy | What it controls |
|---|---|
| [Enable automatic maintenance](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Policy-Enable-Automatic-Maintenance) | Turns scheduled maintenance on and selects the operation mode: Full, Repair only, Disk cleanup only or Audit only. |
| [Maintenance schedule](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Policy-Maintenance-Schedule) | Daily, weekly, every two weeks, monthly or every N hours; time, random delay per device and catch-up. |
| [Run maintenance now (on demand)](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Policy-Run-Maintenance-Now) | One run on the targeted devices for each new run token. |
| [Power and network conditions](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Policy-Power-and-Network-Conditions) | AC power, minimum battery, Battery Saver and repair downloads on metered networks. |
| [System repair (DISM and SFC)](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Policy-System-Repair) | A WIM, ESD or folder repair source, and whether DISM may use Windows Update. |
| [Disk cleanup](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Policy-Disk-Cleanup) | Which cleanup groups run, Recycle Bin retention and the minimum file age. |
| [Agent self-update](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Policy-Agent-Self-Update) | Update source, version pin, signer thumbprint and update schedule. |
| [Uninstall protection](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Policy-Uninstall-Protection) | A password, or its SHA-256 hash, needed to remove the agent. |

Every setting, value name, range and default is listed in [docs/POLICIES.md](docs/POLICIES.md).

## How it works

The service reads `HKLM\SOFTWARE\Policies\WinAutoRepair` and reacts to changes within a second. When a run is due, it checks the power conditions, cleans temporary files, caches, dumps and the Recycle Bin in every profile (without following links), runs the Windows Disk Cleanup handlers, repairs the component store with `DISM /RestoreHealth` and the system files with `SFC /scannow`, and every 7 days at most cleans up the component store. A pending restart moves the repair to after the next boot. A cycle interrupted by a shutdown resumes after the restart and skips the steps that were done. Only one cycle runs at a time.

![WinAutoRepair.exe status on a device](docs/images/screens/console-status.png)

Details are in [How it works](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/How-It-Works) and, for contributors, [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## Documentation

- [Wiki home](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki)
- [Command line](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Command-Line)
- [Logs, events and monitoring](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Logs-Events-and-Monitoring)
- [Troubleshooting](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Troubleshooting)
- [Security](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Security) and the [security policy](SECURITY.md)
- [Changelog](CHANGELOG.md)

## Building

On Windows with the .NET 8 SDK:

```powershell
dotnet test WinAutoRepair.sln -c Release
.\tools\Build-Release.ps1
```

`Build-Release.ps1` writes the MSI, the `.intunewin` package, the templates, the script ZIP, the self-update manifest and `SHA256SUMS.txt` to `.\dist`. See [Building from source](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Building-from-Source).

## Contributing

Issues and pull requests are welcome. Read [CONTRIBUTING.md](CONTRIBUTING.md) first. Report security problems privately, as described in [SECURITY.md](SECURITY.md).

## License

[MIT](LICENSE) © 2026 Sérgio Sant'Ana Júnior
