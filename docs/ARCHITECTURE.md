**English** · [Português (Brasil)](ARCHITECTURE.pt-BR.md)

# Architecture

This document is for contributors. It describes how the code is organized, the rules the design follows, and where to make a change. The administrator's view of the same behavior is in the wiki page [How it works](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/How-It-Works). Larger decisions have their own record in [decisions](decisions), starting with [why the agent is written in C#](decisions/0001-csharp-or-rust.md).

## Design rules

- **One platform.** Windows 11 24H2 (build 26100) or later, x64. The agent is an x64 program in an x64 package. The MSI launch conditions enforce the Windows version; CI checks that the install fails with 1603 on an older build and that the service runs as an x64 process.
- **Policy is the only interface.** Everything an administrator can change is one of the ten ADMX policies under `HKLM\SOFTWARE\Policies\WinAutoRepair`. Everything else is a constant in `EngineDefaults` (`Constants.cs`).
- **Silent.** The agent never shows a window, never prompts and never restarts the device.
- **Safe by default when values are wrong.** Out-of-range numbers are clamped, malformed or missing values fall back to defaults, and **Disabled** behaves like **Not configured**. Two settings fail closed instead, because they decide which code is installed: a malformed update source and a malformed signer thumbprint block every update. `PolicyWarnings` tells the administrator about values that do not do what they seem to.
- **Idle means idle.** Between two looks at the policy the service always rests. Nothing that stays due may turn into a loop without a pause.
- **No runtime dependencies.** The agent targets .NET Framework 4.8, which ships with Windows 11. JSON is read and written by `MiniJson` and `SimpleJson`.
- **Testable core.** All Windows access goes through interfaces, so the engine runs in unit tests on any OS.

## Projects

| Project | Target | Content |
|---|---|---|
| `src/WinAutoRepair.Core` | `net48` and .NET 10 (for tests) | The engine. No `Main`, no service code. |
| `src/WinAutoRepair.Agent` | `net48`, x64 | `WinAutoRepair.exe`: `Program.cs` (command line) and `WinAutoRepairService.cs` (service host, registry watcher). |
| `installer` | WiX v5 | `Package.wxs`: files, service, event source, launch conditions, custom actions. |
| `ADMX` | | `WinAutoRepair.admx` and `en-US\WinAutoRepair.adml`. |
| `tests/WinAutoRepair.Core.Tests` | xUnit | Unit tests against fakes of the interfaces below, on .NET Framework 4.8 and .NET 10. |
| `tests/Integration.Windows.Tests.ps1` | Pester 5 | End-to-end tests on a real Windows machine, run as SYSTEM in CI. |

## Code map (`WinAutoRepair.Core`)

| File | Responsibility |
|---|---|
| **Policy** | |
| `PolicyModel.cs` | The policy classes, `PolicySchemaField` (value name, type, default, range for every setting) and `PolicyLoader`, which turns registry values into an `EffectivePolicy`. |
| `PolicyWarnings.cs` | Finds settings that do not do what the administrator probably expects. The log and the `policy` command show them. |
| `PolicySettler.cs` | Holds a changed policy back until it has stayed the same for 10 seconds. |
| `Constants.cs` | Product constants, `EngineDefaults` (timeouts and limits), the Disk Cleanup handler names per group, the DISM error hints. |
| **Deciding what to do** | |
| `AgentLoop.cs` | One pass of the service: read the policy, then start whatever is due. |
| `MaintenanceOrchestrator.cs` | Plan selection (`SyncPolicyAndEvaluate`), the conditions of a run, the cycle (`TryExecuteCycle`), the summary JSON and the status report. |
| `ScheduleCalculator.cs` | Occurrences for the six frequencies, the deterministic random delay, schedule descriptions. |
| `OccurrenceCoverage.cs` | Which scheduled occurrences were handled, by the time they show on the clock. Deals with time zones, daylight saving and a wrong clock. Used by maintenance and self-update. |
| `SystemInspector.cs` | `ISystemInspector`: clock, uptime, boot id, power, sessions in use, metered network, pending restart, free space, profiles. `AwakeClock` measures time limits without the time spent asleep. |
| `BootSession.cs` | The id of the current Windows session, in a volatile registry key. |
| **Doing it** | |
| `ToolRunners.cs` | `IToolExecutor`: runs DISM, SFC, `chkdsk`, `cleanmgr` and the native cleaner. |
| `ToolOutcome.cs` | The command lines of the tools, and what their results mean. |
| `SfcMessages.cs` | Reads the result messages of `sfc.exe` from the language files of the device, so SFC is understood in every display language. |
| `CleanmgrHandlers.cs` | Chooses the Windows Disk Cleanup handlers that the policy allows. |
| `DiskCleaner.cs`, `SafeDelete.cs`, `FolderEntry.cs` | The native cleaner: target lists per group, profile enumeration, listing and deletion through handles, without a path length limit and without following links. |
| `PathExclusions.cs` | **Never clean these folders or files**: wildcards and the variables of every user profile. |
| `ProcessRunner.cs` | Child processes in a Job Object, below-normal priority, hidden, with timeouts. |
| `KeepAwake.cs` | The power request that keeps Windows from sleeping by itself during a run on AC power. |
| `ExecutionLock.cs` | The `Global\WinAutoRepair.Execution` mutex with a SYSTEM/Administrators DACL. |
| **Keeping track** | |
| `StateStore.cs` | `IStateStore` over `HKLM\SOFTWARE\WinAutoRepair`. |
| `CycleCheckpoint.cs` | The finished steps of the running cycle, with their results. |
| `RunHistory.cs` | The last ten runs. |
| `AtomicFile.cs` | Replaces the summary file in one step, so a reader never finds it missing or half written. |
| `Logging.cs` | `IWarLogger`: the CMTrace log, rotation and the Application event log. |
| `CrashReport.cs` | What the service writes (log line and event 1024) when an error that nothing caught ends it. |
| **Updating and removing** | |
| `SelfUpdate.cs`, `SelfUpdatePlatform.cs` | `SelfUpdateManager` (schedule, retries, state) and the platform parts: `IUpdateTransport` (HTTPS and file copy), `IUpdatePackageVerifier` (hash, Authenticode, MSI properties), `IUpdateInstaller` (`msiexec`). |
| `UninstallProtection.cs` | Password check for the MSI custom action and the hardening of the policy key. |

