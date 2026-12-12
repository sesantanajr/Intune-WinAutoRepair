using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Threading;

namespace WinAutoRepair.Core
{
    public sealed class PendingCyclePlan
    {
        public string Reason { get; set; } // Scheduled, CatchUp, Resume, OnDemand, DeferredReboot, Manual, ServiceTrigger
        public AgentOperationMode EffectiveMode { get; set; } = AgentOperationMode.Full;
        public DateTime? ScheduledOccurrenceUtc { get; set; }
        public string OnDemandToken { get; set; }
        public bool BypassSafeguards { get; set; }
        public bool IsResume { get; set; }
        public int ResumeAttemptNumber { get; set; }
        /// <summary>Started by 'WinAutoRepair.exe run': a cancellation (Ctrl+C) ends the cycle instead of saving it for later.</summary>
        public bool FromConsole { get; set; }
    }

    public sealed class AgentStatusReport
    {
        public string Version { get; set; } = WarConstants.Version;
        public string ServiceName { get; set; } = WarConstants.ServiceName;
        public string ServiceStatus { get; set; } = "Unknown";
        public bool AgentEnabled { get; set; }
        public string OperationMode { get; set; }
        public string Schedule { get; set; }
        public string NextScheduledRun { get; set; }
        public string RunState { get; set; }
        public string CurrentStep { get; set; }
        public string LastRunStart { get; set; }
        public string LastRunEnd { get; set; }
        public string LastRunReason { get; set; }
        public string LastRunResult { get; set; }
        public string LastRunSummary { get; set; }
        public long LastRunFreedBytes { get; set; }
        public string LastRunFreedFormatted { get; set; }
        public bool LastRunRebootRequired { get; set; }
        public string LastSuccess { get; set; }
        public string LastCoveredOccurrence { get; set; }
        public string LastPolicySync { get; set; }
        public string LastDeferredReason { get; set; }
        public string PendingSystemReboot { get; set; }
        public bool UninstallProtection { get; set; }
        public string LogDirectory { get; set; }
        public string MainLogFile { get; set; }
        public string SummaryJsonFile { get; set; }

        public bool SelfUpdateEnabled { get; set; }
        public string SelfUpdateSource { get; set; } = "-";
        public string SelfUpdateSchedule { get; set; } = "-";
        public string SelfUpdateNextCheck { get; set; } = "-";
        public string SelfUpdateLastCheck { get; set; } = "-";
        public string SelfUpdateLastResult { get; set; } = "-";
        public string SelfUpdateLastDetail { get; set; } = "-";
        public string SelfUpdateAvailableVersion { get; set; } = "-";
        public string SelfUpdateInProgress { get; set; } = "-";
        public string SelfUpdateDeferredReason { get; set; } = "-";
    }

    public sealed class MaintenanceOrchestrator
    {
        private readonly IStateStore _state;
        private readonly ISystemInspector _inspector;
        private readonly IToolExecutor _tools;
        private readonly IWarLogger _log;
        private readonly bool _useGlobalMutex;

        private DateTime _lastWakeUtc;

        public MaintenanceOrchestrator(
            IStateStore state,
            ISystemInspector inspector,
            IToolExecutor tools,
            IWarLogger log,
            bool useGlobalMutex = true)
        {
            _state = state;
            _inspector = inspector;
            _tools = tools;
            _log = log;
            _useGlobalMutex = useGlobalMutex;
            _lastWakeUtc = inspector.BootTimeUtc;
        }

        /// <summary>Adds the self-update fields to the status block of WinAutoRepair-Summary.json.</summary>
        public Action<AgentStatusReport, EffectivePolicy> StatusExtension { get; set; }

        public void NotifySystemWakeOrResume()
        {
            _lastWakeUtc = _inspector.UtcNow;
            _log.Write("Service", "Power event (resume from sleep, hibernation or Fast Startup).", WarLogSeverity.Verbose);
        }

