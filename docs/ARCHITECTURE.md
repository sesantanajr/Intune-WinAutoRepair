# Technical Architecture — Intune-WinAutoRepair 2.1

**English** · [Português (Brasil)](ARCHITECTURE.pt-BR.md)

This document explains how the agent is built and why: the installer, the service, the scheduling and checkpoint state machine, the power gate and the self-update pipeline introduced in 2.1.

---

## Why a native MSI service instead of a PowerShell script?

ADMX/ADML policies are declarative: the Intune *Policy CSP* or the Group Policy client only writes values under `HKLM\SOFTWARE\Policies\WinAutoRepair`. Something resident on the device has to read those values and run `dism.exe`, `sfc.exe` and `cleanmgr.exe`.

Script-based agents (`.ps1` + scheduled tasks) are fragile in hardened environments:

1. **`ExecutionPolicy` (`AllSigned`/`Restricted`), AppLocker and WDAC** (*Constrained Language Mode*) block or degrade them.
2. **EDR/antivirus false positives** when `powershell.exe -WindowStyle Hidden -ExecutionPolicy Bypass` is launched repeatedly.
3. **Latency and tampering**: hourly scheduled tasks discover policy changes late, and anyone can delete a task in `taskschd.msc`.

The agent is therefore a **compiled 64-bit service** (`WinAutoRepair.exe`, C# on **.NET Framework 4.8**, in-box on Windows 10 1903+, Windows 11 and Windows Server 2022+, and installable on Server 2016/2019) distributed as a **transactional Windows Installer package** (`WinAutoRepair.msi`, WiX Toolset v5). No PowerShell runs at maintenance time.

---

## Components

```mermaid
flowchart TB
    subgraph Management["Management plane"]
        INT["Microsoft Intune<br/>Imported ADMX + Win32 app (.intunewin)"]
        GPO["Active Directory GPO<br/>Central Store ADMX + Software Installation"]
        SRC["Update source (2.1)<br/>GitHub Releases · HTTPS · UNC"]
    end

    subgraph Endpoint["Windows device — Session 0, NT AUTHORITY\\SYSTEM"]
        MSI["Windows Installer<br/>WinAutoRepair.msi · MajorUpgrade · rollback"]
        REG_POL[("HKLM\\SOFTWARE\\Policies\\WinAutoRepair<br/>16 policies · 8 categories")]
        SVC["Service WinAutoRepair<br/>WinAutoRepair.exe (x64, net48)<br/>delayed auto start · SCM recovery"]
        ORCH["MaintenanceOrchestrator<br/>schedule · window · PowerGate · safeguards"]
        SUM["SelfUpdateManager (2.1)<br/>schedule · resolve · verify · install · reconcile"]
        CHK[("HKLM\\SOFTWARE\\WinAutoRepair<br/>state · checkpoint journal · self-update state")]
        TOOLS["Child processes (Below Normal)<br/>dism.exe · sfc.exe · cleanmgr.exe /sagerun:4242"]
        LOGS["IME Logs folder<br/>WinAutoRepair.log · DISM · SFC · Summary.json · SelfUpdate-msiexec.log"]
        EV["Event Log: Application / WinAutoRepair<br/>1000–1034"]
    end

    INT -->|delivers| MSI
    GPO -->|assigns| MSI
    INT -->|Policy CSP| REG_POL
    GPO -->|Registry.pol| REG_POL
    MSI -->|ServiceInstall| SVC
    REG_POL ==>|RegNotifyChangeKeyValue < 1 s| SVC
    SVC --> ORCH
    SVC --> SUM
    ORCH <--> CHK
    SUM <--> CHK
    ORCH --> TOOLS --> LOGS
    ORCH --> EV
    SUM --> EV
    SUM -.->|HTTPS / SMB| SRC
    SUM -.->|msiexec /i /qn| MSI
```

### Code map

| Path | Responsibility |
|---|---|
| `src/WinAutoRepair.Agent/WinAutoRepairService.cs` | `ServiceBase` host: worker loop, `RegNotifyChangeKeyValue`, power/shutdown events, custom SCM commands (`128` trigger, `129` reload policy, `130` self-update now). |
| `src/WinAutoRepair.Agent/Program.cs` | CLI (`status`, `policy`, `trigger`, `run`, `update`, `version`, `cleanup-uninstall`). |
| `src/WinAutoRepair.Core/PolicyModel.cs` | Policy schema (single source for registry names, defaults and ranges), `PolicyLoader`, schedule fingerprint. |
| `src/WinAutoRepair.Core/ScheduleCalculator.cs` | Occurrence math for the six frequencies, deterministic jitter, maintenance window. |
| `src/WinAutoRepair.Core/MaintenanceOrchestrator.cs` | Cycle evaluation, `PowerGate`, checkpoints, deferral logging, status report. |
| `src/WinAutoRepair.Core/ToolRunners.cs` | DISM/SFC/cleanmgr runners, `CBS.log` parsing, power and metered-network probes. |
| `src/WinAutoRepair.Core/SelfUpdate.cs` | Platform-independent self-update logic: feed resolution, version/checksum parsing, state machine. |
| `src/WinAutoRepair.Core/SelfUpdatePlatform.cs` | Windows implementations: HTTP/UNC transport, `msi.dll` reader, `WinVerifyTrust`, secure folder ACL, `msiexec` launcher. |
| `src/WinAutoRepair.Core/StateStore.cs`, `Logging.cs` | Atomic registry state; CMTrace log, JSON summary, Event Log. |
| `installer/Package.wxs` | MSI authoring. |
| `ADMX/` | Templates (`.admx`, `en-US` and `pt-BR` `.adml`), verified against `PolicyLoader.Schema` by unit tests. |

---

## Installer lifecycle (`WinAutoRepair.msi`)

| Aspect | Implementation (`installer/Package.wxs`, WiX v5) |
|---|---|
| **Architecture** | Native x64 (`ProgramFiles64Folder\WinAutoRepair`), single file with embedded CAB, codepage 1252. |
| **Version** | Single source: `Directory.Build.props` → assemblies, MSI `ProductVersion`, update manifest. Unit tests fail if `WarConstants.Version`, the MSI or `Detect-WinAutoRepair.ps1` drift. |
| **Launch conditions** | 64-bit Windows 8.1 / Server 2012 R2 or later (`VersionNT64 >= 603`) and .NET Framework 4.8 (`Release >= 528040`). Skipped on maintenance/uninstall (`Installed OR …`). |
| **Service** | `ServiceInstall` + `ServiceControl`: `LocalSystem`, automatic start **with delayed start** (`ServiceConfig DelayedAutoStart`), clean stop/removal. |
| **SCM recovery** | `util:ServiceConfig`: restart after 60 s on first, second and subsequent failures. |
| **Upgrades** | Fixed `UpgradeCode` `7E6A94D8-4C3B-49A2-9E15-8D2B1F54C201`, `MajorUpgrade` (downgrades blocked, same version is a repair, not an upgrade). State under `HKLM\SOFTWARE\WinAutoRepair` and IME logs are preserved. |
| **Local ADMX** | Always copied to `C:\Program Files\WinAutoRepair\PolicyDefinitions`; with `INSTALL_LOCAL_ADMX=1` also to `C:\Windows\PolicyDefinitions`. The choice is stored (`InstallLocalAdmx`) and reused by later upgrades, including self-updates. |
| **Clean uninstall** | `WinAutoRepair.exe cleanup-uninstall` runs only when `REMOVE="ALL" AND NOT UPGRADINGPRODUCTCODE`: removes `StateFlags4242` from `VolumeCaches`, `HKLM\SOFTWARE\WinAutoRepair`, `%ProgramData%\WinAutoRepair`, writes event `1021` and keeps historical logs in the IME folder (the folder itself is a permanent component and is never removed). |
| **Intune uninstall** | `Intune/Win32App/Uninstall-WinAutoRepair.ps1` enumerates related products by `UpgradeCode` and removes each one, because the `ProductCode` changes on every version (and therefore after a self-update). |

---

## Scheduling model

The schedule (`Schedule\*` for maintenance, `SelfUpdate\Schedule\*` for self-update) is turned into a sequence of **occurrences** in local time:

| Frequency | Occurrence rule |
|---|---|
| Daily | Every day at `TimeOfDay`. |
| Weekly | Selected weekdays at `TimeOfDay`. |
| Biweekly | Selected weekdays, every other ISO week. |
| Monthly (fixed day) | `min(DayOfMonth, days in month)` at `TimeOfDay`. |
| Monthly (Nth weekday) | 1st–4th or last selected weekday of the month. |
| Every N hours (2.1) | `TimeOfDay + k × N` hours, anchored to 2024-01-01 so the grid is stable across reboots. |

Key properties:

- **Deterministic jitter.** `GetDeterministicJitterMinutes(machineName, occurrence, max)` hashes the device name and the occurrence, so a device always gets the same offset for the same occurrence (no drift on restart) while a fleet spreads evenly across the jitter window.
- **Coverage marker.** `LastCoveredOccurrenceUtc` advances monotonically. An occurrence is executed at most once, even if the service restarts.
- **Fingerprint.** A hash of the schedule settings is stored. When the administrator changes the schedule, the agent re-baselines instead of executing all "missed" occurrences of the new schedule. The 2.0 fingerprint format is preserved for the first five frequencies, so upgrading to 2.1 does not re-baseline existing schedules.
- **Catch-up.** If the device was off or asleep at the occurrence, the cycle runs after `BootDelayMinutes` at the next boot/resume, as long as the occurrence is younger than `CatchUpMaxAgeDays`.

---

## Power gate and safeguards

`PowerGate.Evaluate(SafeguardsPolicy, PowerSnapshot)` is the single decision point for power, used by maintenance and (when *Respect safeguards* is on) by self-update.

| Input | Default (2.1) | Effect |
|---|---|---|
| `RequireAcPower` | `0` | When `1`, waits until the charger is connected. |
| `MinBatteryPercent` | `20` | On battery, waits while charge < value. `0` = no minimum. |
| `PauseOnBatterySaver` | `0` | When `1`, waits while Battery Saver/Energy Saver is on (`SYSTEM_POWER_STATUS.SystemStatusFlag`). |

Devices without a battery always pass. The gate returns **stable reason strings** (no live battery percentage inside the reason) so a deferral is logged once and not every time the charge changes; the detail with the current percentage goes only to the CMTrace log line. A power-status change event wakes the worker immediately when the device is plugged in.

> **2.0 → 2.1 behavior change:** in 2.0 `RequireAcPower` defaulted to `1` even when the *Safeguards* policy was not configured, so laptops never ran on battery. 2.1 fixes the default.

Other safeguards (unchanged): minimum free space, pending-restart handling (cleanup runs, DISM/SFC wait for the reboot), metered networks (DISM falls back to `ScanHealth` unless a local `/Source` is set), CPU priority (`BelowNormal`) and a global timeout.

Metered detection (2.1) calls `INetworkCostManager::GetCost` (the signal Windows Update uses). A connection is metered when the cost is *Fixed*, *Variable*, *Over data limit* or *Roaming*; if the COM call fails the previous WWAN-adapter check is used.

---

## Checkpoint state machine

```mermaid
stateDiagram-v2
    [*] --> Idle
    Idle --> Deferred: PowerGate / window / disk / reboot pending
    Deferred --> Idle: condition cleared (power event, timer)
    Idle --> Running: occurrence due (Scheduled / CatchUp / OnDemand)
    Running --> Running: step completed → CompletedSteps + Flush()
    Running --> Interrupted: OnShutdown / power loss (event 1011)
    Interrupted --> Running: next boot, same occurrence, ResumeAttempts < Max
    Interrupted --> Failed: ResumeAttempts exhausted (event 1002)
    Running --> Completed: all steps done (1000 / 1001 / 1002)
    Completed --> Idle: LastCoveredOccurrenceUtc advanced
```

1. **Instant reaction to OS events**: `RegNotifyChangeKeyValue` on the policy key (< 1 s), `OnPowerEvent` (resume from sleep/hibernation/Fast Startup, AC connected), `OnShutdown` (kills the child process tree, stores `Interrupted`, event `1011`).
2. **Step-level resume**: in a typical cycle (`Cleanmgr` → `ProfileCleanup` → `DISM_RestoreHealth` → `SFC_Pass1`) every completed step is committed to `CompletedSteps` with `RegistryKey.Flush()`. After a restart during `SFC_Pass1`, the next boot (new `BootId`) increments `ResumeAttempts` and runs **only** `SFC_Pass1`.
3. **Monotonic coverage**: `LastCoveredOccurrenceUtc` never goes backwards; no window runs twice.

---

## Self-update pipeline (2.1)

### Worker loop integration

On every tick the service:

1. **Polls** an install in progress (`InProgressVersion`): checks the `msiexec` process/exit code, handles `1618` (retry in 30 min), failures and a 45-minute watchdog.
2. If no install is in progress, evaluates **maintenance** as before.
3. Evaluates **self-update** with `maintenanceBusy` = "the global maintenance mutex is held", so an update never starts during a cycle (and never stops the service mid-DISM).

At startup, `ReconcileAfterStart()` compares the running version with `InProgressVersion`: equal or newer → success (event `1031`, downloads deleted); otherwise the msiexec log is parsed and the attempt is recorded as failed (event `1033`).

### Decision (`Evaluate`)

```mermaid
flowchart TD
    A[tick] --> B{SelfUpdate Enabled?}
    B -- no --> Z[idle]
    B -- yes --> C{manual request<br/>update --now?}
    C -- yes --> R[Run]
    C -- no --> D{schedule fingerprint<br/>changed?}
    D -- yes --> E[baseline: cover last occurrence] --> Z
    D -- no --> F{occurrence + jitter due<br/>and not covered?}
    F -- no --> Z
    F -- yes --> G{RetryAfter passed?}
    G -- no --> Z
    G -- yes --> H{on time ≤ 60 min<br/>or CatchUpIfMissed?}
    H -- no --> E2[cover, skip] --> Z
    H -- yes --> I{maintenance running?}
    I -- yes --> Z
    I -- no --> J{RespectSafeguards →<br/>PowerGate OK?}
    J -- no --> K[DeferredReason] --> Z
    J -- yes --> L{metered and<br/>DeferOnMeteredNetwork?}
    L -- yes --> K
    L -- no --> R
```

The **first** scheduled check after enabling the policy waits for the next occurrence (the current one is used as the baseline). Use `WinAutoRepair.exe update --now` to check immediately.

### Run

| Stage | Detail |
|---|---|
| Resolve | **GitHub**: `https://github.com/<repo>/releases/latest/download/WinAutoRepair-update.json` (or `download/v<pin>/…` when pinned), which does not consume the anonymous API quota (60 requests/hour per IP); fallback to `api.github.com` (`latest`, tag, or release list for the pre-release channel) with `SHA256SUMS.txt`. **HTTPS**: JSON manifest (`version`, `url` — absolute or relative — `sha256`) or a direct `.msi` with sibling `SHA256SUMS.txt`/`.sha256`. **File share**: `\\server\share\` or folder containing `WinAutoRepair.msi` (+ checksum). |
| Accept | Candidate version must be newer than the installed one, or equal to the pinned version. A version that failed twice (`FailedVersion`/`FailedCount`) is skipped until a newer one exists (manual `update --now` overrides). |
| Download | To `%ProgramData%\WinAutoRepair\Updates` (DACL protected: SYSTEM and Administrators only, owner Administrators). HTTPS only, including after redirects; 100 MB limit; proxy from policy or the machine proxy. |
| Verify | SHA-256 against the policy, manifest or checksum file, and/or Authenticode (`WinVerifyTrust`, no UI, no revocation network fetch). *Require signature* demands a valid signature; *Signer thumbprint* pins the certificate. **No evidence = rejected.** Then the MSI `Property` table is read with `msi.dll`: `UpgradeCode` must equal the product's, `ProductVersion` must equal the announced version. |
| Install | `NotifyOnly` mode stops here (event `1030`). Otherwise `InProgressVersion` is stored, event `1032`, and `msiexec /i "<msi>" /qn /norestart REBOOT=ReallySuppress MSIRESTARTMANAGERCONTROL=Disable /l*v "<IME>\WinAutoRepair-SelfUpdate-msiexec.log"` is launched detached. Windows Installer stops the service, performs the MajorUpgrade and starts the new version, which reconciles. |
| Errors | Integrity/security failures → event `1034`, occurrence covered (no retry storm). Transient errors (network, 5xx) → retry after 60 min, up to 2 times, then event `1033`. |

### Self-update state (`HKLM\SOFTWARE\WinAutoRepair`)

`SelfUpdateScheduleFingerprint`, `SelfUpdateLastCoveredUtc`, `SelfUpdateLastCheckUtc`, `SelfUpdateLastResult`, `SelfUpdateLastDetail`, `SelfUpdateAvailableVersion`, `SelfUpdateInProgressVersion`, `SelfUpdateInProgressSinceUtc`, `SelfUpdateFromVersion`, `SelfUpdateFailedVersion`, `SelfUpdateFailedCount`, `SelfUpdateRetryAfterUtc`, `SelfUpdateRetryCount`, `SelfUpdateDeferredReason`, `SelfUpdateManualRequest`. They are shown by `WinAutoRepair.exe status` and `status --json`.

### Trust model

- The service runs as SYSTEM, so the update source is a **code-execution boundary**. Only HTTPS and SMB sources are accepted, and every package must carry integrity evidence.
- For the strongest guarantee, sign your MSI and set **Require signature** + **Signer thumbprint**; or pin **Expected SHA-256** together with **Pin to version** per ring.
- File shares must be writable only by administrators; computer accounts (`Domain Computers`) need read access.
- See [SECURITY.md](../SECURITY.md) for the reporting policy and hardening checklist.

---

## Event IDs

| ID | Level | Meaning |
|---|---|---|
| 1000 / 1001 / 1002 | Information / Warning / Error | Cycle finished successfully / with warnings / failed |
| 1003 | Warning | Cycle deferred (reason in the message) |
| 1010 | Information | Cycle started |
| 1011 | Warning | Cycle interrupted, checkpoint saved |
| 1020 | Information | Service started |
| 1021 | Information | Agent uninstalled |
| 1030 | Information | Update available (check-only/notify mode) |
| 1031 | Information | Agent updated (logged by the new version) |
| 1032 | Information | Installing update |
| 1033 | Warning / Error | Update failed (download, install or retries exhausted) |
| 1034 | Error | Update package rejected (integrity, signature, UpgradeCode or version) |
