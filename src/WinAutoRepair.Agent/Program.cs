using System;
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

                case "policy":
                    return RunPolicyCommand(asJson: jsonFlag);

                case "run":
                    return RunInteractiveMaintenance(args, forceFlag);

                case "trigger":
                    return TriggerRunningService();

                case "update":
                    return RunUpdateCommand(args, jsonFlag);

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
                    Console.Error.WriteLine($"Comando desconhecido: '{args[0]}'. Use 'WinAutoRepair.exe help'.");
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
            log.Configure(policy.Logging, readOnly: true);

            var orchestrator = new MaintenanceOrchestrator(state, inspector, new WindowsToolExecutor(log, inspector), log);
            AgentStatusReport report = orchestrator.BuildStatusReport(policy);
            WinAutoRepairService.CreateSelfUpdateManager(state, inspector, log).FillStatus(report, policy);

            if (asJson)
            {
                Console.WriteLine(SimpleJson.Serialize(report, indented: true));
                return 0;
            }

            Console.WriteLine($"WinAutoRepair Maintenance Agent v{report.Version}");
            Console.WriteLine(new string('─', 72));
            Console.WriteLine($"  Serviço Windows         : {report.ServiceName} ({report.ServiceStatus})");
            Console.WriteLine($"  Política Habilitada     : {(report.AgentEnabled ? "Sim (Ativo)" : "Não (Standby)")}");
            Console.WriteLine($"  Modo de Operação        : {report.OperationMode}");
            Console.WriteLine($"  Calendário              : {report.Schedule}");
            Console.WriteLine($"  Próxima Execução        : {report.NextScheduledRun}");
            Console.WriteLine($"  Estado Atual            : {report.RunState}{(report.CurrentStep != "-" ? $" ({report.CurrentStep})" : "")}");
            Console.WriteLine($"  Última Execução         : {report.LastRunStart} -> {report.LastRunEnd}");
            Console.WriteLine($"  Último Motivo           : {report.LastRunReason}");
            Console.WriteLine($"  Último Resultado        : {report.LastRunResult}");
            Console.WriteLine($"  Último Resumo           : {report.LastRunSummary}");
            Console.WriteLine($"  Espaço Liberado         : {report.LastRunFreedFormatted}");
            Console.WriteLine($"  Último Sucesso          : {report.LastSuccess}");
            Console.WriteLine($"  Última Janela Coberta   : {report.LastCoveredOccurrence}");
            Console.WriteLine($"  Última Sinc. Política   : {report.LastPolicySync}");
            Console.WriteLine($"  Adiamento Ativo         : {report.LastDeferredReason}");
            Console.WriteLine($"  Reboot Pendente no SO   : {(string.IsNullOrEmpty(report.PendingSystemReboot) ? "Nenhum" : report.PendingSystemReboot)}");
            Console.WriteLine($"  Log CMTrace (IME)       : {report.MainLogFile}");
            Console.WriteLine($"  Resumo JSON (IME)       : {report.SummaryJsonFile}");
            Console.WriteLine(new string('─', 72));
            Console.WriteLine($"  Autoatualização         : {(report.SelfUpdateEnabled ? $"Ativa ({report.SelfUpdateMode})" : "Desativada")}");
            if (report.SelfUpdateEnabled)
            {
                Console.WriteLine($"  Origem                  : {report.SelfUpdateSource}");
                Console.WriteLine($"  Agenda                  : {report.SelfUpdateSchedule}");
                Console.WriteLine($"  Próxima Verificação     : {report.SelfUpdateNextCheck}");
            }
            Console.WriteLine($"  Última Verificação      : {report.SelfUpdateLastCheck} ({report.SelfUpdateLastResult})");
            Console.WriteLine($"  Detalhe                 : {report.SelfUpdateLastDetail}");
            if (report.SelfUpdateAvailableVersion != "-")
                Console.WriteLine($"  Versão Disponível       : {report.SelfUpdateAvailableVersion}");
            if (report.SelfUpdateInProgress != "-")
                Console.WriteLine($"  Instalando Versão       : {report.SelfUpdateInProgress}");
            if (report.SelfUpdateDeferredReason != "-")
                Console.WriteLine($"  Adiamento (atualização) : {report.SelfUpdateDeferredReason}");
            return 0;
        }

        private static int RunPolicyCommand(bool asJson)
        {
            EffectivePolicy policy = PolicyLoader.Load();
            if (asJson)
            {
                Console.WriteLine(SimpleJson.Serialize(policy, indented: true));
                return 0;
            }

            Console.WriteLine($"Política Efetiva — HKLM\\{WarConstants.PolicyRootKey}");
            Console.WriteLine(new string('─', 72));
            Console.WriteLine(SimpleJson.Serialize(policy, indented: true));
            return 0;
        }

        private static int RunInteractiveMaintenance(string[] args, bool force)
        {
            if (!IsAdministratorOrSystem())
            {
                Console.Error.WriteLine("ERRO: 'WinAutoRepair.exe run' exige privilégios de Administrador ou SYSTEM.");
                return 5;
            }

            EffectivePolicy policy = PolicyLoader.Load();
            AgentOperationMode mode = policy.Agent.OperationMode;
            if (args.Any(a => IsFlag(a, "audit"))) mode = AgentOperationMode.AuditOnly;
            else if (args.Any(a => IsFlag(a, "cleanup-only"))) mode = AgentOperationMode.CleanupOnly;
            else if (args.Any(a => IsFlag(a, "repair-only"))) mode = AgentOperationMode.RepairOnly;

            if (!policy.Agent.Enabled && !force)
            {
                Console.Error.WriteLine("A política 'Habilitar o agente WinAutoRepair' está desativada. Use '--force' para executar manualmente.");
                return 1;
            }

            var state = new RegistryStateStore();
            var inspector = new WindowsSystemInspector();
            var log = new CmTraceLogger(echoConsole: true);
            log.Configure(policy.Logging, readOnly: false);

            var tools = new WindowsToolExecutor(log, inspector);
            var orchestrator = new MaintenanceOrchestrator(state, inspector, tools, log, useGlobalMutex: true);

            using (var cts = new CancellationTokenSource())
            {
                Console.CancelKeyPress += (_, e) =>
                {
                    e.Cancel = true;
                    Console.WriteLine("Cancelando ciclo de manutenção com segurança...");
                    cts.Cancel();
                };

                var plan = new PendingCyclePlan
                {
                    Reason = "Manual",
                    EffectiveMode = mode,
                    BypassSafeguards = force
                };

                return orchestrator.ExecuteCycle(policy, plan, cts.Token);
            }
        }

        private static int TriggerRunningService()
        {
            if (!IsAdministratorOrSystem())
            {
                Console.Error.WriteLine("ERRO: 'WinAutoRepair.exe trigger' exige privilégios de Administrador ou SYSTEM.");
                return 5;
            }

            try
            {
                var state = new RegistryStateStore();
                state.SetInt("PendingServiceTrigger", 1);

                using (var sc = new ServiceController(WarConstants.ServiceName))
                {
                    if (sc.Status == ServiceControllerStatus.Stopped)
                    {
                        sc.Start();
                        sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(15));
                    }
                    else if (sc.Status == ServiceControllerStatus.Running)
                    {
                        sc.ExecuteCommand(WarConstants.ServiceControlTriggerNow);
                    }
                }
                Console.WriteLine("Ciclo de manutenção disparado com sucesso no serviço WinAutoRepair (Sessão 0 / SYSTEM).");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Falha ao acionar o serviço WinAutoRepair: {ex.Message}");
                return 1;
            }
        }

        private static int RunUpdateCommand(string[] args, bool asJson)
        {
            if (!IsAdministratorOrSystem())
            {
                Console.Error.WriteLine("ERRO: 'WinAutoRepair.exe update' exige privilégios de Administrador ou SYSTEM.");
                return 5;
            }

            var state = new RegistryStateStore();

            // update --now: o serviço (SYSTEM) baixa, valida e instala imediatamente, usando a política de autoatualização
            if (args.Any(a => IsFlag(a, "now") || IsFlag(a, "install")))
            {
                try
                {
                    SelfUpdateManager.RequestManualRun(state);
                    using (var sc = new ServiceController(WarConstants.ServiceName))
                    {
                        if (sc.Status == ServiceControllerStatus.Stopped)
                        {
                            sc.Start();
                            sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(15));
                        }
                        else if (sc.Status == ServiceControllerStatus.Running)
                        {
                            sc.ExecuteCommand(WarConstants.ServiceControlCheckUpdate);
                        }
                    }
                    Console.WriteLine("Atualização imediata solicitada ao serviço WinAutoRepair. Acompanhe com 'WinAutoRepair.exe status' e no log CMTrace.");
                    return 0;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"Falha ao acionar o serviço WinAutoRepair: {ex.Message}");
                    return 1;
                }
            }

            // update [--check] [--json]: somente verifica (baixa e valida o pacote, sem instalar)
            EffectivePolicy policy = PolicyLoader.Load();
            var inspector = new WindowsSystemInspector();
            var log = new CmTraceLogger(echoConsole: !asJson);
            log.Configure(policy.Logging, readOnly: false);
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
                    Console.WriteLine($"Versão instalada : {result.CurrentVersion}");
                    Console.WriteLine($"Origem           : {result.Source}");
                    Console.WriteLine($"Resultado        : {result.Outcome}");
                    if (!string.IsNullOrEmpty(result.AvailableVersion))
                        Console.WriteLine($"Versão na origem : {result.AvailableVersion}");
                    Console.WriteLine($"Detalhe          : {result.Detail}");
                }
                // 0 = atualizado, 10 = atualização disponível, 1 = falha
                return result.Outcome == "UpdateAvailable" ? 10 : result.Outcome == "Failed" ? 1 : 0;
            }
        }

        private static int RunMsiUninstallCleanup()
        {
            try
            {
                EffectivePolicy policy = PolicyLoader.Load();
                var log = new CmTraceLogger(echoConsole: false);
                log.Configure(policy.Logging, readOnly: false);
                log.Write("Uninstall", $"Removendo WinAutoRepair {WarConstants.Version} via Windows Installer (MSI). Os logs na pasta do Intune foram preservados.");
                log.WriteEvent(1021, $"WinAutoRepair {WarConstants.Version} desinstalado via MSI.", EventLogEntryType.Information);

                WindowsToolExecutor.ClearVolumeCacheFlags();
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                {
                    hklm.DeleteSubKeyTree(WarConstants.StateRootKey, throwOnMissingSubKey: false);
                }

                // Pacotes baixados pela autoatualização (a pasta de logs do Intune é preservada)
                string dataDir = Environment.ExpandEnvironmentVariables(WarConstants.ProductDataDir);
                if (System.IO.Directory.Exists(dataDir))
                    System.IO.Directory.Delete(dataDir, recursive: true);
            }
            catch { }
            return 0;
        }

        private static void PrintHelp()
        {
            Console.WriteLine($"WinAutoRepair v{WarConstants.Version} — Agente Nativo de Manutenção e Reparo do Windows (SYSTEM)");
            Console.WriteLine("https://github.com/sesantanajr/Intune-WinAutoRepair");
            Console.WriteLine();
            Console.WriteLine("Uso: WinAutoRepair.exe <comando> [opções]");
            Console.WriteLine();
            Console.WriteLine("Comandos:");
            Console.WriteLine("  status [--json]       Exibe o estado do serviço, calendário, última execução e logs.");
            Console.WriteLine("  policy [--json]       Exibe a política efetiva lida de HKLM\\SOFTWARE\\Policies\\WinAutoRepair.");
            Console.WriteLine("  trigger               Sinaliza o serviço WinAutoRepair (SYSTEM) para iniciar um ciclo imediato.");
            Console.WriteLine("  run [--force]         Executa a manutenção interativamente no console atual (requer Admin).");
            Console.WriteLine("                        Opções extras: --audit | --repair-only | --cleanup-only");
            Console.WriteLine("  update [--check]      Verifica a origem configurada (GitHub/HTTPS/UNC), baixa e valida o MSI sem instalar.");
            Console.WriteLine("                        Código de saída: 0 = atualizado, 10 = atualização disponível, 1 = falha. --json disponível.");
            Console.WriteLine("  update --now          Pede ao serviço (SYSTEM) para baixar, validar e instalar a atualização agora.");
            Console.WriteLine("  version               Exibe a versão instalada.");
            Console.WriteLine("  help                  Exibe esta ajuda.");
        }
    }
}