        public PendingCyclePlan SyncPolicyAndEvaluate(EffectivePolicy policy)
        {
            DateTime utcNow = _inspector.UtcNow;
            DateTime localNow = _inspector.LocalNow;

            string polFp = policy.GetPolicyFingerprint();
            string prevPolFp = _state.GetString("PolicyFingerprint", "");
            bool policyChanged = !string.Equals(polFp, prevPolFp, StringComparison.Ordinal);

            // This runs every few seconds: record the sync time when the policy changes, otherwise at most every 5 minutes.
            DateTime? lastSync = _state.GetUtcDate("LastPolicySyncUtc");
            if (policyChanged || !lastSync.HasValue || utcNow < lastSync.Value || utcNow - lastSync.Value >= TimeSpan.FromMinutes(5))
                _state.SetUtcDate("LastPolicySyncUtc", utcNow);
            _state.SetString("Version", WarConstants.Version);
            int wasEnabled = _state.GetInt("PolicyEnabled", -1);
            _state.SetInt("PolicyEnabled", policy.Agent.Enabled ? 1 : 0);
            bool justEnabled = policy.Agent.Enabled && wasEnabled == 0;

            string schedFp = policy.GetScheduleFingerprint();
            string prevSchedFp = _state.GetString("ScheduleFingerprint", "");
            if (justEnabled || !string.Equals(schedFp, prevSchedFp, StringComparison.Ordinal))
            {
                // A new or changed schedule, or maintenance that was just turned on, takes the previous occurrence as its
                // baseline: enabling the policy or changing the time never starts a surprise run on the whole fleet.
                DateTime? currentLastOcc = ScheduleCalculator.GetLastOccurrence(policy.Schedule, localNow);
                if (currentLastOcc.HasValue)
                    _state.AdvanceCoveredOccurrence(currentLastOcc.Value.ToUniversalTime());

                _state.SetString("ScheduleFingerprint", schedFp);
                if (justEnabled)
                    _log.Write("Policy", $"Maintenance enabled. The first run is the next occurrence: {ScheduleCalculator.DescribeSchedule(policy.Schedule)}.");
                else if (!string.IsNullOrEmpty(prevSchedFp))
                    _log.Write("Policy", $"Schedule changed: {ScheduleCalculator.DescribeSchedule(policy.Schedule)}.");
            }

            if (policyChanged)
            {
                _state.SetString("PolicyFingerprint", polFp);
                _log.Write("Policy", $"Policy applied (maintenance {(policy.Agent.Enabled ? "enabled" : "standby")}, mode {policy.Agent.OperationMode}, " +
                                     $"schedule {ScheduleCalculator.DescribeSchedule(policy.Schedule)}, cleanup [{string.Join(", ", policy.Cleanup.EnabledGroups())}], " +
                                     $"self-update {(policy.SelfUpdate.Enabled ? "on" : "off")}, uninstall protection {(policy.UninstallProtection.IsActive ? "on" : "off")}).");
            }

            // Another process (for example 'WinAutoRepair.exe run' in a console) owns the cycle right now.
            if (_useGlobalMutex && ExecutionLock.IsHeldByAnotherProcess())
            {
                _log.Write("Service", "A maintenance cycle is running in another process.", WarLogSeverity.Verbose);
                return null;
            }

            // 1) Resume a cycle interrupted by restart, shutdown or power loss
            string runState = _state.GetString("RunState", "Idle");
            if (string.Equals(runState, "Running", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(runState, "Interrupted", StringComparison.OrdinalIgnoreCase))
            {
                DateTime? activeStarted = _state.GetUtcDate("ActiveStartedUtc");
                string activeBootId = _state.GetString("ActiveBootId", "");
                bool interruptedByShutdown = string.Equals(runState, "Interrupted", StringComparison.OrdinalIgnoreCase);
                bool bootChanged = (!string.IsNullOrEmpty(activeBootId) && !string.Equals(activeBootId, _inspector.CurrentBootId, StringComparison.Ordinal))
                                   || (activeStarted.HasValue && _inspector.BootTimeUtc > activeStarted.Value.AddMinutes(1));

                bool restarted = interruptedByShutdown || bootChanged;
                int attempts = _state.GetInt("ResumeAttempts", 0);

                if (restarted && attempts < EngineDefaults.MaxResumeAttempts)
                {
                    if (!IsBootGraceElapsed(out TimeSpan remaining))
                    {
                        _log.Write("Resilience", $"Resume waits for the post-boot delay ({FormatUtils.FormatDuration(remaining)} left).", WarLogSeverity.Verbose);
                        return null;
                    }

                    AgentOperationMode savedMode = (AgentOperationMode)Math.Max(1, Math.Min(4, _state.GetInt("ActiveMode", (int)policy.Agent.OperationMode)));
                    return new PendingCyclePlan
                    {
                        Reason = "Resume",
                        EffectiveMode = savedMode,
                        ScheduledOccurrenceUtc = _state.GetUtcDate("ActiveOccurrenceUtc"),
                        IsResume = true,
                        BypassSafeguards = _state.GetInt("ActiveBypassSafeguards", 0) == 1,
                        ResumeAttemptNumber = attempts + 1
                    };
                }

                string why = restarted
                    ? $"was interrupted by restarts {EngineDefaults.MaxResumeAttempts} times"
                    : "ended unexpectedly without a system restart";

                _log.Write("Resilience", $"The previous cycle {why}. Marking it as failed to avoid a loop.", WarLogSeverity.Error);
                _log.WriteEvent(1002, $"WinAutoRepair: the previous maintenance cycle {why}.", EventLogEntryType.Error);

                _state.SetString("LastRunResult", restarted ? "Interrupted" : "Failed");
                _state.SetString("LastRunSummary", $"Maintenance {why}.");
                _state.SetUtcDate("LastRunEndUtc", utcNow);
                _state.AdvanceCoveredOccurrence(_state.GetUtcDate("ActiveOccurrenceUtc"));
                _state.ClearActiveCheckpoint();
                _state.SetInt("ResumeAttempts", 0);
                _state.SetString("RunState", "Idle");
                return null;
            }

            // 2) Repair deferred by a pending restart: run it as soon as the device has restarted
            DateTime? deferredSince = _state.GetUtcDate("DeferredRepairSinceUtc");
            if (deferredSince.HasValue && _inspector.BootTimeUtc > deferredSince.Value)
            {
                if (!IsBootGraceElapsed(out _))
                    return null;

                return new PendingCyclePlan
                {
                    Reason = "DeferredReboot",
                    EffectiveMode = AgentOperationMode.RepairOnly,
                    ScheduledOccurrenceUtc = _state.GetUtcDate("DeferredOccurrenceUtc")
                };
            }

            // 3) On-demand run token (works even when scheduled maintenance is not enabled)
            if (policy.OnDemand.Enabled && !string.IsNullOrWhiteSpace(policy.OnDemand.RunToken))
            {
                string lastToken = _state.GetString("LastProcessedToken", "");
                if (!string.Equals(policy.OnDemand.RunToken, lastToken, StringComparison.Ordinal))
                {
                    return new PendingCyclePlan
                    {
                        Reason = "OnDemand",
                        EffectiveMode = policy.OnDemand.Scope,
                        OnDemandToken = policy.OnDemand.RunToken,
                        BypassSafeguards = policy.OnDemand.BypassSafeguards
                    };
                }
            }

            // 4) Local trigger (WinAutoRepair.exe trigger, Intune remediation)
            if (_state.GetInt("PendingServiceTrigger", 0) == 1)
            {
                return new PendingCyclePlan
                {
                    Reason = "ServiceTrigger",
                    EffectiveMode = policy.Agent.OperationMode
                };
            }

            // 5) Schedule and catch-up of occurrences missed while the device was off
            if (!policy.Agent.Enabled)
                return null;

            DateTime? lastOccLocal = ScheduleCalculator.GetLastOccurrence(policy.Schedule, localNow);
            if (!lastOccLocal.HasValue)
                return null;

            DateTime lastOccUtc = lastOccLocal.Value.ToUniversalTime();
            DateTime? coveredUtc = _state.GetUtcDate("LastCoveredOccurrenceUtc");
            if (coveredUtc.HasValue && coveredUtc.Value >= lastOccUtc)
                return null;

            int jitterMin = ScheduleCalculator.GetDeterministicJitterMinutes(_inspector.MachineName, lastOccLocal.Value, policy.Schedule.EffectiveJitterMinutes);
            DateTime dueLocal = lastOccLocal.Value.AddMinutes(jitterMin);
            if (localNow < dueLocal)
                return null;

            bool isOnTime = (localNow - dueLocal).TotalMinutes <= EngineDefaults.OnTimeToleranceMinutes;
            if (!isOnTime)
            {
                if (!policy.Schedule.CatchUpIfMissed)
                {
                    _log.Write("Schedule", $"Occurrence {lastOccLocal.Value:yyyy-MM-dd HH:mm} was missed and catch-up is off. Waiting for the next one.", WarLogSeverity.Warning);
                    _state.AdvanceCoveredOccurrence(lastOccUtc);
                    return null;
                }

                if ((localNow - lastOccLocal.Value).TotalDays > EngineDefaults.CatchUpMaxAgeDays)
                {
                    _log.Write("Schedule", $"Occurrence {lastOccLocal.Value:yyyy-MM-dd HH:mm} is older than {EngineDefaults.CatchUpMaxAgeDays} days. Skipped.", WarLogSeverity.Warning);
                    _state.AdvanceCoveredOccurrence(lastOccUtc);
                    return null;
                }

                if (!IsBootGraceElapsed(out TimeSpan waitLeft))
                {
                    _log.Write("Schedule", $"Catch-up of {lastOccLocal.Value:yyyy-MM-dd HH:mm} waits for the post-boot delay ({FormatUtils.FormatDuration(waitLeft)} left).", WarLogSeverity.Verbose);
                    return null;
                }
            }

            return new PendingCyclePlan
            {
                Reason = isOnTime ? "Scheduled" : "CatchUp",
                EffectiveMode = policy.Agent.OperationMode,
                ScheduledOccurrenceUtc = lastOccUtc
            };
        }

        public int ExecuteCycle(EffectivePolicy policy, PendingCyclePlan plan, CancellationToken serviceShutdownCt)
        {
            Mutex globalMutex = null;
            if (_useGlobalMutex)
            {
                bool acquired = false;
                globalMutex = ExecutionLock.CreateOrOpen(_log);
                if (globalMutex == null)
                {
                    acquired = true; // no usable lock: run without it
                }
                else
                {
                    try { acquired = globalMutex.WaitOne(0); }
                    catch (AbandonedMutexException) { acquired = true; }
                }

                if (!acquired)
                {
                    globalMutex?.Dispose();
                    _log.Write("Engine", "A maintenance cycle is already running on this device.", WarLogSeverity.Warning);
                    return 0;
                }
            }

            try
            {
                return ExecuteCycleCore(policy, plan, serviceShutdownCt);
            }
            finally
            {
                if (globalMutex != null)
                {
                    try { globalMutex.ReleaseMutex(); } catch { }
                    globalMutex.Dispose();
                }
            }
        }

        private int ExecuteCycleCore(EffectivePolicy policy, PendingCyclePlan plan, CancellationToken serviceShutdownCt)
        {
            if (!plan.BypassSafeguards)
            {
                PowerSnapshot power = _inspector.GetPowerStatus();
                string powerBlock = PowerGate.Evaluate(policy.Safeguards, power);
                if (powerBlock != null)
                {
                    RecordDeferral(powerBlock, logWarning: true, detail: $"battery at {power.BatteryPercent}%");
                    return 0;
                }
            }

            DateTime startUtc = _inspector.UtcNow;
            var cycleSw = Stopwatch.StartNew();

            if (!plan.IsResume)
            {
                _state.ClearActiveCheckpoint();
                _state.SetInt("ResumeAttempts", 0);
            }
            else
            {
                _state.SetInt("ResumeAttempts", plan.ResumeAttemptNumber);
            }

            _state.SetString("RunState", "Running");
            _state.SetUtcDate("ActiveStartedUtc", startUtc);
            _state.SetString("ActiveBootId", _inspector.CurrentBootId);
            _state.SetString("ActiveReason", plan.Reason);
            _state.SetInt("ActiveMode", (int)plan.EffectiveMode);
            _state.SetInt("ActiveBypassSafeguards", plan.BypassSafeguards ? 1 : 0); // an interrupted forced run resumes forced
            if (plan.ScheduledOccurrenceUtc.HasValue)
                _state.SetUtcDate("ActiveOccurrenceUtc", plan.ScheduledOccurrenceUtc.Value);

            if (!string.IsNullOrEmpty(plan.OnDemandToken))
                _state.SetString("LastProcessedToken", plan.OnDemandToken);
            if (plan.Reason == "ServiceTrigger")
                _state.DeleteValue("PendingServiceTrigger");
            if (plan.Reason == "DeferredReboot")
            {
                _state.DeleteValue("DeferredRepairSinceUtc");
                _state.DeleteValue("DeferredOccurrenceUtc");
            }
            _state.DeleteValue("LastDeferredReason");

            HashSet<string> completed = plan.IsResume
                ? _state.GetCompletedSteps()
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string resumeTag = plan.IsResume ? $" | resume attempt {plan.ResumeAttemptNumber}/{EngineDefaults.MaxResumeAttempts}" : "";
            _log.Write("Engine", $"==== WinAutoRepair {WarConstants.Version} maintenance started | reason: {plan.Reason} | mode: {plan.EffectiveMode}{resumeTag} ====");
            if (plan.ScheduledOccurrenceUtc.HasValue)
                _log.Write("Engine", $"Scheduled occurrence: {plan.ScheduledOccurrenceUtc.Value.ToLocalTime():yyyy-MM-dd HH:mm}");
            _log.WriteEvent(1010, $"WinAutoRepair {WarConstants.Version}: maintenance started (reason: {plan.Reason}, mode: {plan.EffectiveMode}).");

            var steps = new List<StepExecutionResult>();
            IReadOnlyList<string> pendingRebootBefore = _inspector.GetPendingRebootReasons();

            using (var timeoutCts = new CancellationTokenSource(TimeSpan.FromMinutes(EngineDefaults.MaxCycleMinutes)))
            using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(serviceShutdownCt, timeoutCts.Token))
            {
                CancellationToken ct = linkedCts.Token;
                bool audit = plan.EffectiveMode == AgentOperationMode.AuditOnly;
                bool doCleanup = plan.EffectiveMode == AgentOperationMode.Full || plan.EffectiveMode == AgentOperationMode.CleanupOnly || audit;
                bool doRepair = plan.EffectiveMode != AgentOperationMode.CleanupOnly;
                bool anyCleanup = policy.Cleanup.EnabledGroups().Count > 0;

                // ---- 1. Disk cleanup (first, so DISM has room to work)
                if (doCleanup && anyCleanup && !ct.IsCancellationRequested)
                {
                    if (audit)
                    {
                        StepExecutionResult estimate = _tools.RunFileCleanup(policy, dryRun: true, ct);
                        if (estimate != null)
                        {
                            estimate.StepId = "FileCleanup_Estimate"; // its size is what cleanup WOULD free
                            steps.Add(estimate);
                        }
                    }
                    else
                    {
                        Checkpointed("FileCleanup", completed, steps, () => _tools.RunFileCleanup(policy, dryRun: false, ct));
                        if (!ct.IsCancellationRequested)
                            Checkpointed("Cleanmgr", completed, steps, () => _tools.RunCleanmgr(policy, ct));
                    }
                }

                // ---- 2. Repair (DISM, then SFC)
                if (doRepair && !ct.IsCancellationRequested)
                    RunRepair(policy, plan, audit, pendingRebootBefore, startUtc, completed, steps, ct);

                // ---- 3. Component store cleanup (after the repair, never with a restart pending)
                bool sxsWanted = policy.Cleanup.WindowsUpdateFiles || policy.Cleanup.ResetBase;
                if (!audit && doCleanup && sxsWanted && !ct.IsCancellationRequested)
                {
                    DateTime? lastSxS = _state.GetUtcDate("LastWinSxSCleanupUtc");
                    bool due = !lastSxS.HasValue || (_inspector.UtcNow - lastSxS.Value).TotalDays >= EngineDefaults.ComponentCleanupMinIntervalDays;
                    if (!due)
                    {
                        _log.Write("DISM", $"Component store cleanup ran less than {EngineDefaults.ComponentCleanupMinIntervalDays} days ago; skipped.", WarLogSeverity.Verbose);
                    }
                    else if (_inspector.GetPendingRebootReasons().Count > 0)
                    {
                        _log.Write("DISM", "Component store cleanup skipped: a restart is pending.", WarLogSeverity.Verbose);
                    }
                    else
                    {
                        StepExecutionResult sxs = Checkpointed("ComponentCleanup", completed, steps, () => _tools.RunDism(policy, "StartComponentCleanup", ct));
                        if (sxs != null && sxs.Status != "Failed" && sxs.Status != "Interrupted")
                            _state.SetUtcDate("LastWinSxSCleanupUtc", _inspector.UtcNow);
                    }
                }

                if (serviceShutdownCt.IsCancellationRequested && plan.FromConsole)
                {
                    string stepName = _state.GetString("CurrentStep", "cycle");
                    _state.SetString("LastRunResult", "Cancelled");
                    _state.SetString("LastRunSummary", $"Cancelled from the console during '{stepName}'.");
                    _state.SetUtcDate("LastRunEndUtc", _inspector.UtcNow);
                    _state.ClearActiveCheckpoint();
                    _state.SetInt("ResumeAttempts", 0);
                    _state.SetString("RunState", "Idle");
                    _log.Write("Engine", $"Cycle cancelled from the console during '{stepName}'. It will not be resumed.", WarLogSeverity.Warning);
                    return 1223; // ERROR_CANCELLED
                }

                if (serviceShutdownCt.IsCancellationRequested)
                {
                    string currentStep = _state.GetString("CurrentStep", "cycle");
                    _state.SetString("RunState", "Interrupted");
                    string msg = $"Shutdown or restart during '{currentStep}'. Checkpoint saved ({_state.GetCompletedSteps().Count} step(s) done); the cycle resumes after the next boot.";
                    _log.Write("Resilience", msg, WarLogSeverity.Warning);
                    _log.WriteEvent(1011, "WinAutoRepair: " + msg, EventLogEntryType.Warning);
                    return 0;
                }

                if (timeoutCts.IsCancellationRequested)
                {
                    steps.Add(new StepExecutionResult
                    {
                        StepId = "CycleTimeout",
                        DisplayName = "Cycle time limit",
                        Status = "Failed",
                        Detail = $"The cycle reached its {EngineDefaults.MaxCycleMinutes}-minute limit."
                    });
                }
            }

            cycleSw.Stop();
            TimeSpan totalDuration = cycleSw.Elapsed;
            DateTime endUtc = _inspector.UtcNow;

            if (steps.Count == 0)
                _log.Write("Engine", "Nothing to do for this mode and policy.", WarLogSeverity.Warning);

            string overall = steps.Any(s => s.Status == "Failed")
                ? "Failed"
                : steps.Any(s => s.Status == "Warning" || s.Status == "Deferred")
                    ? "Warning"
                    : "Success";

            long totalFreed = steps.Where(s => s.StepId != "FileCleanup_Estimate").Sum(s => s.FreedBytes);
            string summary = BuildSummaryLine(steps);

            IReadOnlyList<string> pendingRebootAfter = _inspector.GetPendingRebootReasons();
            bool deferredRepair = steps.Any(s => s.StepId == "RepairDeferred");
            bool rebootRequired = steps.Any(s => s.RebootRequired) ||
                                  (!deferredRepair && pendingRebootAfter.Contains("CBS") && !pendingRebootBefore.Contains("CBS"));

            _state.SetUtcDate("LastRunStartUtc", startUtc);
            _state.SetString("LastRunResult", overall);
            _state.SetString("LastRunReason", plan.Reason);
            _state.SetString("LastRunSummary", summary);
            _state.SetLong("LastRunFreedBytes", totalFreed);
            _state.SetInt("LastRunRebootRequired", rebootRequired ? 1 : 0);
            if (overall != "Failed")
                _state.SetUtcDate("LastSuccessUtc", endUtc);

            _state.AdvanceCoveredOccurrence(plan.ScheduledOccurrenceUtc);
            _state.ClearActiveCheckpoint();
            _state.SetInt("ResumeAttempts", 0);

            WarLogSeverity endSev = overall == "Failed" ? WarLogSeverity.Error : overall == "Warning" ? WarLogSeverity.Warning : WarLogSeverity.Info;
            _log.Write("Engine", "Summary: " + summary, endSev);
            if (totalFreed > 0)
                _log.Write("Engine", $"Total space freed: {FormatUtils.FormatBytes(totalFreed)}");
            _log.Write("Engine", $"==== Maintenance finished: {overall} | duration {FormatUtils.FormatDuration(totalDuration)}{(rebootRequired ? " | restart required" : "")} ====", endSev);

            int evId = overall == "Failed" ? 1002 : overall == "Warning" ? 1001 : 1000;
            EventLogEntryType evType = overall == "Failed" ? EventLogEntryType.Error : overall == "Warning" ? EventLogEntryType.Warning : EventLogEntryType.Information;
            string stepDetails = string.Join(Environment.NewLine, steps.Select(s => $"- {s.DisplayName}: {s.Status}. {s.Detail}"));
            _log.WriteEvent(
                evId,
                $"WinAutoRepair {WarConstants.Version}: maintenance finished - {overall} (reason: {plan.Reason}, duration: {FormatUtils.FormatDuration(totalDuration)}).{Environment.NewLine}{stepDetails}{Environment.NewLine}Space freed: {FormatUtils.FormatBytes(totalFreed)}{Environment.NewLine}Log: {_log.MainLogPath}",
                evType);
            if (rebootRequired)
                _log.WriteEvent(1004, "WinAutoRepair: a restart is required to finish the repair. The agent never restarts the device; use your Intune restart policy or ask the user.", EventLogEntryType.Warning);

            ExportSummaryJson(policy, plan, steps, startUtc, endUtc, totalDuration, overall, summary, totalFreed, rebootRequired);

            // Completion flag written last, after files and events
            _state.SetUtcDate("LastRunEndUtc", endUtc);
            _state.SetString("RunState", "Idle");

            return overall == "Failed" ? 1 : 0;
        }

