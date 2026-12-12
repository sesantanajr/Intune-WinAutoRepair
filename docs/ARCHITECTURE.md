**English** · [Português (Brasil)](ARCHITECTURE.pt-BR.md)

# Architecture

This document is for contributors. It describes how the code is organized, the rules the design follows, and where to make a change. The administrator's view of the same behavior is in the wiki page [How it works](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/How-It-Works).

## Design rules

- **One platform.** Windows 11 24H2 (build 26100) or later, 64-bit. The MSI launch conditions enforce it; CI checks that the install fails with 1603 on an older build.
- **Policy is the only interface.** Everything an administrator can change is one of the eight ADMX policies under `HKLM\SOFTWARE\Policies\WinAutoRepair`. Everything else is a constant in `EngineDefaults` (`Constants.cs`).
- **Silent.** The agent never shows a window, never prompts and never restarts the device.
- **Safe by default when values are wrong.** Out-of-range numbers are clamped, malformed or missing values fall back to defaults, and **Disabled** behaves like **Not configured**.
- **No runtime dependencies.** The agent targets .NET Framework 4.8, which ships with Windows 11. JSON is read and written by `MiniJson` and `SimpleJson`.
- **Testable core.** All Windows access goes through interfaces, so the engine runs in unit tests on any OS.

## Projects

| Project | Target | Content |
|---|---|---|
| `src/WinAutoRepair.Core` | `net48` and a modern .NET (for tests) | The engine. No `Main`, no service code. |
| `src/WinAutoRepair.Agent` | `net48`, x64 | `WinAutoRepair.exe`: `Program.cs` (command line) and `WinAutoRepairService.cs` (service loop). |
| `installer` | WiX v5 | `Package.wxs`: files, service, event source, launch conditions, custom actions. |
| `ADMX` | | `WinAutoRepair.admx` and `en-US\WinAutoRepair.adml`. |
| `tests/WinAutoRepair.Core.Tests` | xUnit | Unit tests against fakes of the interfaces below. |
| `tests/Integration.Windows.Tests.ps1` | Pester 5 | End-to-end tests on a real Windows machine, run as SYSTEM in CI. |

## Code map (`WinAutoRepair.Core`)

| File | Responsibility |
|---|---|
| `PolicyModel.cs` | The policy classes, `PolicySchemaField` (value name, type, default, range for every setting) and `PolicyLoader`, which turns registry values into an `EffectivePolicy`. |
| `Constants.cs` | Product constants, `EngineDefaults` (timeouts and limits), the Disk Cleanup handler names per group, the DISM error hints. |
| `ScheduleCalculator.cs` | Occurrences for the six frequencies, the deterministic random delay, schedule descriptions. |
| `MaintenanceOrchestrator.cs` | Plan selection (`SyncPolicyAndEvaluate`), the cycle (`ExecuteCycle`), checkpoints, deferrals, the summary JSON and the status report. |
| `ToolRunners.cs` | `IToolExecutor`: runs DISM, SFC, `cleanmgr` and the native cleaner, and turns their output into `StepExecutionResult`. |
| `DiskCleaner.cs`, `SafeDelete.cs` | The native cleaner: target lists per group, profile enumeration, handle-bound deletion that never follows links. |
| `ProcessRunner.cs` | Child processes in a Job Object, below-normal priority, hidden, with timeouts. |
| `SystemInspector.cs` | `ISystemInspector`: clock, boot id, power state, metered network, pending restart, free space, profiles. |
| `ExecutionLock.cs` | The `Global\WinAutoRepair.Execution` mutex with a SYSTEM/Administrators DACL. |
| `SelfUpdate.cs`, `SelfUpdatePlatform.cs` | `SelfUpdateManager` (schedule, retries, state) and the platform parts: `IUpdateTransport` (HTTPS and file copy), `IUpdatePackageVerifier` (hash, Authenticode, MSI properties), `IUpdateInstaller` (`msiexec`). |
| `UninstallProtection.cs` | Password check for the MSI custom action and the hardening of the policy key. |
| `StateStore.cs` | `IStateStore` over `HKLM\SOFTWARE\WinAutoRepair`, plus checkpoint helpers. |
| `Logging.cs` | `IWarLogger`: the CMTrace log, rotation and the Application event log. |

## Registry

**Policy** (`HKLM\SOFTWARE\Policies\WinAutoRepair`, read only): the root key for **Enable automatic maintenance**, and the subkeys `Schedule`, `OnDemand`, `Safeguards`, `Repair`, `Cleanup`, `SelfUpdate` and `UninstallProtection`. The full list of values is generated into [POLICIES.md](POLICIES.md).

**State** (`HKLM\SOFTWARE\WinAutoRepair`, written by the agent):

