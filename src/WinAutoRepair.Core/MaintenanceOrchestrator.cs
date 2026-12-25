using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Threading;

namespace WinAutoRepair.Core
{
    public sealed class PendingCyclePlan
    {
        internal const string LowDiskSpace = "LowDiskSpace";

        public string Reason { get; set; } // Scheduled, CatchUp, Resume, OnDemand, DeferredReboot, Manual, ServiceTrigger, LowDiskSpace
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
        public string SystemDriveFree { get; set; }
        public string LowDiskSpaceCleanup { get; set; }
        public string LastCleanup { get; set; }
        /// <summary>Null when the caller may not read that policy.</summary>
        public bool? UninstallProtection { get; set; }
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
        private readonly OccurrenceCoverage _coverage;

        private long _lastWakeTicks; // uptime of the last wake-up; 0 = none since the restart
        private bool _inBootGrace;    // the last evaluation found something that waits for the delay after a boot or wake-up
        private TimeSpan? _lastInUse; // uptime when somebody was last seen using the device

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
            _coverage = new OccurrenceCoverage(state, inspector, "LastCoveredOccurrenceUtc", "LastCoveredOccurrenceOffsetMinutes");
        }

        /// <summary>Adds the self-update fields to the status block of WinAutoRepair-Summary.json.</summary>
        public Action<AgentStatusReport, EffectivePolicy> StatusExtension { get; set; }

        /// <summary>Starts keeping the device awake; the result ends it.</summary>
        public Func<IDisposable> KeepAwake { get; set; }

        public void NotifySystemWakeOrResume()
        {
            Volatile.Write(ref _lastWakeTicks, _inspector.Uptime.Ticks);
            _log.Write("Service", "Power event (resume from sleep, hibernation or Fast Startup).", WarLogSeverity.Verbose);
        }

        /// <summary>Records the policy in use and returns the cycle that is due, or null.</summary>
        public PendingCyclePlan SyncPolicyAndEvaluate(EffectivePolicy policy)
        {
            if (policy.UserActivity.Enabled && _inspector.IsUserActive()) _lastInUse = _inspector.Uptime;

            _inBootGrace = false;
            PendingCyclePlan plan = Evaluate(policy);
            if (plan == null)
            {
                _state.DeleteValue("LastDeferredReason"); // nothing is waiting any more
                if (!_inBootGrace) _state.DeleteValue("UserWaitSinceUtc");
            }
            return plan;
        }

        private PendingCyclePlan Evaluate(EffectivePolicy policy)
        {
            DateTime utcNow = _inspector.UtcNow;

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
                _coverage.StartFromNow(policy.Schedule);
                _state.SetString("ScheduleFingerprint", schedFp);
                if (justEnabled)
                    _log.Write("Policy", $"Maintenance enabled. The first run is the next occurrence: {ScheduleCalculator.DescribeSchedule(policy.Schedule)}.");
                else if (!string.IsNullOrEmpty(prevSchedFp))
                    _log.Write("Policy", $"Schedule changed: {ScheduleCalculator.DescribeSchedule(policy.Schedule)}.");
            }

            DateTime? wrongDate = _coverage.RecoverFromWrongClock(policy.Schedule);
            if (wrongDate.HasValue)
                _log.Write("Schedule", $"The device clock was ahead when the last run was recorded ({_inspector.ToLocal(wrongDate.Value):yyyy-MM-dd}). The schedule goes on from the current clock.", WarLogSeverity.Warning);