        private void RunRepair(
            EffectivePolicy policy,
            PendingCyclePlan plan,
            bool audit,
            IReadOnlyList<string> pendingRebootBefore,
            DateTime startUtc,
            HashSet<string> completed,
            List<StepExecutionResult> steps,
            CancellationToken ct)
        {
            if (audit)
            {
                Checkpointed("DISM_ScanHealth", completed, steps, () => _tools.RunDism(policy, "ScanHealth", ct));
                if (!ct.IsCancellationRequested)
                    Checkpointed("SFC_VerifyOnly", completed, steps, () => _tools.RunSfc(verifyOnly: true, ct));
                return;
            }

            // SFC and DISM cannot finish a repair while servicing waits for a restart: run right after the next boot.
            if (!plan.BypassSafeguards && plan.Reason != "DeferredReboot" && pendingRebootBefore.Count > 0)
            {
                string reasons = string.Join(", ", pendingRebootBefore);
                _log.Write("Engine", $"A restart is pending ({reasons}). DISM and SFC will run automatically after the next boot.", WarLogSeverity.Warning);
                _state.SetUtcDate("DeferredRepairSinceUtc", _inspector.UtcNow);
                _state.SetUtcDate("DeferredOccurrenceUtc", plan.ScheduledOccurrenceUtc ?? startUtc);
                steps.Add(new StepExecutionResult
                {
                    StepId = "RepairDeferred",
                    DisplayName = "System repair (DISM/SFC)",
                    Status = "Deferred",
                    Detail = $"Deferred until after the pending restart ({reasons})."
                });
                return;
            }

            long freeBytes = _inspector.GetSystemDriveFreeBytes();
            long minBytes = EngineDefaults.MinFreeSpaceForRepairMB * 1024L * 1024L;
            if (!plan.BypassSafeguards && freeBytes > 0 && freeBytes < minBytes)
            {
                string msg = $"Not enough free space on the system drive for a repair ({FormatUtils.FormatBytes(freeBytes)} free; {EngineDefaults.MinFreeSpaceForRepairMB} MB needed).";
                _log.Write("Engine", msg, WarLogSeverity.Error);
                steps.Add(new StepExecutionResult { StepId = "DiskSpaceCheck", DisplayName = "Free space check", Status = "Failed", Detail = msg });
                return;
            }

            // DISM first: SFC repairs from the component store, so the store must be healthy.
            bool hasLocalSource = !string.IsNullOrWhiteSpace(policy.Repair.RepairSource);
            bool metered = !plan.BypassSafeguards && !hasLocalSource && policy.Safeguards.SkipDismOnMeteredNetwork && _inspector.IsMeteredNetwork();

            if (metered)
            {
                _log.Write("DISM", "Metered network: running DISM /ScanHealth only (no repair download).", WarLogSeverity.Warning);
                StepExecutionResult scan = Checkpointed("DISM_ScanHealth", completed, steps, () => _tools.RunDism(policy, "ScanHealth", ct));
                if (scan != null && scan.HealthCode == "Repairable")
                {
                    scan.Status = "Warning";
                    scan.Detail += " The repair download waits for a non-metered network.";
                }
            }
            else
            {
                Checkpointed("DISM_RestoreHealth", completed, steps, () => _tools.RunDism(policy, "RestoreHealth", ct));
            }

            if (ct.IsCancellationRequested) return;
            StepExecutionResult sfc1 = Checkpointed("SFC_Pass1", completed, steps, () => _tools.RunSfc(verifyOnly: false, ct));

            // Microsoft guidance: when SFC repaired files or could not repair everything, a second pass (with the store now
            // repaired) completes the work.
            if (!ct.IsCancellationRequested && sfc1 != null && (sfc1.HealthCode == "Unrepaired" || sfc1.HealthCode == "Repaired"))
            {
                _log.Write("SFC", $"First pass result: {sfc1.HealthCode}. Running a verification pass.");
                StepExecutionResult sfc2 = Checkpointed("SFC_Pass2", completed, steps, () => _tools.RunSfc(verifyOnly: false, ct, appendLog: true));
                if (sfc1.HealthCode == "Unrepaired" && sfc2 != null && (sfc2.HealthCode == "NoViolations" || sfc2.HealthCode == "Repaired"))
                {
                    sfc1.Status = "Warning";
                    sfc1.Detail += " Fixed by the second pass.";
                }
                if (sfc2 != null) sfc2.DisplayName = "SFC /scannow (pass 2)";
            }
        }

