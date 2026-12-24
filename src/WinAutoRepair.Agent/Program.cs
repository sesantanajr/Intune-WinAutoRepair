using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using WinAutoRepair.Core;

namespace WinAutoRepair.Agent
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            try
            {
                Console.OutputEncoding = Encoding.UTF8;
            }
            catch { }

            if (args == null || args.Length == 0)
            {
                if (!Environment.UserInteractive)
                {
                    ServiceBase.Run(new WinAutoRepairService());
                    return 0;
                }
                return RunStatusCommand(asJson: false);
            }

            string cmd = args[0].Trim().TrimStart('-', '/').ToLowerInvariant();
            bool jsonFlag = args.Any(a => IsFlag(a, "json"));
            bool forceFlag = args.Any(a => IsFlag(a, "force"));

            switch (cmd)
            {
                case "service":
                    ServiceBase.Run(new WinAutoRepairService());
                    return 0;

                case "status":
                    return RunStatusCommand(asJson: jsonFlag);

                case "history":
                    return RunHistoryCommand(asJson: jsonFlag);

                case "policy":
                    return RunPolicyCommand(asJson: jsonFlag);

                case "run":
                    return RunInteractiveMaintenance(args, forceFlag);

                case "trigger":
                    return TriggerRunningService();

                case "update":
                    return RunUpdateCommand(args, jsonFlag);

                case "uninstall-check":
                    return RunUninstallCheck(args);

                case "cleanup-uninstall":
                    return RunMsiUninstallCleanup();

                case "version":
                    Console.WriteLine(WarConstants.Version);
                    return 0;

                case "help":
                case "?":
                case "h":
                    PrintHelp();
                    return 0;

                default:
                    Console.Error.WriteLine($"Unknown command '{args[0]}'. Run 'WinAutoRepair.exe help'.");
                    return 2;
            }
        }

        private static bool IsFlag(string arg, string flagName)
        {
            if (string.IsNullOrWhiteSpace(arg)) return false;
            string clean = arg.Trim().TrimStart('-', '/');
            return string.Equals(clean, flagName, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsAdministratorOrSystem()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    if (id.IsSystem) return true;
                    var principal = new WindowsPrincipal(id);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        private static int RunStatusCommand(bool asJson)
        {
            EffectivePolicy policy = PolicyLoader.Load();
            var state = new RegistryStateStore();
            var inspector = new WindowsSystemInspector();
            var log = new CmTraceLogger(echoConsole: false);
            log.Configure(policy.Agent.VerboseLogging, readOnly: true);

            var orchestrator = new MaintenanceOrchestrator(state, inspector, new WindowsToolExecutor(log, inspector), log);
            AgentStatusReport report = orchestrator.BuildStatusReport(policy);
            WinAutoRepairService.CreateSelfUpdateManager(state, inspector, log).FillStatus(report, policy);

            if (asJson)
            {
                Console.WriteLine(SimpleJson.Serialize(report, indented: true));
                return 0;
            }

            string line = new string('-', 72);
            Console.WriteLine($"WinAutoRepair Maintenance Agent v{report.Version}");
            Console.WriteLine(line);
            Console.WriteLine($"  Service                 : {report.ServiceName} ({report.ServiceStatus})");
            Console.WriteLine($"  Automatic maintenance   : {(report.AgentEnabled ? "Enabled" : "Standby (policy not enabled)")}");
            Console.WriteLine($"  Operation mode          : {report.OperationMode}");
            Console.WriteLine($"  Schedule                : {report.Schedule}");
            Console.WriteLine($"  Next run                : {report.NextScheduledRun}");
            Console.WriteLine($"  State                   : {report.RunState}{(report.CurrentStep != "-" ? $" ({report.CurrentStep})" : "")}");
            Console.WriteLine($"  Last run                : {report.LastRunStart} -> {report.LastRunEnd}");
            Console.WriteLine($"  Last reason             : {report.LastRunReason}");
            Console.WriteLine($"  Last result             : {report.LastRunResult}");
            Console.WriteLine($"  Last summary            : {report.LastRunSummary}");
            Console.WriteLine($"  Space freed             : {report.LastRunFreedFormatted}");
            Console.WriteLine($"  Restart required        : {(report.LastRunRebootRequired ? "Yes" : "No")}");
            Console.WriteLine($"  Last success            : {report.LastSuccess}");
            Console.WriteLine($"  Last covered occurrence : {report.LastCoveredOccurrence}");
            Console.WriteLine($"  Last policy sync        : {report.LastPolicySync}");
            Console.WriteLine($"  Deferred                : {report.LastDeferredReason}");
            Console.WriteLine($"  Pending OS restart      : {(string.IsNullOrEmpty(report.PendingSystemReboot) ? "None" : report.PendingSystemReboot)}");
            Console.WriteLine($"  Free space              : {report.SystemDriveFree}");
            Console.WriteLine($"  Low disk space cleanup  : {report.LowDiskSpaceCleanup}");
            Console.WriteLine($"  Last cleanup            : {report.LastCleanup}");
            Console.WriteLine($"  Uninstall protection    : {(report.UninstallProtection.HasValue ? report.UninstallProtection.Value ? "On" : "Off" : "Unknown (open an elevated prompt to see it)")}");
            Console.WriteLine($"  Log (CMTrace)           : {report.MainLogFile}");
            Console.WriteLine($"  JSON summary            : {report.SummaryJsonFile}");
            Console.WriteLine(line);
            Console.WriteLine($"  Self-update             : {(report.SelfUpdateEnabled ? "Enabled" : "Disabled")}");
            if (report.SelfUpdateEnabled)
            {
                Console.WriteLine($"  Source                  : {report.SelfUpdateSource}");
                Console.WriteLine($"  Update schedule         : {report.SelfUpdateSchedule}");
                Console.WriteLine($"  Next check              : {report.SelfUpdateNextCheck}");
            }
            Console.WriteLine($"  Last check              : {report.SelfUpdateLastCheck} ({report.SelfUpdateLastResult})");
            Console.WriteLine($"  Detail                  : {report.SelfUpdateLastDetail}");
            if (report.SelfUpdateAvailableVersion != "-")
                Console.WriteLine($"  Available version       : {report.SelfUpdateAvailableVersion}");
            if (report.SelfUpdateInProgress != "-")
                Console.WriteLine($"  Installing version      : {report.SelfUpdateInProgress}");
            if (report.SelfUpdateDeferredReason != "-")
                Console.WriteLine($"  Update deferred         : {report.SelfUpdateDeferredReason}");
            return 0;
        }

        private static int RunHistoryCommand(bool asJson)
        {
            List<RunRecord> runs = RunHistory.Load(new RegistryStateStore());
            if (asJson)
            {
                Console.WriteLine(SimpleJson.Serialize(runs, indented: true));
                return 0;
            }

            Console.WriteLine($"WinAutoRepair - last runs on this device, newest first ({runs.Count})");
            Console.WriteLine(new string('-', 72));
            foreach (RunRecord run in runs)
            {
                Console.WriteLine($"  {run.StartedUtc.ToLocalTime():yyyy-MM-dd HH:mm}  {run.Result,-11} {FormatUtils.FormatDuration(run.EndedUtc - run.StartedUtc),-9} " +
                                  $"{run.Reason}, {run.Mode}, {FormatUtils.FormatBytes(run.FreedBytes)} freed{(run.RestartRequired ? ", restart required" : "")}");
                Console.WriteLine($"      {run.Summary}");
            }
            if (runs.Count == 0) Console.WriteLine("  Nothing ran yet.");
            return 0;
        }

        private static int RunPolicyCommand(bool asJson)
        {
            // The uninstall password is never part of the serialized policy (only Enabled/IsActive flags).
            EffectivePolicy policy = PolicyLoader.Load();
            if (!asJson)
            {
                Console.WriteLine($"Effective policy - HKLM\\{WarConstants.PolicyRootKey}");
                Console.WriteLine(new string('-', 72));
            }
            Console.WriteLine(SimpleJson.Serialize(policy, indented: true));
            if (!asJson)
            {
                foreach (string warning in policy.Warnings) Console.WriteLine("WARNING: " + warning);
                if (!policy.UninstallProtection.Readable) Console.WriteLine("The uninstall protection is readable only from an elevated prompt.");
            }
            return 0;
        }

        private static int RunInteractiveMaintenance(string[] args, bool force)
        {
            if (!IsAdministratorOrSystem())
            {
                Console.Error.WriteLine("ERROR: 'WinAutoRepair.exe run' requires Administrator or SYSTEM.");
                return 5;
            }

            EffectivePolicy policy = PolicyLoader.Load();
            AgentOperationMode mode = policy.Agent.OperationMode;
            if (args.Any(a => IsFlag(a, "audit"))) mode = AgentOperationMode.AuditOnly;
            else if (args.Any(a => IsFlag(a, "cleanup-only"))) mode = AgentOperationMode.CleanupOnly;
            else if (args.Any(a => IsFlag(a, "repair-only"))) mode = AgentOperationMode.RepairOnly;

            if (!policy.Agent.Enabled && !force)
            {
                Console.Error.WriteLine("The 'Enable automatic maintenance' policy is not enabled. Add --force to run anyway.");
                return 1;
            }

            var state = new RegistryStateStore();
            var inspector = new WindowsSystemInspector();
            var log = new CmTraceLogger(echoConsole: true);
            log.Configure(policy.Agent.VerboseLogging || args.Any(a => IsFlag(a, "verbose")), readOnly: false);

            var tools = new WindowsToolExecutor(log, inspector);
            var orchestrator = new MaintenanceOrchestrator(state, inspector, tools, log, useGlobalMutex: true);
            orchestrator.StatusExtension = WinAutoRepairService.CreateSelfUpdateManager(state, inspector, log).FillStatus;
            orchestrator.KeepAwake = () => new KeepAwake(inspector);

            using (var cts = new CancellationTokenSource())
            {
                Console.CancelKeyPress += (_, e) =>
                {
                    e.Cancel = true;
                    Console.WriteLine("Cancelling the maintenance cycle safely...");
                    cts.Cancel();
                };

                var plan = new PendingCyclePlan
                {
                    Reason = "Manual",
                    EffectiveMode = mode,
                    BypassSafeguards = force,
                    FromConsole = true
                };

                return orchestrator.ExecuteCycle(policy, plan, cts.Token);
            }
        }

        private static int TriggerRunningService()
        {
            if (!IsAdministratorOrSystem())
            {
                Console.Error.WriteLine("ERROR: 'WinAutoRepair.exe trigger' requires Administrator or SYSTEM.");
                return 5;
            }

            try
            {
                var state = new RegistryStateStore();
                state.SetInt("PendingServiceTrigger", 1);
                PokeService(WarConstants.ServiceControlTriggerNow);
                Console.WriteLine("Maintenance cycle requested from the WinAutoRepair service (SYSTEM).");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Could not signal the WinAutoRepair service: {ex.Message}");
                return 1;
            }
        }

        private static void PokeService(int command)
        {
            using (var sc = new ServiceController(WarConstants.ServiceName))
            {
                if (sc.Status == ServiceControllerStatus.Stopped)
                {
                    sc.Start();
                    sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(15));
                }
                else if (sc.Status == ServiceControllerStatus.Running)
                {
                    sc.ExecuteCommand(command);
                }
            }
        }

        private static int RunUpdateCommand(string[] args, bool asJson)
        {
            if (!IsAdministratorOrSystem())
            {
                Console.Error.WriteLine("ERROR: 'WinAutoRepair.exe update' requires Administrator or SYSTEM.");
                return 5;
            }

            var state = new RegistryStateStore();

            // update --now: the service (SYSTEM) downloads, validates and installs right away
            if (args.Any(a => IsFlag(a, "now") || IsFlag(a, "install")))
            {
                try
                {
                    SelfUpdateManager.RequestManualRun(state);
                    PokeService(WarConstants.ServiceControlCheckUpdate);
                    Console.WriteLine("Immediate update requested from the WinAutoRepair service. Follow it with 'WinAutoRepair.exe status' and the CMTrace log.");
                    return 0;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"Could not signal the WinAutoRepair service: {ex.Message}");
                    return 1;
                }
            }

            // update [--check] [--json]: download and validate only, never install
            EffectivePolicy policy = PolicyLoader.Load();
            var inspector = new WindowsSystemInspector();
            var log = new CmTraceLogger(echoConsole: !asJson);
            log.Configure(policy.Agent.VerboseLogging, readOnly: false);
            SelfUpdateManager manager = WinAutoRepairService.CreateSelfUpdateManager(state, inspector, log);

            using (var cts = new CancellationTokenSource())
            {
                Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
                SelfUpdateResult result = manager.Run(policy, new SelfUpdatePlan { Reason = "ManualCheck", Manual = true }, checkOnly: true, cts.Token);
                if (asJson)
                {
                    Console.WriteLine(SimpleJson.Serialize(result, indented: true));
                }
                else
                {
                    Console.WriteLine($"Installed version : {result.CurrentVersion}");
                    Console.WriteLine($"Source            : {result.Source}");
                    Console.WriteLine($"Result            : {result.Outcome}");
                    if (!string.IsNullOrEmpty(result.AvailableVersion))
                        Console.WriteLine($"Source version    : {result.AvailableVersion}");
                    Console.WriteLine($"Detail            : {result.Detail}");
                }
                // 0 = up to date, 10 = update available, 1 = failure
                return result.Outcome == "UpdateAvailable" ? 10 : result.Outcome == "Failed" ? 1 : 0;
            }
        }

        /// <summary>
        /// Called by the MSI (deferred, SYSTEM) before anything is removed:
        /// WinAutoRepair.exe uninstall-check "[UNINSTALL_PASSWORD]". Exit 0 = allowed, 1 = blocked (rolls back).
        /// </summary>
        private static int RunUninstallCheck(string[] args)
        {
            // The protected policy key is readable only by SYSTEM and Administrators: an unelevated caller would
            // see "not configured" and get a misleading "allowed", so refuse instead.
            if (!IsAdministratorOrSystem())
            {
                Console.Error.WriteLine("ERROR: 'WinAutoRepair.exe uninstall-check' requires Administrator or SYSTEM.");
                return 5;
            }

            string supplied = UninstallGuard.ReadPasswordArgument(Environment.CommandLine, "uninstall-check");

            EffectivePolicy policy = PolicyLoader.Load(); // registry reads never throw; missing values = not configured
            CmTraceLogger log = null;
            try
            {
                log = new CmTraceLogger(echoConsole: false);
                log.Configure(policy.Agent.VerboseLogging, readOnly: false);
            }
            catch { log = null; }

            int rc;
            try { rc = UninstallGuard.Check(policy, supplied, log); }
            catch { rc = UninstallGuard.Check(policy, supplied, null); }
            Console.WriteLine(rc == UninstallGuard.Allowed ? "Uninstall allowed." : "Uninstall blocked by the 'Uninstall protection' policy.");
            return rc;
        }

        private static int RunMsiUninstallCleanup()
        {
            try
            {
                var log = new CmTraceLogger(echoConsole: false);
                log.Configure(false, readOnly: false);
                log.Write("Uninstall", $"WinAutoRepair {WarConstants.Version} removed by Windows Installer. Logs in the Intune logs folder are kept.");
                log.WriteEvent(1021, $"WinAutoRepair {WarConstants.Version} uninstalled (MSI).", EventLogEntryType.Information);

                WindowsToolExecutor.ClearVolumeCacheFlags();
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                {
                    hklm.DeleteSubKeyTree(WarConstants.StateRootKey, throwOnMissingSubKey: false);
                }

                // Packages downloaded by self-update (the Intune logs folder is kept). The folder is under Program Files,
                // so only SYSTEM and Administrators could have written to it.
                string updatesDir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Updates");
                var updates = new System.IO.DirectoryInfo(updatesDir);
                if (updates.Exists && (updates.Attributes & System.IO.FileAttributes.ReparsePoint) == 0)
                {
                    foreach (System.IO.FileInfo msi in updates.GetFiles("*.msi"))
                        if ((msi.Attributes & System.IO.FileAttributes.ReparsePoint) == 0) msi.Delete();
                    if (updates.GetFileSystemInfos().Length == 0) updates.Delete();
                }
            }
            catch { }
            return 0;
        }

        private static void PrintHelp()
        {
            Console.WriteLine($"WinAutoRepair v{WarConstants.Version} - Windows maintenance and repair agent (runs as SYSTEM)");
            Console.WriteLine(WarConstants.ProductUrl);
            Console.WriteLine();
            Console.WriteLine("Usage: WinAutoRepair.exe <command> [options]");
            Console.WriteLine();
            Console.WriteLine("Commands:");
            Console.WriteLine("  status [--json]       Service state, schedule, last run, self-update and log paths.");
            Console.WriteLine("  history [--json]      The last 10 runs with their results.");
            Console.WriteLine("  policy [--json]       Effective policy read from HKLM\\SOFTWARE\\Policies\\WinAutoRepair, and warnings");
            Console.WriteLine("                        about settings that have no effect.");
            Console.WriteLine("  trigger               Ask the service (SYSTEM) to start a cycle now.");
            Console.WriteLine("  run [--force]         Run maintenance in this console (Administrator). --force ignores the");
            Console.WriteLine("                        enable policy and the power conditions. Also: --audit | --repair-only |");
            Console.WriteLine("                        --cleanup-only | --verbose");
            Console.WriteLine("  update [--check]      Check the update source, download and validate the MSI without installing.");
            Console.WriteLine("                        Exit code: 0 = up to date, 10 = update available, 1 = failure. --json.");
            Console.WriteLine("  update --now          Ask the service (SYSTEM) to download, validate and install now.");
            Console.WriteLine("  version               Installed version.");
            Console.WriteLine("  help                  This help.");
        }
    }
}