| Group | Values |
|---|---|
| Current cycle | `RunState`, `CurrentStep`, `CompletedSteps`, `ResumeAttempts`, `ActiveStartedUtc`, `ActiveBootId`, `ActiveMode`, `ActiveReason`, `ActiveBypassSafeguards`, `ActiveOccurrenceUtc` |
| Last run | `LastRunStartUtc`, `LastRunEndUtc`, `LastRunReason`, `LastRunResult`, `LastRunSummary`, `LastRunFreedBytes`, `LastRunRebootRequired`, `LastSuccessUtc` |
| Scheduling | `LastCoveredOccurrenceUtc`, `ScheduleFingerprint`, `PolicyFingerprint`, `PolicyEnabled`, `LastPolicySyncUtc`, `LastDeferredReason` |
| Requests | `LastProcessedToken`, `PendingServiceTrigger`, `DeferredRepairSinceUtc`, `DeferredOccurrenceUtc`, `LastWinSxSCleanupUtc` |
| Service | `Version`, `FirstStartUtc`, `ServiceStartedUtc`, `InstallLocalAdmx` (written by the MSI) |
| Self-update | `SelfUpdate*`: schedule fingerprint, last check and result, available and in-progress version, failure and retry counters, deferral, manual request |

A restart is detected by comparing `ActiveBootId` with the kernel boot counter (`PrefetchParameters\BootId`), with the boot time as a fallback.

## Service loop and plans

`WinAutoRepairService` runs one worker thread and one registry watcher thread. The worker loops every 30 seconds, or sooner when the watcher (`RegNotifyChangeKeyValue`, 400 ms debounce), a power event or a custom control code (128 `trigger`, 130 `update --now`) sets the wake event. Each pass:

1. Loads the policy and, when uninstall protection is enabled, hardens its key.
2. Polls a running self-update installation. While one runs, nothing else happens.
3. Asks `SyncPolicyAndEvaluate` for a `PendingCyclePlan`. The order is: resume, repair after a deferred restart, on-demand token, `trigger` request, schedule or catch-up. Only the last one needs **Enable automatic maintenance**.
4. Runs the cycle if there is a plan, otherwise asks `SelfUpdateManager.Evaluate` for an update plan.

A schedule change (detected by `ScheduleFingerprint`) baselines the covered occurrence on the latest past occurrence, so a new schedule never runs retroactively.

## Cycle and checkpoints

`ExecuteCycle` takes the global mutex, applies the power gate, then runs the steps for the mode: native cleaner and `cleanmgr`, repair (`RunRepair`: pending restart and free space checks, DISM, SFC with an optional second pass), and component store cleanup. Each step runs through `Checkpointed(stepId, ...)`, which records `CurrentStep`, skips steps already in `CompletedSteps`, and adds the step to `CompletedSteps` unless it failed or was interrupted.

Cancellation has two sources. A service stop or shutdown cancels the token: the running tool is ended, `RunState` becomes `Interrupted` (event 1011) and the plan resumes after the next boot. Ctrl+C in a console run marks the cycle `Cancelled` (exit 1223) and clears the checkpoint. A cycle still `Running` on a new boot is treated as interrupted; one still `Running` on the same boot after the process is gone is marked `Failed`.

## Self-update

`SelfUpdateManager` owns the schedule, the state and the retry policy and is platform-free. It resolves a candidate from the source (`UpdateFeedResolver`: GitHub release download URLs, an HTTPS manifest or MSI, or a share), downloads it through `IUpdateTransport` into the protected `Updates` folder, verifies it through `IUpdatePackageVerifier`, and hands it to `IUpdateInstaller`. After the service restarts, `ReconcileAfterStart` confirms the version or records the failure. Trust failures throw `SecurityException` and are never retried before the next window.

## Installer

`Package.wxs` installs the service (LocalSystem, delayed auto start, restart on failure, a DACL without user-defined control rights for interactive and service logons), the event source, the reference copy of the templates and, with `INSTALL_LOCAL_ADMX=1`, a copy in `C:\Windows\PolicyDefinitions`. Two deferred custom actions run as SYSTEM:

- `CA_UninstallCheck` runs `WinAutoRepair.exe uninstall-check "[UNINSTALL_PASSWORD]"` on removal (not on upgrade). A non-zero exit rolls the removal back.
- `CA_CleanupOnUninstall` runs `cleanup-uninstall` after the service stops, to remove the state key, the `StateFlags4242` values and downloaded packages.

The `UpgradeCode` must never change: self-update, the Intune uninstall script and `MajorUpgrade` rely on it.

## Adding a setting

1. Add the element to `WinAutoRepair.admx` and its label and help text to `en-US\WinAutoRepair.adml`.
2. Add the property and its `PolicySchemaField` (default and range) in `PolicyModel.cs`, and read it in `PolicyLoader`.
3. Use it in the engine and cover it with a unit test. `CoreAndAdmxTests` fails if the ADMX, the ADML and the schema disagree.
4. Run `python3 tools/New-PolicyReference.py` to regenerate `docs/POLICIES.md` and `docs/POLICIES.pt-BR.md`. `python3 tools/New-PolicyReference.py --check` fails while they are out of date.
5. Update the wiki page of that policy.