        private StepExecutionResult Checkpointed(string stepId, HashSet<string> completed, List<StepExecutionResult> results, Func<StepExecutionResult> action)
        {
            if (completed.Contains(stepId))
            {
                _log.Write("Checkpoint", $"Step '{stepId}' finished before the interruption; not repeated.");
                var cached = new StepExecutionResult
                {
                    StepId = stepId,
                    DisplayName = stepId + " (checkpoint)",
                    Status = "Success",
                    Detail = "Completed before the restart."
                };
                results.Add(cached);
                return cached;
            }

            _state.SetString("CurrentStep", stepId);
            StepExecutionResult step = action();
            if (step != null)
            {
                step.StepId = stepId;
                results.Add(step);
                if (step.Status != "Interrupted" && step.Status != "Failed")
                    _state.AddCompletedStep(stepId);
            }
            return step;
        }

        private bool IsBootGraceElapsed(out TimeSpan remaining)
        {
            DateTime anchor = _inspector.BootTimeUtc > _lastWakeUtc ? _inspector.BootTimeUtc : _lastWakeUtc;
            DateTime readyAt = anchor.AddMinutes(EngineDefaults.BootDelayMinutes);
            remaining = readyAt - _inspector.UtcNow;
            return remaining <= TimeSpan.Zero;
        }

