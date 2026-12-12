using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Threading;
using WinAutoRepair.Core;

namespace WinAutoRepair.Agent
{
    public sealed class WinAutoRepairService : ServiceBase
    {
        private static readonly UIntPtr HKEY_LOCAL_MACHINE = new UIntPtr(0x80000002u);
        private const int KEY_NOTIFY = 0x0010;
        private const int KEY_WOW64_64KEY = 0x0100;
        private const uint REG_NOTIFY_CHANGE_NAME = 0x00000001u;
        private const uint REG_NOTIFY_CHANGE_LAST_SET = 0x00000004u;

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int RegOpenKeyExW(
            UIntPtr hKey,
            string lpSubKey,
            uint ulOptions,
            int samDesired,
            out IntPtr phkResult);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern int RegNotifyChangeKeyValue(
            IntPtr hKey,
            bool bWatchSubtree,
            uint dwNotifyFilter,
            IntPtr hEvent,
            bool fAsynchronous);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern int RegCloseKey(IntPtr hKey);

        private readonly AutoResetEvent _wakeSignal = new AutoResetEvent(false);
        private CancellationTokenSource _stopCts;
        private CancellationTokenSource _osShutdownCts;
        private Thread _workerThread;
        private Thread _registryWatchThread;

        private RegistryStateStore _state;
        private WindowsSystemInspector _inspector;
        private CmTraceLogger _log;
        private MaintenanceOrchestrator _orchestrator;
        private SelfUpdateManager _selfUpdate;

        public WinAutoRepairService()
        {
            ServiceName = WarConstants.ServiceName;
            CanStop = true;
            CanShutdown = true;
            CanHandlePowerEvent = true;
            AutoLog = false;
        }

        protected override void OnStart(string[] args)
        {
            _stopCts = new CancellationTokenSource();
            _osShutdownCts = new CancellationTokenSource();

            _state = new RegistryStateStore();
            _inspector = new WindowsSystemInspector();
            _log = new CmTraceLogger(echoConsole: false);

            EffectivePolicy initialPolicy = PolicyLoader.Load();
            _log.Configure(initialPolicy.Agent.VerboseLogging, readOnly: false);

            var tools = new WindowsToolExecutor(_log, _inspector);
            _orchestrator = new MaintenanceOrchestrator(_state, _inspector, tools, _log, useGlobalMutex: true);
            _selfUpdate = CreateSelfUpdateManager(_state, _inspector, _log);

            string exeDir = AppDomain.CurrentDomain.BaseDirectory?.TrimEnd('\\') ?? "";
            _state.SetString("InstallPath", exeDir);
            _state.SetString("Version", WarConstants.Version);
            _state.SetUtcDate("ServiceStartedUtc", DateTime.UtcNow);

            _log.Write("Service", $"WinAutoRepair {WarConstants.Version} service started as SYSTEM (PID {Process.GetCurrentProcess().Id}). Watching HKLM\\{WarConstants.PolicyRootKey}.");
            _log.WriteEvent(1020, $"WinAutoRepair {WarConstants.Version} service started (SYSTEM).", EventLogEntryType.Information);

            // Confirms (or fails) a self-update MSI started by the previous service version
            try { _selfUpdate.ReconcileAfterStart(); }
            catch (Exception ex) { _log.Write("SelfUpdate", $"Could not reconcile the self-update: {ex.Message}", WarLogSeverity.Warning); }

            _workerThread = new Thread(ServiceWorkerLoop)
            {
                Name = "WinAutoRepair.Worker",
                IsBackground = true
            };
            _workerThread.Start();

            _registryWatchThread = new Thread(RegistryWatcherLoop)
            {
                Name = "WinAutoRepair.PolicyWatcher",
                IsBackground = true
            };
            _registryWatchThread.Start();
        }

        protected override void OnStop()
        {
            try { RequestAdditionalTime(15000); } catch { }
            _log?.Write("Service", "Service stop requested (SCM).");
            SignalStop(isOsShutdown: false);
        }

        protected override void OnShutdown()
        {
            try { RequestAdditionalTime(20000); } catch { }
            _log?.Write("Service", "Windows shutdown or restart notification received.", WarLogSeverity.Warning);
            SignalStop(isOsShutdown: true);
        }

        protected override bool OnPowerEvent(PowerBroadcastStatus powerStatus)
        {
            switch (powerStatus)
            {
                case PowerBroadcastStatus.ResumeAutomatic:
                case PowerBroadcastStatus.ResumeSuspend:
                case PowerBroadcastStatus.ResumeCritical:
                    _orchestrator?.NotifySystemWakeOrResume();
                    _wakeSignal.Set();
                    break;

                case PowerBroadcastStatus.PowerStatusChange:
                    // For example, a laptop plugged in: re-evaluate cycles deferred by battery right away
                    _wakeSignal.Set();
                    break;
            }
            return base.OnPowerEvent(powerStatus);
        }