## Registry

**Policy** (`HKLM\SOFTWARE\Policies\WinAutoRepair`, read only): the root key for **Enable automatic maintenance**, and the subkeys `Schedule`, `OnDemand`, `Safeguards`, `UserActivity`, `Repair`, `Cleanup`, `LowDiskSpace`, `SelfUpdate` and `UninstallProtection`. The full list of values is generated into [POLICIES.md](POLICIES.md).

**State** (`HKLM\SOFTWARE\WinAutoRepair`, written by the agent):

| Group | Values |
|---|---|
| Current cycle | `RunState`, `CurrentStep`, `ActiveSteps`, `ResumeAttempts`, `ActiveStartedUtc`, `ActiveBootId`, `ActiveMode`, `ActiveReason`, `ActiveBypassSafeguards`, `ActiveOccurrenceUtc` |
| Last run | `LastRunStartUtc`, `LastRunEndUtc`, `LastRunReason`, `LastRunResult`, `LastRunSummary`, `LastRunFreedBytes`, `LastRunRebootRequired`, `LastSuccessUtc`, `RunHistory` |
| Scheduling | `LastCoveredOccurrenceUtc`, `LastCoveredOccurrenceOffsetMinutes`, `ScheduleFingerprint`, `PolicyFingerprint`, `PolicyEnabled`, `LastPolicySyncUtc` |
| Waiting | `LastDeferredReason`, `UserWaitSinceUtc`, `UserWaitReason`, `UserWaitOccurrenceUtc`, `BusySinceUtc`, `BusyUntilUtc`, `DeferredRepairSinceUtc`, `DeferredRepairBootId`, `DeferredOccurrenceUtc` |
| Requests and intervals | `LastProcessedToken`, `PendingServiceTrigger`, `LastWinSxSCleanupUtc`, `LastCleanupUtc` |
| Service | `Version`, `FirstStartUtc`, `ServiceStartedUtc`, `InstallLocalAdmx` (written by the MSI) |
| Self-update | `SelfUpdate*`: schedule fingerprint, covered occurrence, last check and result, available and in-progress version, failure and retry counters, deferral, manual request |

The Intune scripts read `LastRunResult`, `LastSuccessUtc`, `FirstStartUtc` and a few others by name. Renaming one breaks them, and an upgrade must understand the values that the previous version left behind.

A restart is detected by comparing `ActiveBootId` with the `Id` in the volatile subkey `Session`. Windows drops a volatile key at every restart and keeps it through sleep, hibernation and fast startup, so neither a clock correction nor a wake-up looks like a restart.

## Service loop and plans

`WinAutoRepairService` runs one worker thread and one registry watcher thread. The worker makes a pass every 30 seconds, or sooner when the watcher (`RegNotifyChangeKeyValue`, 400 ms debounce), a power event or a custom control code (128 `trigger`, 130 `update --now`) sets the wake event. Each pass (`AgentLoop.RunPass`):

1. Loads the policy and, when uninstall protection is enabled, hardens its key at once.
2. Polls a running self-update installation. While one runs, nothing else happens.
3. Waits until the policy has not changed for 10 seconds. Group Policy and Intune write value by value and may remove everything first.
4. Asks `SyncPolicyAndEvaluate` for a `PendingCyclePlan`. The order is: resume, repair after a deferred restart, on-demand token, `trigger` request, schedule or catch-up, low disk space. The schedule needs **Enable automatic maintenance** and the last one needs its own policy.
5. Runs the cycle, unless a condition holds it back. In that case, or without a plan, it asks `SelfUpdateManager.Evaluate` for an update plan, so a run that waits for days does not block the updates.