        private void RecordDeferral(string reason, bool logWarning, string detail = null)
        {
            string prev = _state.GetString("LastDeferredReason", "");
            _state.SetString("LastDeferredReason", $"{_inspector.LocalNow:yyyy-MM-dd HH:mm} - {reason}");

            // Same reason as last time: do not repeat it in the log every 30 s
            if (!prev.EndsWith(reason, StringComparison.Ordinal))
            {
                string extra = string.IsNullOrEmpty(detail) ? "" : $" ({detail})";
                _log.Write("Safeguards", $"Maintenance deferred: {reason}{extra}. It starts automatically when the condition clears.", logWarning ? WarLogSeverity.Warning : WarLogSeverity.Info);
                if (logWarning)
                    _log.WriteEvent(1003, $"WinAutoRepair: maintenance deferred - {reason}.", EventLogEntryType.Warning);
            }
        }

        private static string BuildSummaryLine(IReadOnlyList<StepExecutionResult> steps)
        {
            if (steps == null || steps.Count == 0)
                return "No steps ran";

            var parts = new List<string>(steps.Count);
            foreach (StepExecutionResult s in steps)
            {
                string val = s.Status;
                if (!string.IsNullOrEmpty(s.HealthCode))
                    val = s.Status == "Success" || s.Status == "Warning" ? $"{s.Status}/{s.HealthCode}" : s.HealthCode;
                else if (s.FreedBytes > 0 || (s.StepId ?? "").StartsWith("FileCleanup", StringComparison.Ordinal) || s.StepId == "Cleanmgr" || s.StepId == "ComponentCleanup")
                    val = s.Status == "Skipped" ? "Skipped" : $"{s.Status} ({FormatUtils.FormatBytes(s.FreedBytes)})";
                parts.Add($"{s.DisplayName}={val}");
            }
            return string.Join(" | ", parts);
        }