            if (policyChanged)
            {
                _state.SetString("PolicyFingerprint", polFp);
                string token = policy.OnDemand.Enabled && policy.OnDemand.RunToken.Length > 0 ? $", run token {policy.OnDemand.RunToken}" : "";
                _log.Write("Policy", $"Policy applied (maintenance {(policy.Agent.Enabled ? "enabled" : "standby")}, mode {policy.Agent.OperationMode}, " +
                                     $"schedule {ScheduleCalculator.DescribeSchedule(policy.Schedule)}, cleanup [{string.Join(", ", policy.Cleanup.EnabledGroups())}], " +
                                     $"wait for the user {(policy.UserActivity.Enabled ? "on" : "off")}, low disk space cleanup {(policy.LowDiskSpace.Enabled ? "on" : "off")}, " +
                                     $"self-update {(policy.SelfUpdate.Enabled ? "on" : "off")}, uninstall protection {(policy.UninstallProtection.IsActive ? "on" : "off")}{token}).");
                foreach (string warning in policy.Warnings)
                    _log.Write("Policy", warning, WarLogSeverity.Warning);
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
                bool restarted = string.Equals(runState, "Interrupted", StringComparison.OrdinalIgnoreCase) ||
                                 RestartedSince(_state.GetString("ActiveBootId", ""), _state.GetUtcDate("ActiveStartedUtc"));
                int attempts = _state.GetInt("ResumeAttempts", 0);

                if (_state.GetString("ActiveReason", "") == PendingCyclePlan.LowDiskSpace)
                {
                    ForgetLowDiskSpaceCleanup(restarted);
                    return null;
                }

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

                RecordLostRun(restarted ? "Interrupted" : "Failed", $"Maintenance {why}.");
                _state.SetUtcDate("LastRunEndUtc", utcNow);
                _coverage.Advance(_state.GetUtcDate("ActiveOccurrenceUtc"));
                CycleCheckpoint.Clear(_state);
                _state.SetInt("ResumeAttempts", 0);
                _state.SetString("RunState", "Idle");
                return null;
            }

            // 2) Repair deferred by a pending restart: run it as soon as the device has restarted
            DateTime? deferredSince = _state.GetUtcDate("DeferredRepairSinceUtc");
            if (deferredSince.HasValue && RestartedSince(_state.GetString("DeferredRepairBootId", ""), deferredSince))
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
            if (HasNewRunToken(policy.OnDemand))
            {
                return new PendingCyclePlan
                {
                    Reason = "OnDemand",
                    EffectiveMode = policy.OnDemand.Scope,
                    OnDemandToken = policy.OnDemand.RunToken,
                    BypassSafeguards = policy.OnDemand.BypassSafeguards
                };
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

            // 5) Schedule and catch-up, 6) a system drive without space
            return EvaluateSchedule(policy) ?? EvaluateLowDiskSpace(policy);
        }

        private bool HasNewRunToken(OnDemandPolicy onDemand) =>
            onDemand.Enabled && !string.IsNullOrWhiteSpace(onDemand.RunToken) &&
            !string.Equals(onDemand.RunToken, _state.GetString("LastProcessedToken", ""), StringComparison.Ordinal);

        /// <summary>The occurrence that is due, also one that was missed while the device was off.</summary>
        private PendingCyclePlan EvaluateSchedule(EffectivePolicy policy)
        {
            if (!policy.Agent.Enabled)
                return null;

            DateTime utcNow = _inspector.UtcNow;
            PendingOccurrence occurrence = _coverage.GetPending(policy.Schedule);
            if (occurrence == null || utcNow < occurrence.DueUtc)
                return null;

            bool waitedForUser = WaitedForUser(occurrence.Utc);
            bool isOnTime = _coverage.GetLateness(occurrence).TotalMinutes <= EngineDefaults.OnTimeToleranceMinutes;
            if (!isOnTime)
            {
                if (!policy.Schedule.CatchUpIfMissed && !waitedForUser)
                {
                    _log.Write("Schedule", $"Occurrence {occurrence.Local:yyyy-MM-dd HH:mm} was missed and catch-up is off. Waiting for the next one.", WarLogSeverity.Warning);
                    _coverage.Advance(occurrence.Utc);
                    return null;
                }

                if ((utcNow - occurrence.Utc).TotalDays > EngineDefaults.CatchUpMaxAgeDays)
                {
                    _log.Write("Schedule", $"Occurrence {occurrence.Local:yyyy-MM-dd HH:mm} is older than {EngineDefaults.CatchUpMaxAgeDays} days. Skipped.", WarLogSeverity.Warning);
                    _coverage.Advance(occurrence.Utc);
                    return null;
                }

                if (!IsBootGraceElapsed(out TimeSpan waitLeft))
                {
                    _log.Write("Schedule", $"Catch-up of {occurrence.Local:yyyy-MM-dd HH:mm} waits for the post-boot delay ({FormatUtils.FormatDuration(waitLeft)} left).", WarLogSeverity.Verbose);
                    return null;
                }
            }

            return new PendingCyclePlan
            {
                Reason = isOnTime || waitedForUser ? "Scheduled" : "CatchUp",
                EffectiveMode = policy.Agent.OperationMode,
                ScheduledOccurrenceUtc = occurrence.Utc
            };
        }

