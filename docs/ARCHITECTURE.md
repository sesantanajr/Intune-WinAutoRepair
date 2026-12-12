# Technical Architecture: Intune-WinAutoRepair 3.0

**English** · [Português (Brasil)](ARCHITECTURE.pt-BR.md)

WinAutoRepair 3.0 is a native Windows service (`WinAutoRepair.exe`, .NET Framework 4.8, x64) packaged as an MSI. It runs as `NT AUTHORITY\SYSTEM`, reads its configuration from eight ADMX-backed policies, and on a schedule cleans disk space across every user profile and then repairs the component store and system files with DISM and SFC. This page describes how it works inside. For the settings themselves see the [policy reference](POLICIES.md); for the threat model see [SECURITY.md](../SECURITY.md).

**Contents:** [Design choices](#design-choices) · [Components](#components) · [Code map](#code-map) · [Installer](#installer) · [Registry layout](#registry-layout) · [Service loop and plan priority](#service-loop-and-plan-priority) · [Scheduling model](#scheduling-model) · [Maintenance cycle](#maintenance-cycle) · [Cleanup engine](#cleanup-engine) · [Repair flow](#repair-flow) · [Resume and checkpoints](#resume-and-checkpoints) · [Process control](#process-control-job-object) · [Power and network gate](#power-and-network-gate) · [Self-update](#self-update) · [Uninstall protection](#uninstall-protection) · [Command line](#command-line) · [Logs, summary and events](#logs-summary-and-events) · [Engine constants](#engine-constants)

## Design choices

| Choice | Reason |
|---|---|
| Windows 11 24H2 (build 26100) or later, 64-bit only | One supported platform means one tested behavior: the MSI launch condition rejects older builds, and CI proves it on build 26100 and on build 20348 (install fails). |
| MSI plus a Windows service | Intune and Group Policy deploy MSI natively, the service starts at boot without a user, and `LocalSystem` can clean all profiles and run DISM and SFC. |
| ADMX policies, no JSON or script configuration | Configuration is a standard Windows policy (`HKLM\SOFTWARE\Policies`), delivered by the Intune Policy CSP or Group Policy, and read live. |
| Eight policies, English-only ADML | Everything that is not worth a knob is a fixed engine default ([constants](#engine-constants)). Intune imports only en-US templates anyway. |
| .NET Framework 4.8 (`net48`), no external dependencies | Present on every Windows 11 device. Even the JSON reader and writer are in-house (`MiniJson`, `SimpleJson`). |
| Native cleaner instead of only `cleanmgr` | `cleanmgr` run as SYSTEM sees only the SYSTEM profile. The agent walks every profile itself and still drives the Disk Cleanup handlers, but only inside the SYSTEM service: outside it `cleanmgr` can wait forever on a hidden window, so a console run skips that step. |
| The agent never restarts the device | A pending restart defers the repair and raises event 1004; the restart is the user's or the management tool's decision. |

## Components

```mermaid
flowchart TB
  subgraph Mgmt["Management plane"]
    INT["Intune: Imported<br/>Administrative templates"]
    GPO["Active Directory<br/>Group Policy"]
  end
  subgraph Dev["Windows 11 24H2+ device"]
    REG[("HKLM\SOFTWARE\Policies\<br/>WinAutoRepair<br/>8 policies")]
    SVC["WinAutoRepair service<br/>LocalSystem, delayed auto start"]
    ORC["MaintenanceOrchestrator<br/>plan, cycle, checkpoints"]
    CLN["DiskCleaner<br/>all profiles"]
    TOOLS["ProcessRunner + Job Object<br/>DISM, SFC, cleanmgr"]
    SU["SelfUpdate<br/>poll, verify, msiexec"]
    UP["UninstallProtection<br/>CA_UninstallCheck"]
    ST[("HKLM\SOFTWARE\WinAutoRepair<br/>state")]
    LOGS["IME Logs folder<br/>CMTrace, DISM, SFC, JSON"]
    EVT["Application event log<br/>source WinAutoRepair"]
    CLI["WinAutoRepair.exe<br/>status, policy, run, trigger, update"]
  end
  INT --> REG
  GPO --> REG
  REG -->|"change notification<br/>and 30 s heartbeat"| SVC
  SVC --> ORC
  SVC --> SU
  SVC -->|"hardens key"| REG
  ORC --> CLN
  ORC --> TOOLS
  ORC <--> ST
  SU <--> ST
  ORC --> LOGS
  ORC --> EVT
  CLI -->|"SCM custom commands<br/>128, 129, 130"| SVC
  CLI --> REG
  UP -.->|"deferred custom action<br/>during MSI removal"| REG
```

| Component | Role |
|---|---|
| **Windows service** `WinAutoRepair` | `LocalSystem`, delayed automatic start, Service Control Manager recovery (restart after 60 s). Owns the loop, the maintenance mutex and the lifetime of every child process. |
| **`MaintenanceOrchestrator`** | Turns the effective policy and the state into a plan, runs the cycle step by step and writes checkpoints. |
| **`DiskCleaner`** | The native multi-profile cleanup engine, with dry-run (audit) support. |
| **`ProcessRunner`** | Starts DISM, SFC and `cleanmgr` hidden, captures their output, enforces timeouts and kills the process tree through a Job Object. |
| **`SelfUpdate`** | Polls the update source, verifies the package, runs `msiexec` and confirms the result after the restart. |
| **`UninstallProtection`** | The password check run by the MSI, and the hardening of the policy key. |
| **CLI** (same `WinAutoRepair.exe`) | `status`, `policy`, `trigger`, `run`, `update`, `version`. Talks to the service through SCM custom commands, never through a network port. |
| **Intune scripts** | Win32 detection and uninstall scripts, Remediations (health check and repair) and Custom compliance discovery. Optional, outside the agent. |

## Code map

```
src/
  WinAutoRepair.Core/   Engine library (targets net48 for the agent, plus net8.0, or net10.0 off Windows, for the tests)
    Constants.cs            WarConstants (names, paths, event source, SCM commands) and EngineDefaults
    PolicyModel.cs          Policy schema (single source for the ADMX parity test), range clamping, EffectivePolicy
    ScheduleCalculator.cs   Occurrences, deterministic jitter, catch-up
    MaintenanceOrchestrator.cs  Plan evaluation, cycle, steps, checkpoints, summary JSON
    DiskCleaner.cs          Native cleanup of profiles, system folders and the Recycle Bin
    ToolRunners.cs          DISM, SFC and cleanmgr execution; SFC and DISM result classifiers
    ProcessRunner.cs        Hidden process execution, output decoding, Job Object, process-tree kill
    SystemInspector.cs      Power, metered network, pending reboot, free space, boot id; PowerGate; system paths
    StateStore.cs           Registry-backed state (RegistryStateStore) and an in-memory twin for tests
    SelfUpdate.cs           Self-update state machine and update planner
    SelfUpdatePlatform.cs   HTTPS transport, package verifier (SHA-256, Authenticode, MSI identity), installer
    UninstallProtection.cs  Password check, constant-time compare, policy key hardening
    Logging.cs              CMTrace logger with rotation, Event Log writer
    MiniJson.cs, SimpleJson.cs  Dependency-free JSON reader and writer
  WinAutoRepair.Agent/  Executable
    Program.cs              CLI entry point and the internal commands (service, uninstall-check, cleanup-uninstall)
    WinAutoRepairService.cs Service loop, registry watcher, power events, SCM custom commands
installer/
  Package.wxs               WiX v5 MSI: service, ADMX/ADML, launch conditions, custom actions
ADMX/                       WinAutoRepair.admx and en-US/WinAutoRepair.adml
Intune/                     Win32 detection and uninstall, Remediations, Custom compliance
tools/                      Build-Release.ps1, New-PolicyReference.py, screenshot tooling
tests/                      xUnit unit tests (26) and the Pester end-to-end suite (run as SYSTEM in CI)
```

Every external effect (registry, process execution, power status, HTTP, the Event Log) sits behind an interface (`IStateStore`, `IToolExecutor`, `ISystemInspector`, `IWarLogger`, `IUpdateTransport`, `IUpdatePackageVerifier`, `IUpdateInstaller`), which is why the planner, the schedule, the self-update state machine and the policy schema are covered by unit tests without a Windows service.

## Installer

`installer/Package.wxs` (WiX Toolset v5) builds `WinAutoRepair.msi`:

| Aspect | Behavior |
|---|---|
| Identity | Fixed `UpgradeCode` `7E6A94D8-4C3B-49A2-9E15-8D2B1F54C201`. The ProductCode changes with each version (MajorUpgrade), so detection must use the file version or the `UpgradeCode`, never the product code. |
| Launch conditions | 64-bit Windows with build 26100 or later, and .NET Framework 4.8 or later (release 528040). Skipped when the product is already installed, so removal never fails because of them. |
| Service | `WinAutoRepair` under `C:\Program Files\WinAutoRepair`, `LocalSystem`, delayed automatic start, recovery: restart after 60 s. |
| Templates | `ADMX\WinAutoRepair.admx` and `ADMX\en-US\WinAutoRepair.adml` are copied to `C:\Program Files\WinAutoRepair\PolicyDefinitions`. With `INSTALL_LOCAL_ADMX=1` they are also copied to `C:\Windows\PolicyDefinitions` (the choice is remembered in `HKLM\SOFTWARE\WinAutoRepair\InstallLocalAdmx`, so upgrades keep it). |
| Upgrades | Downgrades are blocked and the same version is not reinstalled. The service is stopped for the swap and started again. |
| Uninstall | `UNINSTALL_PASSWORD` (secure and hidden property) feeds the protection check; `CA_CleanupOnUninstall` removes the `StateFlags4242` cleanup flags, the state key and `%ProgramData%\WinAutoRepair`. The Intune logs folder is kept. `ARPNOMODIFY=1` hides the Modify button. |

## Registry layout

**Policy** (read-only for the agent, written by Intune or Group Policy), `HKLM\SOFTWARE\Policies\WinAutoRepair`:

| Key | Policy | Values (main ones) |
|---|---|---|
| root | 1. Enable automatic maintenance | `Enabled`, `OperationMode`, `VerboseLogging` |
| `Schedule` | 2. Maintenance schedule | `Configured`, `Frequency`, `Hour`, `Minute`, `Sunday`..`Saturday`, `DayOfMonth`, `MonthlyWeekOrdinal`, `IntervalHours`, `RandomJitterMinutes`, `CatchUpIfMissed` |
| `OnDemand` | 3. Run maintenance now | `Enabled`, `RunToken`, `Scope`, `BypassSafeguards` |
| `Safeguards` | 4. Power and network conditions | `Configured`, `RequireAcPower`, `MinBatteryPercent`, `PauseOnBatterySaver`, `SkipDismOnMeteredNetwork` |
| `Repair` | 5. System repair | `Configured`, `RepairSource`, `LimitAccess` |
| `Cleanup` | 6. Disk cleanup | `Configured`, the group switches, `RecycleBinMinAgeDays`, `MinFileAgeDays` |
| `SelfUpdate` | 7. Agent self-update | `Enabled`, `Source`, `TargetVersion`, `SignerThumbprint`, plus its own schedule values in the same key |
| `UninstallProtection` | 8. Uninstall protection | `Enabled`, `Password` (plain or `sha256:<hex>`) |

All integers are range-checked against one schema: out-of-range values are clamped, malformed or missing values fall back to the defaults. Disabled and Not configured behave the same for every policy: the built-in defaults apply, which for policies 1, 3, 7 and 8 means the feature is off.

**State** (written by the service), `HKLM\SOFTWARE\WinAutoRepair`:

| Group | Values |
|---|---|
| Cycle | `RunState` (`Running`, `Interrupted`, ...), `CompletedSteps`, `CurrentStep`, `ResumeAttempts`, `ActiveStartedUtc`, `ActiveBootId`, `ActiveMode`, `ActiveBypassSafeguards`, `ActiveOccurrenceUtc`, `ActiveReason` |
| Last result | `LastRun*`, `LastSuccessUtc`, `LastCoveredOccurrenceUtc`, `LastProcessedToken`, `PendingServiceTrigger` |
| Deferral | `DeferredRepairSinceUtc`, `DeferredOccurrenceUtc`, `LastWinSxSCleanupUtc` |
| Change tracking | `ScheduleFingerprint`, `PolicyFingerprint` |
| Self-update | `SelfUpdate*` (last check, last result, retry counters, failed version, in-progress marker) |
| Install | `InstalledByMsi`, `MsiVersion`, `InstallPath`, `InstallLocalAdmx` |

The boot id used to detect a restart comes from `HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters\BootId`.

## Service loop and plan priority

```mermaid
flowchart TD
  W["Wait: 30 s heartbeat, policy key change<br/>(400 ms debounce), power event, SCM command"] --> L["Load effective policy"]
  L --> LG["Configure logging"]
  LG --> H["Harden policy key<br/>if uninstall protection is enabled"]
  H --> P["SelfUpdate.Poll<br/>confirm a finished update"]
  P --> U{"Update in progress?"}
  U -- yes --> E2["Evaluate self-update only<br/>(skipped while maintenance holds the mutex)"]
  U -- no --> S["SyncPolicyAndEvaluate"]
  S --> X{"Plan?"}
  X -- none --> W
  X -- yes --> C["ExecuteCycle<br/>(Global\WinAutoRepair.Execution)"]
  C --> W
  E2 --> W
```

The service wakes immediately on a change under the policy key (`RegNotifyChangeKeyValue`, 400 ms debounce, which absorbs the burst of values an MDM sync writes), on power events (resume from sleep, power status change) and on the SCM custom commands `128` (trigger now), `129` (reload policy) and `130` (update now). Otherwise it ticks every 30 seconds. Only one maintenance cycle can run at a time (`Global\WinAutoRepair.Execution`); the CLI `run` command takes the same mutex.

`SyncPolicyAndEvaluate` picks **one** plan, in this order:

| Priority | Plan | Condition |
|---|---|---|
| 1 | **Resume** an interrupted cycle | `RunState` is `Running` or `Interrupted` and the boot id changed (or the service restarted): resumes if fewer than 3 attempts were used, after a 5 minute post-boot delay, with the mode and the bypass flag (`ActiveBypassSafeguards`) it started with. Otherwise the cycle is marked failed (event 1002). |
| 2 | **Deferred repair** | A repair was deferred for a pending restart and the device has restarted: runs a repair-only cycle. |
| 3 | **On demand** | The `RunToken` of policy 3 differs from `LastProcessedToken`. Works even if scheduled maintenance is disabled. Runs with the policy's *Ignore power and network conditions* flag. |
| 4 | **Service trigger** | `WinAutoRepair.exe trigger` (SCM command 128) set `PendingServiceTrigger`. Uses the effective Operation mode, works even if scheduled maintenance is disabled, and honors the power and network conditions. |
| 5 | **Schedule** | Requires policy 1 enabled: an occurrence is due, or was missed and catch-up applies. |

## Scheduling model

`ScheduleCalculator` is a pure function over the schedule policy and the local clock, so it is fully unit tested.

| Frequency | Occurrence |
|---|---|
| Daily | Every day at `Hour:Minute` |
| Weekly | The selected weekday at `Hour:Minute` (default Wednesday 02:00) |
| Biweekly | Every second week on the selected weekday. Weeks are counted from the Monday of 2024-01-01, so every device agrees on which weeks are active |
| Monthly on a day | `DayOfMonth`, or the last day of shorter months (`min(day, days in month)`) |
| Monthly on the Nth weekday | `MonthlyWeekOrdinal` 1 to 4, or `5` = last, for the selected weekday |
| Every N hours | `IntervalHours` (1 to 168), anchored at 2024-01-01 `Hour:Minute` |

- **Jitter.** A delay from 0 to `RandomJitterMinutes` is added to each occurrence. It is derived from a SHA-256 of the machine name and the occurrence, so each device has a stable, different offset and fleets do not hit the network and servers at the same minute.
- **On-time tolerance.** An occurrence is "on time" for 20 minutes after its jittered start; after that it counts as missed.
- **Catch-up.** If an occurrence was missed because the device was off or asleep, and catch-up is on, the cycle runs once after a 5 minute post-boot delay, as long as the missed occurrence is at most 30 days old. `LastCoveredOccurrenceUtc` records the occurrence that was served so it is never run twice.
- **Fingerprint.** `ScheduleFingerprint` hashes the schedule policy. When it changes, the agent re-baselines to the new schedule and does not run retroactively for the previous one.

## Maintenance cycle

```mermaid
flowchart TD
  A["Plan chosen"] --> PG{"Power and network<br/>conditions OK?<br/>(or bypass)"}
  PG -- no --> DEF["Wait: event 1003<br/>(once per reason)"]
  PG -- yes --> S0["Event 1010: cycle started<br/>RunState = Running"]
  S0 --> M{"Mode includes<br/>cleanup?"}
  M -- yes --> C1["Step: Cleanup<br/>native cleaner, then cleanmgr<br/>(cleanmgr: SYSTEM service only,<br/>Audit: estimate only)"]
  M -- no --> R
  C1 --> R{"Mode includes<br/>repair?"}
  R -- yes --> R1["Step: Repair<br/>see Repair flow"]
  R -- no --> Z
  R1 --> Z{"Cleanup mode,<br/>component cleanup due?"}
  Z -- yes --> CC["Step: ComponentCleanup<br/>DISM /StartComponentCleanup"]
  Z -- no --> FIN
  CC --> FIN["Result: Success, Warning or Failed<br/>events 1000, 1001, 1002; 1004 if restart needed<br/>write Summary.json"]
```

**Operation modes** (policy 1, and the scope of an on-demand run): 1 *Full* (cleanup, then repair), 2 *Repair only*, 3 *Cleanup only*, 4 *Audit only*.

| Step | Name in logs and state | What runs |
|---|---|---|
| 1 | `FileCleanup`, then `Cleanmgr` | The native cleaner, then `cleanmgr /sagerun:4242` with only the handlers of the enabled groups. `Cleanmgr` is reported as *Skipped* when the cycle does not run inside the SYSTEM service (a console `run`). In *Audit only*: `FileCleanup_Estimate`, a dry run that deletes nothing. |
| 2 | `DISM_RestoreHealth`, `SFC_Pass1`, `SFC_Pass2`, or `RepairDeferred` / `DiskSpaceCheck` | See [Repair flow](#repair-flow). In *Audit only*: `DISM_ScanHealth` and `SFC_VerifyOnly`. |
| 3 | `ComponentCleanup` | `DISM /Online /Cleanup-Image /StartComponentCleanup` (plus `/ResetBase` if enabled). Only when the cycle is not audit, the mode includes cleanup, the *Windows Update files* or *Reset base* group is on, at least 7 days passed since the last run and no restart is pending. |

Limits: a cycle may not exceed 480 minutes. Timeouts: DISM 150 min, SFC 120 min, `cleanmgr` 60 min, component cleanup 120 min. The result is **Success** when every step succeeded, **Warning** when a step ended with a warning or was deferred (for example a repair deferred for a pending restart, a metered-network scan that found repairable corruption, or an SFC pass 1 that needed pass 2), **Failed** when any step failed. A restart that the repair needs is reported separately with event 1004. The device is never restarted.

## Cleanup engine

`DiskCleaner` runs in the service as SYSTEM. It enumerates the profile directories from `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList` (SIDs `S-1-5-21-*` for local and domain accounts, `S-1-12-1-*` for Entra ID accounts), so it reaches profiles of users who are not signed in.

| Group | Targets |
|---|---|
| **Temporary files** | `Windows\Temp`, `Windows\SystemTemp`, the temp folders of the `systemprofile`, `LocalService` and `NetworkService` accounts, and `AppData\Local\Temp` of every profile |
| **Browser caches** | Edge, Chrome and Brave `User Data` (`Cache`, `Code Cache`, `GPUCache`, `DawnCache`, `DawnWebGPUCache`, `DawnGraphiteCache` in each profile, plus `ShaderCache`, `GrShaderCache`, `GraphiteDawnCache` at the root), the new Teams WebView2 cache, Firefox `cache2`, and `INetCache`. Never cookies, passwords, bookmarks, history or extensions |
| **Windows Update files** | `SoftwareDistribution\Download` (minimum age of 3 days, even if the minimum file age is lower), only when the servicing stack is idle (no `Microsoft.Update.Installer` busy, no `TiWorker`) and no restart is pending. Also enables the component-store cleanup step; its `cleanmgr` handlers are Delivery Optimization and BranchCache |
| **Error reports and logs** | WER queues in `ProgramData` and per profile, `CrashDumps`, `Minidump`, `LiveKernelReports` (`*.dmp`), `MEMORY.DMP`, and `CbsPersist_*` logs older than 7 days |
| **System caches** | `thumbcache_*` and `iconcache_*` (always cleaned, age 0), DirectX shader cache (`D3DSCache`), NVIDIA, AMD and Intel shader caches |
| **Recycle Bin** | Each fixed drive, each SID folder; an item is removed when its `$I` metadata `LastWriteTime` (the deletion time) is older than `RecycleBinMinAgeDays` (0 = everything); `$R` and `$I` are removed together |
| Previous Windows installation, Old driver packages, Reset base | Off by default. The first two have no native target: they are carried out only by their `cleanmgr` handlers, so they run only in the SYSTEM service. Reset base adds `/ResetBase` to the component store cleanup |

Safety rules, enforced in code and covered by the end-to-end tests:

- **Never follows reparse points.** Junctions and directory symbolic links are not entered; for a file symlink only the link is deleted, never the target.
- **Age filter.** A file is deleted only when the newer of its creation and last write time is older than the cutoff (`MinFileAgeDays`, default 2).
- Files in use and access-denied files are skipped without failing the cycle. Directories that become empty are removed, but never the target root itself.
- **Dry run.** In *Audit only* the same walk runs and only counts bytes and files.
- **`cleanmgr` only in the SYSTEM service.** `cleanmgr` is built for an interactive user and, started from an administrator console, waited forever on a hidden window in CI. The step therefore checks the process identity: outside SYSTEM it is skipped with the message *Disk Cleanup handlers run only in the SYSTEM service (use 'WinAutoRepair.exe trigger')*, and the native cleaner and the component store cleanup still run. In the service, `StateFlags4242` is set to 2 only for the handlers of the enabled groups and cleared on all others, then `cleanmgr /sagerun:4242` runs with a 60 minute timeout. The flags are cleared again when the product is uninstalled.

## Repair flow

```mermaid
flowchart TD
  A["Repair step"] --> AU{"Audit only?"}
  AU -- yes --> AUD["DISM /ScanHealth<br/>SFC /verifyonly"]
  AU -- no --> PR{"Restart pending?<br/>(CBS RebootPending or<br/>WindowsUpdate RebootRequired)"}
  PR -- yes --> D["Defer: step RepairDeferred<br/>event 1003, runs after next boot"]
  PR -- no --> FS{"System drive has<br/>1024 MB free?"}
  FS -- no --> F["DiskSpaceCheck failed"]
  FS -- yes --> MT{"Metered network,<br/>no local source,<br/>SkipDismOnMeteredNetwork?"}
  MT -- yes --> SC["DISM /ScanHealth only"]
  MT -- no --> RH["DISM /RestoreHealth<br/>(/Source, /LimitAccess if set)"]
  RH --> S1["SFC /scannow, pass 1"]
  SC --> S1
  S1 --> Q{"Pass 1 repaired files<br/>or left some unrepaired?"}
  Q -- yes --> S2["SFC pass 2"]
  Q -- no --> OUT
  S2 --> OUT["Classify result"]
```

- DISM always runs with `/English /LogPath <logs>\WinAutoRepair-DISM.log /LogLevel:3`, plus `/NoRestart` for `/RestoreHealth` and the component store cleanup. The repair source (`/Source`) and `/LimitAccess` are added to `/RestoreHealth` only; `/ScanHealth` (Audit only, metered networks) never uses them.
- The `SFC` result is read primarily from the language-independent `[SR]` lines it writes to `CBS.log` (copied to `WinAutoRepair-SFC.log`); the localized console text is only a fallback. Classes: no violations, repaired, unrepaired, corruption found (verify only), pending restart, failed.
- A second SFC pass runs only when the first pass repaired something or could not repair everything, to prove the repairs held.
- The agent never restarts the device. If the repair leaves a restart pending, event **1004** is written next to the cycle result.

## Resume and checkpoints

A cycle is a list of steps. After each step the orchestrator records it in `CompletedSteps` and keeps `CurrentStep` and `RunState` in the registry, together with the mode, occurrence and reason that started the cycle and the boot id (`ActiveBootId`).

| Event | What happens |
|---|---|
| Service stop, shutdown or restart during a step | The cancellation kills the child process tree, `RunState` becomes `Interrupted`, the step is not marked complete and event **1011** is written. |
| Next start | `ResumeAttempts` is increased and the cycle resumes **from the unfinished step**, skipping completed ones, after the 5 minute post-boot delay. The cycle keeps its mode and its bypass flag: an on-demand run started with *Ignore power and network conditions* resumes with the same bypass (`ActiveBypassSafeguards`), while a scheduled run resumes under the normal conditions. |
| Third failed attempt | The cycle is marked failed (event 1002) so a failing cycle does not loop forever. |
| Power loss | No cancellation runs, but the checkpoints already written survive; the boot id differs, so the same resume logic applies. |

The end-to-end suite proves this: it stops the service in the middle of a real DISM run, checks that the process tree is gone, restarts the service and verifies that the cycle completes and that SFC restored a deliberately corrupted file.

## Process control (Job Object)

`ProcessRunner` starts every external tool hidden, with standard input closed, and assigns it to a Windows **Job Object** configured with `KILL_ON_JOB_CLOSE` and a below-normal priority class for the whole tree (so `DismHost.exe` and the other children inherit it). Output is captured and decoded (OEM and UTF-16 aware). When a timeout expires, the cycle is cancelled or the service stops, the tree is killed through the job, with a `taskkill /T /F` fallback. If the agent itself dies, closing the job handle kills the tools, so no orphaned DISM can keep the servicing stack busy.

## Power and network gate

Evaluated before a cycle starts (and before a scheduled self-update installs), unless the run uses *bypass* (policy 3 *Ignore power and network conditions*, or `run --force`).

| Rule (policy 4) | Default | Effect |
|---|---|---|
| No battery, or on AC power | n/a | Always allowed |
| `RequireAcPower` | off | On battery the cycle waits |
| `MinBatteryPercent` | 20 | On battery below this charge the cycle waits (0 disables) |
| `PauseOnBatterySaver` | off | With Battery Saver on, the cycle waits |
| `SkipDismOnMeteredNetwork` | on | On a metered connection without a local repair source DISM only scans (no download) |

A metered connection is detected through the Windows `INetworkCostManager` (fixed, variable, over data limit or roaming), with the WWAN interface state as a fallback. A wait is logged and shown as event **1003** once per reason, and the cycle starts as soon as the condition clears.

**What *bypass* skips.** The power gate above, the pending-restart deferral of the repair, the 1024 MB free-space check and the metered-network scan-only rule. It is stored in the cycle checkpoint, so it survives an interruption (see [Resume and checkpoints](#resume-and-checkpoints)).

**Self-update and the gate.** A scheduled self-update always waits for an unmetered network and honors the power rules, whatever the policy 4 checkboxes say (those two conditions are fixed on in 3.0). `WinAutoRepair.exe update --now` is the exception: it skips both, and the *Enable* state of the policy, and only waits while a maintenance cycle holds the mutex.

## Self-update

```mermaid
flowchart TD
  T["Own schedule or<br/>update --now"] --> RS["Resolve source"]
  RS --> FM["Fetch manifest or release<br/>HTTPS only, 100 MB limit"]
  FM --> N{"Newer than installed,<br/>or equal to the pin?"}
  N -- no --> IDLE["Nothing to do"]
  N -- yes --> DL["Download to<br/>%ProgramData%\WinAutoRepair\Updates<br/>(SYSTEM + Administrators only)"]
  DL --> V["Verify: SHA-256 and/or Authenticode,<br/>thumbprint, ProductName, UpgradeCode, ProductVersion"]
  V -- rejected --> RJ["Event 1034, delete package,<br/>no retry until next window"]
  V -- ok --> GATE{"Maintenance idle,<br/>power and network OK?"}
  GATE -- no --> WAIT["Wait"]
  GATE -- yes --> IN["Event 1032<br/>msiexec /i ... /qn /norestart<br/>REBOOT=ReallySuppress"]
  IN --> RC["Service restarts as new version<br/>ReconcileAfterStart"]
  RC -- version matches --> OK["Event 1031"]
  RC -- no --> FL["Event 1033, retry in 60 min,<br/>skip the version after 2 failures"]
```

**Source resolution** (automatic, there is no source-type option):

| Source value | Resolved as |
|---|---|
| Empty | The official repository `sesantanajr/Intune-WinAutoRepair` on GitHub |
| `owner/repo` or a `github.com` URL | GitHub Releases: the `WinAutoRepair-update.json` asset through `releases/latest/download`, then the REST API as a fallback |
| `https://...json` | A manifest (version, MSI URL, SHA-256) |
| `https://...msi` | A direct MSI, with `SHA256SUMS.txt` or a `.sha256` file next to it |
| UNC path, local path or folder | An MSI with a checksum file beside it |

**Verification** (`WindowsPackageVerifier`), all of it before `msiexec` runs:

1. **Integrity evidence is mandatory.** The package must have a SHA-256 from the release, the manifest or the sibling file that matches, and/or a valid Authenticode signature. With neither it is rejected as having no integrity evidence.
2. **Signer pinning.** If `SignerThumbprint` is set, a valid signature is mandatory and the signing certificate's thumbprint must equal it. Signature validity uses `WinVerifyTrust` **without a revocation check** (works offline); the chain must still be trusted.
3. **MSI identity.** The MSI `ProductName` and `UpgradeCode` must be the product's, and its `ProductVersion` must equal the version the source advertised.
4. **Version rule.** The version must be newer than the installed one, or exactly the pinned version. Downgrades are never installed, and `MajorUpgrade` also blocks them.

**Installing and confirming.** The installer runs `msiexec /i "<msi>" /qn /norestart REBOOT=ReallySuppress MSIRESTARTMANAGERCONTROL=Disable /l*v "<IME logs>\WinAutoRepair-SelfUpdate-msiexec.log"` and sets an in-progress marker. The MSI replaces the service, which starts again as the new version; `ReconcileAfterStart` compares the running version with the target and writes event **1031** (success) or **1033** (failure). A 45 minute watchdog fails an install that never reports back. Windows Installer busy (1618) retries after 30 minutes; transient errors (network, proxy, outage) retry every 60 minutes, at most 3 attempts. A version that failed twice is skipped until a newer one is published (a manual `update --now` overrides). A rejected package (event 1034) is deleted and not retried until the next window.

**Schedule and gates.** The self-update has its own schedule, stored in the `SelfUpdate` policy key itself (default weekly on Tuesday at 12:00 with up to 120 minutes of jitter). An occurrence is on time for 60 minutes, afterwards it is a catch-up that waits for the post-boot delay. It never starts while the maintenance mutex is held, and it honors the [power and network gate](#power-and-network-gate).

**Fixed in 3.0** (no longer policy options): mode (download and install; `update --check` only validates), stable releases only, power and metered-network conditions always respected for scheduled updates, system proxy, no expected-hash field (the hash comes from the source), and a pinned signer thumbprint always makes the signature mandatory. The official releases are not Authenticode-signed (the release workflow has no signing step), so with the default source the integrity evidence is the SHA-256 published in the same release; see [SECURITY.md](../SECURITY.md#self-update-integrity).

## Uninstall protection

```mermaid
sequenceDiagram
  participant A as Admin or Intune
  participant M as Windows Installer
  participant CA as CA_UninstallCheck (SYSTEM)
  participant R as Policy key
  A->>M: msiexec /x ... UNINSTALL_PASSWORD=...
  M->>CA: deferred custom action after InstallInitialize
  CA->>R: read UninstallProtection (Enabled, Password)
  alt Not enabled or no password
    CA-->>M: exit 0, continue
  else Password correct (plain or sha256:hex)
    CA-->>M: exit 0, event 1023
  else Missing or wrong
    CA-->>M: exit 1, event 1022
    M-->>A: error 1603 and rollback
  end
```

- **Where it runs.** `CA_UninstallCheck` is a deferred, non-impersonated (SYSTEM) custom action that runs `WinAutoRepair.exe uninstall-check "[UNINSTALL_PASSWORD]"` (`HideTarget`, so the value is kept out of the MSI log). Condition: `REMOVE~="ALL" AND NOT UPGRADINGPRODUCTCODE`, so repairs, upgrades and self-updates are never blocked.
- **Check.** The supplied password is compared in constant time with the policy value. For a stored `sha256:<hex>` value the supplied password is hashed with SHA-256 first and compared with the stored hash. The command line and the Intune script always carry the plain password; no double quotes are allowed in it (the script exits with 87 when it finds one).
- **Elevation.** `uninstall-check` must run elevated (Administrator or SYSTEM). The policy key is readable only by SYSTEM and Administrators, so an unelevated caller would see "not configured" and get a misleading "allowed"; instead the command prints an error and exits with **5**. Exit codes: 0 allowed, 1 blocked (the MSI turns it into 1603 and rolls back), 5 not elevated.
- **Key hardening.** While the policy is enabled, every service tick calls `HardenPolicyKey`: `UninstallProtection` gets a protected DACL (inheritance removed) with SYSTEM full control and Administrators read-only. Intune's Policy CSP and Group Policy write as SYSTEM, so they keep working; an administrator who wants to change the value must first take ownership.
- **Cleanup on uninstall.** After an authorized removal, `CA_CleanupOnUninstall` (`cleanup-uninstall`) clears the `StateFlags4242` flags, deletes `HKLM\SOFTWARE\WinAutoRepair` and `%ProgramData%\WinAutoRepair`, and writes event 1021. The Intune logs stay for diagnosis.
- **Scope.** It is tamper resistance, not a boundary against local administrators; see the [threat model](../SECURITY.md#uninstall-protection).

## Command line

The CLI is the same `WinAutoRepair.exe` as the service. It never opens a network port: `trigger` and `update --now` write a flag to the state key and wake the service through an SCM custom command (starting it first if it is stopped).

| Command | Elevation | What it does | Exit code |
|---|---|---|---|
| `status [--json]` | No | Effective policy, state and self-update report. Running the executable without arguments in an interactive console does the same | 0 |
| `policy [--json]` | No | The effective policy as JSON. The uninstall password is never part of it | 0 |
| `trigger` | Yes | Sets `PendingServiceTrigger` and sends SCM command 128. The service runs a cycle with the effective Operation mode, even when scheduled maintenance is disabled, under the normal power and network conditions | 0, 1 (service not reachable), 5 |
| `run [--force] [--audit \| --repair-only \| --cleanup-only] [--verbose]` | Yes | Runs the cycle in the console process, under the same global mutex (if the service is already running a cycle, it says so and does nothing). Refuses to run when *Enable automatic maintenance* is not enabled, unless `--force`; `--force` also bypasses the power and network conditions. The Disk Cleanup handlers are skipped (not the SYSTEM service). Ctrl+C cancels safely and keeps the checkpoint | 0, 1 (cycle failed, or policy not enabled without `--force`), 5 |
| `update [--check] [--json]` | Yes | Resolves the source, downloads and verifies the package, never installs. Works even when *Agent self-update* is not enabled | 0 up to date, 10 update available, 1 failure, 5 |
| `update --now` | Yes | Sets the manual-update flag and sends SCM command 130; the service downloads, verifies and installs | 0, 1, 5 |
| `version`, `help` | No | | 0 |
| `uninstall-check`, `cleanup-uninstall`, `service` | Internal | Called by the MSI and the Service Control Manager. `uninstall-check` needs elevation too (see [Uninstall protection](#uninstall-protection)) | |

An unknown command prints an error and exits with 2.

## Logs, summary and events

Folder: `C:\ProgramData\Microsoft\IntuneManagementExtension\Logs`, collected by Intune's *Collect diagnostics*. If it cannot be written the agent falls back to `%ProgramData%\WinAutoRepair\Logs`.

| File | Content |
|---|---|
| `WinAutoRepair.log` | CMTrace format, UTF-8 with BOM. Rotated at 5 MB to `WinAutoRepair-yyyyMMdd-HHmmss.log`, 4 archives kept. `VerboseLogging` (policy 1) adds detail |
| `WinAutoRepair-DISM.log` | DISM's own log, `/LogLevel:3`. Moved to a `.lo_` file at 10 MB (twice the main log limit) |
| `WinAutoRepair-SFC.log` | The `[SR]` lines taken from `CBS.log` (UTF-8 with BOM, rewritten by each SFC run except that the second pass appends; moved to a `.lo_` file at 10 MB) |
| `WinAutoRepair-Summary.json` | `schemaVersion` `3.0`: `generatedUtc`, `computerName`, `osVersion`, `agentVersion`, `lastRun` (per-step results) and `status` |
| `WinAutoRepair-SelfUpdate-msiexec.log` | Verbose `msiexec` log of the last self-update |

**Event IDs** (Application log, source `WinAutoRepair`):

| ID | Meaning |
|---|---|
| 1000 / 1001 / 1002 | Cycle succeeded / finished with warnings / failed |
| 1003 | Cycle deferred (power, network or pending restart), once per reason |
| 1004 | A restart is required; the agent does not restart the device |
| 1010 | Cycle started |
| 1011 | Cycle interrupted by shutdown or service stop; checkpoint saved |
| 1020 | Service started |
| 1021 | Product uninstalled (state removed) |
| 1022 / 1023 | Uninstall blocked (missing or wrong password) / authorized |
| 1030 | Update available (notify) |
| 1031 | Self-update succeeded |
| 1032 | Installing the update |
| 1033 | Self-update failed |
| 1034 | Update package rejected by verification |

## Engine constants

Fixed values (`EngineDefaults`, `WarConstants` and the service loop). Most of them were policy options in 2.x:

| Constant | Value |
|---|---|
| Maximum cycle duration | 480 min |
| Resume attempts after an interruption | 3 |
| Delay after boot before resuming or catching up | 5 min |
| Catch-up maximum age | 30 days |
| On-time tolerance of an occurrence | 20 min |
| Minimum free space on the system drive for repair | 1024 MB |
| Minimum interval between component-store cleanups | 7 days |
| Tool timeouts | DISM 150 min, SFC 120 min, `cleanmgr` 60 min, component cleanup 120 min |
| Log rotation | 5 MB per file, 4 archives |
| Self-update package limit | 100 MB |
| Service heartbeat | 30 s |