        private void ExportSummaryJson(
            EffectivePolicy policy,
            PendingCyclePlan plan,
            IReadOnlyList<StepExecutionResult> steps,
            DateTime startUtc,
            DateTime endUtc,
            TimeSpan duration,
            string overall,
            string summary,
            long freedBytes,
            bool rebootRequired)
        {
            try
            {
                Directory.CreateDirectory(_log.LogDirectory);
                var stepList = steps.Select(s => new Dictionary<string, object>
                {
                    ["stepId"] = s.StepId,
                    ["name"] = s.DisplayName,
                    ["status"] = s.Status,
                    ["exitCode"] = s.ExitCode,
                    ["healthCode"] = s.HealthCode ?? "",
                    ["freedBytes"] = s.FreedBytes,
                    ["freedFormatted"] = FormatUtils.FormatBytes(s.FreedBytes),
                    ["rebootRequired"] = s.RebootRequired,
                    ["durationSec"] = (int)Math.Round(s.Duration.TotalSeconds),
                    ["detail"] = s.Detail ?? ""
                }).ToList();

                var payload = new Dictionary<string, object>
                {
                    ["schemaVersion"] = "1.0",
                    ["generatedUtc"] = FormatUtils.ToIsoUtc(endUtc),
                    ["computerName"] = _inspector.MachineName,
                    ["osVersion"] = _inspector.OsVersion,
                    ["agentVersion"] = WarConstants.Version,
                    ["lastRun"] = new Dictionary<string, object>
                    {
                        ["startedUtc"] = FormatUtils.ToIsoUtc(startUtc),
                        ["endedUtc"] = FormatUtils.ToIsoUtc(endUtc),
                        ["durationSec"] = (int)Math.Round(duration.TotalSeconds),
                        ["durationFormatted"] = FormatUtils.FormatDuration(duration),
                        ["reason"] = plan.Reason,
                        ["operationMode"] = plan.EffectiveMode.ToString(),
                        ["result"] = overall,
                        ["summary"] = summary,
                        ["freedBytes"] = freedBytes,
                        ["freedFormatted"] = FormatUtils.FormatBytes(freedBytes),
                        ["rebootRequired"] = rebootRequired,
                        ["steps"] = stepList
                    },
                    ["status"] = BuildSummaryStatus(policy, endUtc)
                };

                string json = SimpleJson.Serialize(payload, indented: true);
                string target = Path.Combine(_log.LogDirectory, WarConstants.SummaryJsonFileName);
                string tmp = target + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(target)) File.Delete(target);
                File.Move(tmp, target);
            }
            catch (Exception ex)
            {
                _log.Write("Engine", $"Could not write {WarConstants.SummaryJsonFileName}: {ex.Message}", WarLogSeverity.Verbose);
            }
        }