        /// <summary>
        /// A cleanup between two maintenance runs. The interval counts from the last cleanup of any kind: another one right
        /// after it would find nothing.
        /// </summary>
        private PendingCyclePlan EvaluateLowDiskSpace(EffectivePolicy policy)
        {
            LowDiskSpacePolicy low = policy.LowDiskSpace;
            if (!low.Enabled || policy.Agent.OperationMode == AgentOperationMode.AuditOnly || policy.Cleanup.EnabledGroups().Count == 0)
                return null;

            long free = _inspector.GetSystemDriveFreeBytes();
            if (free < 0 || !low.IsBelowThreshold(free)) return null;

            DateTime now = _inspector.UtcNow;
            DateTime? last = _state.GetUtcDate("LastCleanupUtc");
            bool tooSoon = last.HasValue && last.Value <= now && now - last.Value < TimeSpan.FromHours(low.MinIntervalHours);
            if (tooSoon || !IsBootGraceElapsed(out _)) return null;

            return new PendingCyclePlan { Reason = PendingCyclePlan.LowDiskSpace, EffectiveMode = AgentOperationMode.CleanupOnly };
        }

        /// <summary>
        /// The agent or Windows went down during such a cleanup. It is not resumed: if the drive is still full, another one
        /// starts after the interval of the policy, so it can never bring the device down again and again.
        /// </summary>
        private void ForgetLowDiskSpaceCleanup(bool restarted)
        {
            string what = "The cleanup for low disk space " + (restarted ? "was cut by a restart." : "ended unexpectedly without a system restart.");
            _log.Write("Resilience", what, restarted ? WarLogSeverity.Warning : WarLogSeverity.Error);
            if (!restarted) _log.WriteEvent(1002, "WinAutoRepair: " + what, EventLogEntryType.Error);
            RecordLostRun(restarted ? "Interrupted" : "Failed", what);
            CycleCheckpoint.Clear(_state);
            _state.SetString("RunState", "Idle");
        }

        /// <summary>Records a run that nobody could finish: what is known about it is in the state store.</summary>
        private void RecordLostRun(string result, string summary)
        {
            DateTime now = _inspector.UtcNow;
            List<StepExecutionResult> finished = CycleCheckpoint.Load(_state);
            RecordRun(new RunRecord
            {
                StartedUtc = _state.GetUtcDate("ActiveStartedUtc") ?? now,
                EndedUtc = now,
                Reason = _state.GetString("ActiveReason", "-"),
                Mode = ((AgentOperationMode)_state.GetInt("ActiveMode", (int)AgentOperationMode.Full)).ToString(),
                Result = result,
                FreedBytes = finished.Sum(s => s.FreedBytes),
                RestartRequired = finished.Any(s => s.RebootRequired),
                Summary = summary
            });
        }

        /// <summary>Adds the run to the history and makes it the last run that "status" and the Intune scripts show.</summary>
        private void RecordRun(RunRecord run)
        {
            // A cleanup between two maintenance runs must not hide that the last repair failed
            if (run.Reason != PendingCyclePlan.LowDiskSpace)
            {
                _state.SetUtcDate("LastRunStartUtc", run.StartedUtc);
                _state.SetString("LastRunResult", run.Result);
                _state.SetString("LastRunReason", run.Reason);
                _state.SetString("LastRunSummary", run.Summary);
                _state.SetLong("LastRunFreedBytes", run.FreedBytes);
                _state.SetInt("LastRunRebootRequired", run.RestartRequired ? 1 : 0);
                if (run.Result == "Success" || run.Result == "Warning")
                    _state.SetUtcDate("LastSuccessUtc", run.EndedUtc);
            }
            RunHistory.Add(_state, run);
        }

        /// <summary>Runs a cycle. Returns 0 (also when it could not start), 1 when it failed or 1223 when it was cancelled.</summary>
        public int ExecuteCycle(EffectivePolicy policy, PendingCyclePlan plan, CancellationToken serviceShutdownCt)
        {
            TryExecuteCycle(policy, plan, serviceShutdownCt, out int exitCode);
            return exitCode;
        }

