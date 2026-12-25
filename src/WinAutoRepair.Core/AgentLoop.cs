using System;
using System.Runtime;
using System.Threading;

namespace WinAutoRepair.Core
{
    /// <summary>What the service does every time it wakes up: read the policy, then start whatever is due.</summary>
    public sealed class AgentLoop
    {
        private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan ShortestRest = TimeSpan.FromSeconds(1);

        private readonly Func<EffectivePolicy> _loadPolicy;
        private readonly MaintenanceOrchestrator _orchestrator;
        private readonly SelfUpdateManager _selfUpdate;
        private readonly IWarLogger _log;
        private readonly Action _protectPolicyKey;
        private readonly PolicySettler _settler;
        private string _lastError;

        /// <param name="protectPolicyKey">Hides the policy key from standard users. Called on every pass with uninstall protection.</param>
        /// <param name="clock">Time the device was awake; another clock for the tests.</param>
        public AgentLoop(
            Func<EffectivePolicy> loadPolicy,
            MaintenanceOrchestrator orchestrator,
            SelfUpdateManager selfUpdate,
            IStateStore state,
            IWarLogger log,
            Action protectPolicyKey,
            Func<TimeSpan> clock = null)
        {
            _loadPolicy = loadPolicy;
            _orchestrator = orchestrator;
            _selfUpdate = selfUpdate;
            _log = log;
            _protectPolicyKey = protectPolicyKey;
            _settler = new PolicySettler(state.GetString("PolicyFingerprint", ""), clock ?? (() => AwakeClock.Now));
        }

        /// <returns>How long to rest before the next pass, unless something wakes the service up earlier. Never zero.</returns>
        public TimeSpan RunPass(CancellationToken stop)
        {
            TimeSpan rest = Heartbeat;
            try
            {
                rest = StartWhatIsDue(stop);
                _lastError = null;
            }
            catch (Exception ex)
            {
                if (ex.Message != _lastError)
                    _log.Write("Service", $"Unhandled error in the service loop: {ex}", WarLogSeverity.Error); // with the stack: where to look
                _lastError = ex.Message;
            }
            return rest > ShortestRest ? rest : ShortestRest;
        }

        /// <summary>
        /// Gives back what the run used (tool output, lists of files). The service now rests for hours or days and allocates
        /// too little for the garbage collector to start by itself.
        /// </summary>
        private static void ReleaseMemory()
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        private TimeSpan StartWhatIsDue(CancellationToken stop)
        {
            EffectivePolicy policy = _loadPolicy();
            _log.Configure(policy.Agent.VerboseLogging, readOnly: false);
            if (policy.UninstallProtection.Enabled)
                _protectPolicyKey(); // the password must not stay readable while the policy settles

            _selfUpdate.Poll();
            if (_selfUpdate.IsInstallInProgress(out _)) return Heartbeat;

            TimeSpan unsettled = _settler.TimeLeft(policy);
            if (unsettled > TimeSpan.Zero) return unsettled;

            PendingCyclePlan plan = _orchestrator.SyncPolicyAndEvaluate(policy);
            if (stop.IsCancellationRequested) return Heartbeat;
            if (plan != null && _orchestrator.TryExecuteCycle(policy, plan, stop, out _))
            {
                ReleaseMemory();
                return ShortestRest; // something else may be due by now
            }

            SelfUpdatePlan update = _selfUpdate.Evaluate(policy, ExecutionLock.IsHeldByAnotherProcess());
            if (update != null)
                _selfUpdate.Run(policy, update, checkOnly: false, stop);
            return Heartbeat;
        }
    }
}