        protected override void OnCustomCommand(int command)
        {
            if (command == WarConstants.ServiceControlTriggerNow)
            {
                _log?.Write("Service", "Control code 128: run maintenance now.");
                _state?.SetInt("PendingServiceTrigger", 1);
                _wakeSignal.Set();
            }
            else if (command == WarConstants.ServiceControlCheckUpdate)
            {
                _log?.Write("Service", "Control code 130: check for and install an agent update now.");
                if (_state != null) SelfUpdateManager.RequestManualRun(_state);
                _wakeSignal.Set();
            }
            else if (command == WarConstants.ServiceControlReloadPolicy)
            {
                _log?.Write("Service", "Control code 129: reload policy.", WarLogSeverity.Verbose);
                _wakeSignal.Set();
            }
        }

        private void SignalStop(bool isOsShutdown)
        {
            try
            {
                if (isOsShutdown)
                    _osShutdownCts?.Cancel();
                _stopCts?.Cancel();
                _wakeSignal.Set();

                _workerThread?.Join(TimeSpan.FromSeconds(12));
            }
            catch { }
        }

        private void ServiceWorkerLoop()
        {
            using (var linkedRunAbort = CancellationTokenSource.CreateLinkedTokenSource(_stopCts.Token, _osShutdownCts.Token))
            {
                while (!_stopCts.IsCancellationRequested)
                {
                    try
                    {
                        EffectivePolicy policy = PolicyLoader.Load();
                        _log.Configure(policy.Agent.VerboseLogging, readOnly: false);
                        if (policy.UninstallProtection.Enabled)
                            UninstallGuard.HardenPolicyKey(_log);

                        // No new cycle starts while the self-update msiexec is running
                        _selfUpdate.Poll();
                        bool updating = _selfUpdate.IsInstallInProgress(out _);

                        if (!updating)
                        {
                            PendingCyclePlan plan = _orchestrator.SyncPolicyAndEvaluate(policy);
                            if (plan != null && !_stopCts.IsCancellationRequested)
                            {
                                // A service stop or OS shutdown during the cycle cancels this token: the checkpoint is
                                // kept and child processes are ended cleanly.
                                _orchestrator.ExecuteCycle(policy, plan, linkedRunAbort.Token);
                                continue; // re-evaluate right after a cycle
                            }

                            bool maintenanceBusy = MaintenanceOrchestrator.IsGlobalExecutionMutexHeldByAnotherProcess();
                            SelfUpdatePlan updatePlan = _selfUpdate.Evaluate(policy, maintenanceBusy);
                            if (updatePlan != null && !_stopCts.IsCancellationRequested)
                            {
                                _selfUpdate.Run(policy, updatePlan, checkOnly: false, linkedRunAbort.Token);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        _log?.Write("Service", $"Unhandled error in the service loop: {ex.Message}", WarLogSeverity.Error);
                    }

                    // 30-second heartbeat, or an immediate wake-up on a policy change, power event or control code
                    _wakeSignal.WaitOne(TimeSpan.FromSeconds(30));
                }
            }

            _log?.Write("Service", "WinAutoRepair service stopped.");
        }

        internal static SelfUpdateManager CreateSelfUpdateManager(IStateStore state, ISystemInspector inspector, IWarLogger log)
        {
            return new SelfUpdateManager(
                state,
                inspector,
                log,
                new HttpUpdateTransport(),
                new WindowsPackageVerifier(),
                new WindowsUpdateInstaller());
        }

        private void RegistryWatcherLoop()
        {
            using (var regChangedEvent = new AutoResetEvent(false))
            {
                while (!_stopCts.IsCancellationRequested)
                {
                    IntPtr hKey = IntPtr.Zero;
                    try
                    {
                        // Watch HKLM\SOFTWARE\Policies\WinAutoRepair, or HKLM\SOFTWARE\Policies until it exists
                        int rc = RegOpenKeyExW(HKEY_LOCAL_MACHINE, WarConstants.PolicyRootKey, 0, KEY_NOTIFY | KEY_WOW64_64KEY, out hKey);
                        if (rc != 0 || hKey == IntPtr.Zero)
                        {
                            rc = RegOpenKeyExW(HKEY_LOCAL_MACHINE, @"SOFTWARE\Policies", 0, KEY_NOTIFY | KEY_WOW64_64KEY, out hKey);
                        }

                        if (rc == 0 && hKey != IntPtr.Zero)
                        {
                            int notifyRc = RegNotifyChangeKeyValue(
                                hKey,
                                bWatchSubtree: true,
                                dwNotifyFilter: REG_NOTIFY_CHANGE_NAME | REG_NOTIFY_CHANGE_LAST_SET,
                                hEvent: regChangedEvent.SafeWaitHandle.DangerousGetHandle(),
                                fAsynchronous: true);

                            if (notifyRc == 0)
                            {
                                int signaled = WaitHandle.WaitAny(new WaitHandle[] { regChangedEvent, _stopCts.Token.WaitHandle });
                                if (signaled == 0 && !_stopCts.IsCancellationRequested)
                                {
                                    // 400 ms debounce to group the burst of writes from Group Policy or the Intune Policy CSP
                                    Thread.Sleep(400);
                                    _wakeSignal.Set();
                                }
                                continue;
                            }
                        }
                    }
                    catch { }
                    finally
                    {
                        if (hKey != IntPtr.Zero)
                            RegCloseKey(hKey);
                    }

                    if (_stopCts.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(10)))
                        break;
                }
            }
        }
    }
}