        /// <returns>False when the cycle did not start: a condition holds it back, or another process runs one.</returns>
        public bool TryExecuteCycle(EffectivePolicy policy, PendingCyclePlan plan, CancellationToken serviceShutdownCt, out int exitCode)
        {
            exitCode = 0;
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
                    // The service holds it for an instant whenever it looks whether another process runs a cycle
                    try { acquired = globalMutex.WaitOne(plan.FromConsole ? 2000 : 0); }
                    catch (AbandonedMutexException) { acquired = true; }
                }

                if (!acquired)
                {
                    globalMutex?.Dispose();
                    _log.Write("Engine", "A maintenance cycle is already running on this device.", WarLogSeverity.Warning);
                    return false;
                }
            }

            try
            {
                if (IsHeldBack(policy, plan)) return false;
                _coverage.BeginBusy();
                try
                {
                    using (policy.Safeguards.KeepAwake ? KeepAwake?.Invoke() : null)
                        exitCode = ExecuteCycleCore(policy, plan, serviceShutdownCt);
                }
                finally { _coverage.EndBusy(); }
                return true;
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

        /// <summary>The conditions of the policy for starting a cycle right now.</summary>
        private bool IsHeldBack(EffectivePolicy policy, PendingCyclePlan plan)
        {
            if (plan.BypassSafeguards) return false;
            // An urgent run waits for the interrupted or deferred one in front of it, so that one must not wait either
            if (!plan.FromConsole && policy.OnDemand.BypassSafeguards && HasNewRunToken(policy.OnDemand)) return false;
            PowerSnapshot power = _inspector.GetPowerStatus();
            string reason = PowerGate.Evaluate(policy.Safeguards, power);
            if (reason == null) return !plan.FromConsole && IsWaitingForUser(policy, plan);

            string next = plan.Reason == "Scheduled" && !policy.Schedule.CatchUpIfMissed && !WaitedForUser(plan.ScheduledOccurrenceUtc)
                ? $"It starts if the condition clears within {EngineDefaults.OnTimeToleranceMinutes} minutes of the start time (catch-up is off)."
                : "It starts automatically when the condition clears.";
            RecordDeferral(plan, reason, $" (battery at {power.BatteryPercent}%)", next);
            return true;
        }

        /// <summary>An occurrence that waited for the user was not missed: the policy sets how long it may wait.</summary>
        private bool WaitedForUser(DateTime? occurrenceUtc) => occurrenceUtc.HasValue && _state.GetUtcDate("UserWaitOccurrenceUtc") == occurrenceUtc;

        private bool IsWaitingForUser(EffectivePolicy effective, PendingCyclePlan plan)
        {
            UserActivityPolicy policy = effective.UserActivity;
            bool inUse = _lastInUse.HasValue && _inspector.Uptime - _lastInUse.Value < TimeSpan.FromMinutes(EngineDefaults.UserAwayMinutes);
            if (!policy.Enabled || !inUse) return false;

            DateTime now = _inspector.UtcNow;
            DateTime? recorded = _state.GetUtcDate("UserWaitSinceUtc");
            string waiting = plan.ScheduledOccurrenceUtc.HasValue && !plan.IsResume ? "Schedule" : plan.Reason; // a later occurrence goes on with the wait
            if (recorded.HasValue && _state.GetString("UserWaitReason", waiting) != waiting)
            {
                recorded = null; // that was the wait of another run
                _state.DeleteValue("LastDeferredReason");
            }
            DateTime since = recorded ?? now;
            if (since > now) since = now; // recorded while the clock was ahead
            DateTime latest = since.AddHours(policy.MaxWaitHours);
            if (policy.MaxWaitHours > 0 && now >= latest)
            {
                _log.Write("Safeguards", $"The device is still in use after {policy.MaxWaitHours} hours, the longest wait of the policy. Maintenance starts anyway.", WarLogSeverity.Warning);
                return false;
            }

            _state.SetUtcDate("UserWaitSinceUtc", since);
            _state.SetString("UserWaitReason", waiting);
            // The scheduled run may also be due behind the one that waits
            DateTime? due = EvaluateSchedule(effective)?.ScheduledOccurrenceUtc;
            if (due.HasValue) _state.SetUtcDate("UserWaitOccurrenceUtc", due);
            RecordDeferral(plan, "somebody is using the device", "",
                $"It starts when the device has been left alone for {EngineDefaults.UserAwayMinutes} minutes" +
                (policy.MaxWaitHours > 0 ? $", or on {_inspector.ToLocal(latest):yyyy-MM-dd HH:mm} at the latest." : "."));
            return true;
        }

        private int ExecuteCycleCore(EffectivePolicy policy, PendingCyclePlan plan, CancellationToken serviceShutdownCt)
        {
            DateTime startUtc = _inspector.UtcNow;
            var cycleSw = Stopwatch.StartNew();

            if (!plan.IsResume)
            {
                CycleCheckpoint.Clear(_state);
                _state.SetInt("ResumeAttempts", 0);
            }
            else
            {
                _state.SetInt("ResumeAttempts", plan.ResumeAttemptNumber);
            }

            List<StepExecutionResult> finished = plan.IsResume ? LoadFinishedSteps() : new List<StepExecutionResult>();

            _state.SetString("RunState", "Running");
            _state.SetUtcDate("ActiveStartedUtc", startUtc);
            _state.SetString("ActiveBootId", _inspector.CurrentBootId);
            _state.SetString("ActiveReason", plan.Reason);
            _state.SetInt("ActiveMode", (int)plan.EffectiveMode);
            _state.SetInt("ActiveBypassSafeguards", plan.BypassSafeguards ? 1 : 0); // an interrupted forced run resumes forced
            if (plan.ScheduledOccurrenceUtc.HasValue)
                _state.SetUtcDate("ActiveOccurrenceUtc", plan.ScheduledOccurrenceUtc.Value);
            _coverage.Advance(plan.ScheduledOccurrenceUtc); // from here on the checkpoint keeps the cycle alive

            if (!string.IsNullOrEmpty(plan.OnDemandToken))
                _state.SetString("LastProcessedToken", plan.OnDemandToken);
            if (plan.Reason == "ServiceTrigger")
                _state.DeleteValue("PendingServiceTrigger");
            if (plan.Reason == "DeferredReboot")
            {
                _state.DeleteValue("DeferredRepairSinceUtc");
                _state.DeleteValue("DeferredRepairBootId");
                _state.DeleteValue("DeferredOccurrenceUtc");
            }
            _state.DeleteValue("LastDeferredReason");
            _state.DeleteValue("UserWaitSinceUtc");

            string resumeTag = plan.IsResume ? $" | resume attempt {plan.ResumeAttemptNumber}/{EngineDefaults.MaxResumeAttempts}" : "";
            _log.Write("Engine", $"==== WinAutoRepair {WarConstants.Version} maintenance started | reason: {plan.Reason} | mode: {plan.EffectiveMode}{resumeTag} ====");
            if (plan.ScheduledOccurrenceUtc.HasValue)
                _log.Write("Engine", $"Scheduled occurrence: {_inspector.ToLocal(plan.ScheduledOccurrenceUtc.Value):yyyy-MM-dd HH:mm}");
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
                if (doCleanup && anyCleanup && !audit) _state.SetUtcDate("LastCleanupUtc", startUtc);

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
                        Checkpointed("FileCleanup", finished, steps, () => _tools.RunFileCleanup(policy, dryRun: false, ct));
                        if (!ct.IsCancellationRequested)
                            Checkpointed("Cleanmgr", finished, steps, () => _tools.RunCleanmgr(policy, ct));
                    }
                }

                // ---- 2. Repair (DISM, then SFC)
                if (doRepair && !ct.IsCancellationRequested)
                    RunRepair(policy, plan, audit, pendingRebootBefore, finished, steps, ct);

                // ---- 3. Component store cleanup (after the repair, never with a restart pending)
                bool sxsWanted = policy.Cleanup.WindowsUpdateFiles || policy.Cleanup.ResetBase;
                if (!audit && doCleanup && sxsWanted && !ct.IsCancellationRequested)
                {
                    DateTime? lastSxS = _state.GetUtcDate("LastWinSxSCleanupUtc");
                    bool due = !lastSxS.HasValue || lastSxS.Value > _inspector.UtcNow || // a date in the future came from a wrong clock
                               (_inspector.UtcNow - lastSxS.Value).TotalDays >= EngineDefaults.ComponentCleanupMinIntervalDays;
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
                        StepExecutionResult sxs = Checkpointed("ComponentCleanup", finished, steps, () => _tools.RunDism(policy, "StartComponentCleanup", ct));
                        if (sxs != null && sxs.Status != "Failed" && sxs.Status != "Interrupted")
                            _state.SetUtcDate("LastWinSxSCleanupUtc", _inspector.UtcNow);
                    }
                }

                if (plan.Reason == PendingCyclePlan.LowDiskSpace && !ct.IsCancellationRequested)
                    steps.Add(CheckFreeSpace(policy.LowDiskSpace));

                if (serviceShutdownCt.IsCancellationRequested && plan.Reason == PendingCyclePlan.LowDiskSpace)
                {
                    CycleCheckpoint.Clear(_state);
                    _state.DeleteValue("LastCleanupUtc");
                    _state.SetString("RunState", "Idle");
                    _log.Write("Engine", "The cleanup for low disk space was cut by a shutdown or service stop. It starts again if the space is still low.", WarLogSeverity.Warning);
                    return 0;
                }

                if (serviceShutdownCt.IsCancellationRequested && plan.FromConsole)
                {
                    string stepName = _state.GetString("CurrentStep", "cycle");
                    RecordLostRun("Cancelled", $"Cancelled from the console during '{stepName}'.");
                    _state.SetUtcDate("LastRunEndUtc", _inspector.UtcNow);
                    CycleCheckpoint.Clear(_state);
                    _state.SetInt("ResumeAttempts", 0);
                    _state.SetString("RunState", "Idle");
                    _log.Write("Engine", $"Cycle cancelled from the console during '{stepName}'. It will not be resumed.", WarLogSeverity.Warning);
                    return 1223; // ERROR_CANCELLED
                }

                if (serviceShutdownCt.IsCancellationRequested)
                {
                    string currentStep = _state.GetString("CurrentStep", "cycle");
                    _state.SetString("RunState", "Interrupted");
                    string msg = $"Shutdown or restart during '{currentStep}'. Checkpoint saved ({CycleCheckpoint.Load(_state).Count} step(s) done); the cycle resumes after the next boot.";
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

            RecordRun(new RunRecord
            {
                StartedUtc = startUtc,
                EndedUtc = endUtc,
                Reason = plan.Reason,
                Mode = plan.EffectiveMode.ToString(),
                Result = overall,
                FreedBytes = totalFreed,
                RestartRequired = rebootRequired,
                Summary = summary
            });
            CycleCheckpoint.Clear(_state);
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

            if (plan.Reason != PendingCyclePlan.LowDiskSpace)
            {
                ExportSummaryJson(policy, plan, steps, startUtc, endUtc, totalDuration, overall, summary, totalFreed, rebootRequired);
                _state.SetUtcDate("LastRunEndUtc", endUtc);
            }

            // Completion flag written last, after files and events
            _state.SetString("RunState", "Idle");

            return overall == "Failed" ? 1 : 0;
        }

        private StepExecutionResult CheckFreeSpace(LowDiskSpacePolicy low)
        {
            long free = _inspector.GetSystemDriveFreeBytes();
            bool stillLow = low.IsBelowThreshold(free);
            var step = new StepExecutionResult
            {
                StepId = "FreeSpaceCheck",
                DisplayName = "Free space on the system drive",
                Status = stillLow ? "Warning" : "Success",
                HealthCode = stillLow ? "StillLow" : "Enough",
                Detail = $"{FormatUtils.FormatBytes(free)} free after the cleanup; the threshold is {low.FreeSpaceThresholdGB} GB." +
                         (stillLow ? " Something else is using the space." : "")
            };
            _log.Write("Engine", $"{step.DisplayName}: {step.Detail}", stillLow ? WarLogSeverity.Warning : WarLogSeverity.Info);
            return step;
        }

        private void RunRepair(
            EffectivePolicy policy,
            PendingCyclePlan plan,
            bool audit,
            IReadOnlyList<string> pendingRebootBefore,
            List<StepExecutionResult> finished,
            List<StepExecutionResult> steps,
            CancellationToken ct)
        {
            if (audit)
            {
                Checkpointed("DISM_ScanHealth", finished, steps, () => _tools.RunDism(policy, "ScanHealth", ct));
                if (!ct.IsCancellationRequested)
                    Checkpointed("SFC_VerifyOnly", finished, steps, () => _tools.RunSfc(verifyOnly: true, ct));
                return;
            }

            // SFC and DISM cannot finish a repair while servicing waits for a restart: run right after the next boot.
            if (!plan.BypassSafeguards && plan.Reason != "DeferredReboot" && pendingRebootBefore.Count > 0)
            {
                string reasons = string.Join(", ", pendingRebootBefore);
                _log.Write("Engine", $"A restart is pending ({reasons}). DISM and SFC will run automatically after the next boot.", WarLogSeverity.Warning);
                _state.SetUtcDate("DeferredRepairSinceUtc", _inspector.UtcNow);
                _state.SetString("DeferredRepairBootId", _inspector.CurrentBootId);
                _state.SetUtcDate("DeferredOccurrenceUtc", plan.ScheduledOccurrenceUtc);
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
            if (!plan.BypassSafeguards && freeBytes >= 0 && freeBytes < minBytes)
            {
                string msg = $"Not enough free space on the system drive for a repair ({FormatUtils.FormatBytes(freeBytes)} free; {EngineDefaults.MinFreeSpaceForRepairMB} MB needed).";
                _log.Write("Engine", msg, WarLogSeverity.Error);
                steps.Add(new StepExecutionResult { StepId = "DiskSpaceCheck", DisplayName = "Free space check", Status = "Failed", Detail = msg });
                return;
            }

            // System files on a damaged file system break again: its state comes before theirs
            if (policy.Repair.CheckFileSystem)
            {
                Checkpointed("CheckDisk", finished, steps, () => _tools.RunCheckDisk(ct));
                if (ct.IsCancellationRequested) return;
            }

            // DISM first: SFC repairs from the component store, so the store must be healthy.
            bool hasLocalSource = !string.IsNullOrWhiteSpace(policy.Repair.RepairSource);
            bool metered = !plan.BypassSafeguards && !hasLocalSource && policy.Safeguards.SkipDismOnMeteredNetwork && _inspector.IsMeteredNetwork();

            if (metered)
            {
                _log.Write("DISM", "Metered network: running DISM /ScanHealth only (no repair download).", WarLogSeverity.Warning);
                StepExecutionResult scan = Checkpointed("DISM_ScanHealth", finished, steps, () => _tools.RunDism(policy, "ScanHealth", ct));
                if (scan != null && scan.HealthCode == "Repairable")
                {
                    scan.Status = "Warning";
                    scan.Detail += " The repair download waits for a non-metered network.";
                }
            }
            else
            {
                Checkpointed("DISM_RestoreHealth", finished, steps, () => _tools.RunDism(policy, "RestoreHealth", ct));
            }

            if (ct.IsCancellationRequested) return;
            StepExecutionResult sfc1 = Checkpointed("SFC_Pass1", finished, steps, () => _tools.RunSfc(verifyOnly: false, ct));

            // Microsoft guidance: when SFC repaired files or could not repair everything, a second pass (with the store now
            // repaired) completes the work. While files wait to be replaced at the next restart it would find nothing new.
            if (!ct.IsCancellationRequested && sfc1 != null && !sfc1.RebootRequired && (sfc1.HealthCode == "Unrepaired" || sfc1.HealthCode == "Repaired"))
            {
                _log.Write("SFC", $"First pass result: {sfc1.HealthCode}. Running a verification pass.");
                StepExecutionResult sfc2 = Checkpointed("SFC_Pass2", finished, steps, () => _tools.RunSfc(verifyOnly: false, ct, appendLog: true));
                if (sfc1.HealthCode == "Unrepaired" && sfc2 != null && (sfc2.HealthCode == "NoViolations" || sfc2.HealthCode == "Repaired"))
                {
                    sfc1.Status = "Warning";
                    sfc1.Detail += " Fixed by the second pass.";
                }
                if (sfc2 != null) sfc2.DisplayName = "SFC /scannow (pass 2)";
            }
        }

        /// <summary>True when Windows restarted after the given moment. The date only counts when no boot id was recorded.</summary>
        private bool RestartedSince(string bootId, DateTime? sinceUtc)
        {
            return string.IsNullOrEmpty(bootId)
                ? sinceUtc.HasValue && _inspector.BootTimeUtc > sinceUtc.Value
                : !string.Equals(bootId, _inspector.CurrentBootId, StringComparison.Ordinal);
        }

        private List<StepExecutionResult> LoadFinishedSteps()
        {
            List<StepExecutionResult> finished = CycleCheckpoint.Load(_state);
            bool restarted = RestartedSince(_state.GetString("ActiveBootId", ""), _state.GetUtcDate("ActiveStartedUtc"));
            foreach (StepExecutionResult step in finished)
            {
                step.Detail = (step.Detail + " Done before the interruption.").TrimStart();
                if (restarted) step.RebootRequired = false; // the restart it asked for happened
            }
            return finished;
        }

        private StepExecutionResult Checkpointed(string stepId, List<StepExecutionResult> finished, List<StepExecutionResult> results, Func<StepExecutionResult> action)
        {
            StepExecutionResult earlier = finished.Find(s => string.Equals(s.StepId, stepId, StringComparison.OrdinalIgnoreCase));
            if (earlier != null)
            {
                _log.Write("Checkpoint", $"Step '{stepId}' finished before the interruption; not repeated.");
                results.Add(earlier);
                return earlier;
            }

            _state.SetString("CurrentStep", stepId);
            StepExecutionResult step = action();
            if (step != null)
            {
                step.StepId = stepId;
                results.Add(step);
                if (step.Status != "Interrupted" && step.Status != "Failed")
                    CycleCheckpoint.Add(_state, step);
            }
            return step;
        }

        private bool IsBootGraceElapsed(out TimeSpan remaining)
        {
            long uptime = _inspector.Uptime.Ticks;
            var sinceBootOrWake = new TimeSpan(uptime - Math.Min(uptime, Volatile.Read(ref _lastWakeTicks)));
            remaining = TimeSpan.FromMinutes(EngineDefaults.BootDelayMinutes) - sinceBootOrWake;
            _inBootGrace = remaining > TimeSpan.Zero;
            return !_inBootGrace;
        }

        private void RecordDeferral(PendingCyclePlan plan, string reason, string detail, string next)
        {
            if (plan.FromConsole)
            {
                _log.Write("Safeguards", $"Maintenance not started: {reason}{detail}. Add --force to run anyway.", WarLogSeverity.Warning);
                return;
            }

            string prev = _state.GetString("LastDeferredReason", "");
            _state.SetString("LastDeferredReason", $"{_inspector.LocalNow:yyyy-MM-dd HH:mm} - {reason}");
            if (prev.EndsWith(reason, StringComparison.Ordinal)) return; // do not repeat it in the log every 30 s

            _log.Write("Safeguards", $"Maintenance deferred: {reason}{detail}. {next}", WarLogSeverity.Warning);
            _log.WriteEvent(1003, $"WinAutoRepair: maintenance deferred - {reason}.", EventLogEntryType.Warning);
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
                else if (s.Status == "Failed")
                    val = s.ExitCode == 0 ? "Failed" : string.Format(CultureInfo.InvariantCulture, "Failed (0x{0:X8})", s.ExitCode);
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
                    ["schemaVersion"] = "1.1",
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
                    ["history"] = RunHistory.Load(_state),
                    ["status"] = BuildSummaryStatus(policy, endUtc)
                };

                AtomicFile.WriteAllText(Path.Combine(_log.LogDirectory, WarConstants.SummaryJsonFileName), SimpleJson.Serialize(payload, indented: true));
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
            string fmtLocal(DateTime? utc) => fmt(utc.HasValue ? _inspector.ToLocal(utc.Value) : (DateTime?)null);
            string fmt(DateTime? local) => local.HasValue ? local.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "-";

            DateTime? nextLocal = policy.Agent.Enabled ? _coverage.GetNextStartLocal(policy.Schedule) : null;
            long freed = _state.GetLong("LastRunFreedBytes", 0);
            long free = _inspector.GetSystemDriveFreeBytes();
            LowDiskSpacePolicy low = policy.LowDiskSpace;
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
                LastCoveredOccurrence = fmt(_coverage.GetCoveredLocal()),
                LastPolicySync = fmtLocal(_state.GetUtcDate("LastPolicySyncUtc")),
                LastDeferredReason = _state.GetString("LastDeferredReason", "-"),
                PendingSystemReboot = string.Join(", ", _inspector.GetPendingRebootReasons()),
                SystemDriveFree = free < 0 ? "-" : FormatUtils.FormatBytes(free),
                LowDiskSpaceCleanup = low.Enabled ? $"Below {low.FreeSpaceThresholdGB} GB free, at most every {low.MinIntervalHours} h" : "Off",
                LastCleanup = fmtLocal(_state.GetUtcDate("LastCleanupUtc")),
                UninstallProtection = policy.UninstallProtection.Readable ? policy.UninstallProtection.IsActive : (bool?)null,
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