        private AgentStatusReport BuildSummaryStatus(EffectivePolicy policy, DateTime endUtc)
        {
            AgentStatusReport report = BuildStatusReport(policy, forceIdleState: true, overrideLastEndUtc: endUtc);
            try { StatusExtension?.Invoke(report, policy); }
            catch (Exception ex) { _log.Write("Engine", $"Self-update status not added to the summary: {ex.Message}", WarLogSeverity.Warning); }
            return report;
        }

        public AgentStatusReport BuildStatusReport(EffectivePolicy policy, bool forceIdleState = false, DateTime? overrideLastEndUtc = null)
        {
            string fmtLocal(DateTime? utc) => utc.HasValue ? utc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "-";

            DateTime? nextLocal = policy.Agent.Enabled
                ? ScheduleCalculator.GetNextOccurrence(policy.Schedule, _inspector.LocalNow)
                : null;
            // Real time on this device (with its deterministic jitter), not only the nominal time
            if (nextLocal.HasValue)
                nextLocal = nextLocal.Value.AddMinutes(ScheduleCalculator.GetDeterministicJitterMinutes(_inspector.MachineName, nextLocal.Value, policy.Schedule.EffectiveJitterMinutes));

            long freed = _state.GetLong("LastRunFreedBytes", 0);
            DateTime? endUtc = overrideLastEndUtc ?? _state.GetUtcDate("LastRunEndUtc");

            return new AgentStatusReport
            {
                Version = WarConstants.Version,
                ServiceName = WarConstants.ServiceName,
                ServiceStatus = QueryWindowsServiceStatus(),
                AgentEnabled = policy.Agent.Enabled,
                OperationMode = policy.Agent.OperationMode.ToString(),
                Schedule = ScheduleCalculator.DescribeSchedule(policy.Schedule),
                NextScheduledRun = nextLocal.HasValue ? nextLocal.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "-",
                RunState = forceIdleState ? "Idle" : _state.GetString("RunState", "Idle"),
                CurrentStep = forceIdleState ? "-" : _state.GetString("CurrentStep", "-"),
                LastRunStart = fmtLocal(_state.GetUtcDate("LastRunStartUtc")),
                LastRunEnd = fmtLocal(endUtc),
                LastRunReason = _state.GetString("LastRunReason", "-"),
                LastRunResult = _state.GetString("LastRunResult", "NeverRun"),
                LastRunSummary = _state.GetString("LastRunSummary", "-"),
                LastRunFreedBytes = freed,
                LastRunFreedFormatted = FormatUtils.FormatBytes(freed),
                LastRunRebootRequired = _state.GetInt("LastRunRebootRequired", 0) != 0,
                LastSuccess = fmtLocal(_state.GetUtcDate("LastSuccessUtc")),
                LastCoveredOccurrence = fmtLocal(_state.GetUtcDate("LastCoveredOccurrenceUtc")),
                LastPolicySync = fmtLocal(_state.GetUtcDate("LastPolicySyncUtc")),
                LastDeferredReason = _state.GetString("LastDeferredReason", "-"),
                PendingSystemReboot = string.Join(", ", _inspector.GetPendingRebootReasons()),
                UninstallProtection = policy.UninstallProtection.IsActive,
                LogDirectory = _log.LogDirectory,
                MainLogFile = _log.MainLogPath,
                SummaryJsonFile = Path.Combine(_log.LogDirectory, WarConstants.SummaryJsonFileName)
            };
        }

        public static string QueryWindowsServiceStatus()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return "NotApplicable";
            try
            {
                using (var sc = new ServiceController(WarConstants.ServiceName))
                    return sc.Status.ToString();
            }
            catch
            {
                return "NotInstalled";
            }
        }
    }
}