An error inside a pass is logged once, with its stack, and the next pass goes on. An error that nothing catches, on any thread, ends the process: `CrashReport` writes it to the log and raises event 1024, and the recovery settings of the service start it again after a minute. A cycle that was running is then recorded as failed, like after any other end of the process without a restart of Windows, so a defect cannot repeat the same cycle forever.

A schedule change (detected by `ScheduleFingerprint`) baselines the covered occurrence on the latest past occurrence, so a new schedule never runs retroactively. Occurrences are compared by their local time ("Wednesday 02:00"): the state keeps the UTC time and the offset that was valid then.

## Conditions of a run

`TryExecuteCycle` takes the global mutex and then asks `IsHeldBack`:

- **Power** (`PowerGate`): AC power, battery level, Battery Saver. Applies to every run that does not bypass the conditions, also from the console.
- **User** (`UserActivityPolicy`): the device counts as in use while an unlocked session is active, and for 5 minutes after. The wait is counted from its start, across restarts, up to the longest wait of the policy. It does not apply to `run`, where an administrator is sitting at the console.

A plan that is held back stays due. The reason is logged once, raises event 1003 and is shown by `status`.

## Cycle and checkpoints

The steps depend on the mode: native cleaner and `cleanmgr`, repair (`RunRepair`: pending restart and free space checks, optional `chkdsk /scan`, DISM, SFC with an optional second pass), and component store cleanup. Each step runs through `Checkpointed(stepId, ...)`, which records `CurrentStep`, skips steps that are already finished, and adds the result of the step to `ActiveSteps` unless it failed or was interrupted. A resumed cycle loads those results, takes the same decisions and reports the whole work.

Cancellation has two sources. A service stop or shutdown cancels the token: the running tool is ended, `RunState` becomes `Interrupted` (event 1011) and the plan resumes after the next boot. Ctrl+C in a console run marks the cycle `Cancelled` (exit 1223) and clears the checkpoint. A cycle still `Running` on a new boot is treated as interrupted; one still `Running` on the same boot after the process is gone is marked `Failed`.

A cleanup for low disk space is different on purpose: it never touches `LastRun*` or the summary file, which describe maintenance, and it is not resumed.

## Self-update

`SelfUpdateManager` owns the schedule, the state and the retry policy and is platform-free. It resolves a candidate from the source (`UpdateFeedResolver`: GitHub release download URLs, an HTTPS manifest or MSI, or a share), downloads it through `IUpdateTransport` into the protected `Updates` folder, verifies it through `IUpdatePackageVerifier`, and hands it to `IUpdateInstaller`. After the service restarts, `ReconcileAfterStart` confirms the version or records the failure. Trust failures throw `SecurityException` and are never retried before the next window.

## Installer

`Package.wxs` installs the service (LocalSystem, delayed auto start, restart on failure, a DACL without user-defined control rights for interactive and service logons), the event source, the reference copy of the templates and, with `INSTALL_LOCAL_ADMX=1`, a copy in `C:\Windows\PolicyDefinitions`. Two deferred custom actions run as SYSTEM:

- `CA_UninstallCheck` runs `WinAutoRepair.exe uninstall-check "[UNINSTALL_PASSWORD]"` on removal (not on upgrade). A non-zero exit rolls the removal back.
- `CA_CleanupOnUninstall` runs `cleanup-uninstall` after the service stops, to remove the state key, the `StateFlags4242` values and downloaded packages.

The `UpgradeCode` must never change: self-update, the Intune uninstall script and `MajorUpgrade` rely on it. The names of the release files must not change either: agents in the field look for them.

## Tests

- **Unit tests.** `SimulatedDevice` is a device with a clock, power, sessions and disk space that a test can change; `UpdateRig` is the same for the self-update. Tests of the file system, the registry and the log use the real ones, in a folder or key of their own.
- **End-to-end tests.** CI runs them as SYSTEM on Windows Server 2025 (x64). They also run on Windows 11 on Arm, where Windows emulates x64; a failure there is shown but does not fail the run. They install the published previous version, let it update itself to the new build, and then go through cleanup, repair, waiting, resuming, self-update, uninstall protection and removal with the real tools.
- **Policy parity.** `CoreAndAdmxTests` fails when the ADMX, the ADML, the schema or the version numbers disagree.

## Adding a setting

1. Add the element to `WinAutoRepair.admx` and its label and help text to `en-US\WinAutoRepair.adml`.
2. Add the property and its `PolicySchemaField` (default and range) in `PolicyModel.cs`, and read it in `PolicyLoader`. The default must be what the agent does while an administrator still uses older templates.
3. Use it in the engine and cover it with a unit test. If a value can be written that does nothing or does harm, add a warning to `PolicyWarnings.cs`.
4. Describe it in both languages in `tools/New-PolicyReference.py`, then run `python3 tools/New-PolicyReference.py` to regenerate `docs/POLICIES.md` and `docs/POLICIES.pt-BR.md`. `python3 tools/New-PolicyReference.py --check` fails while they are out of date.
5. Update the wiki page of that policy.

Never remove an element or change the namespace of the ADMX: Intune refuses a changed template while profiles use it, and existing profiles refer to the settings by name.
