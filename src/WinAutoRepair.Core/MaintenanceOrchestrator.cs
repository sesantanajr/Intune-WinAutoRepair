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
        public string LogDirectory { get; set; }
        public string MainLogFile { get; set; }
        public string SummaryJsonFile { get; set; }

        // Autoatualização do agente (v2.1)
        public bool SelfUpdateEnabled { get; set; }
        public string SelfUpdateMode { get; set; } = "-";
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

    /// <summary>
    /// Regras de energia compartilhadas pela manutenção e pela autoatualização.
    /// Retorna null quando liberado ou um motivo ESTÁVEL (sem percentuais variáveis, para não poluir o log a cada 30s).
    /// </summary>
    public static class PowerGate
    {
        public static string Evaluate(SafeguardsPolicy safeguards, PowerSnapshot power)
        {
            if (safeguards == null || power == null || !power.HasBattery || power.OnAcPower)
                return null;

            if (safeguards.RequireAcPower)
                return "dispositivo na bateria e a política exige tomada (AC) — aguardando conexão do carregador";
            if (safeguards.PauseOnBatterySaver && power.BatterySaverOn)
                return "economia de bateria ativa no Windows — aguardando desativação ou conexão à tomada";
            if (safeguards.MinBatteryPercent > 0 && power.BatteryPercent < safeguards.MinBatteryPercent)
                return $"carga da bateria abaixo do mínimo de {safeguards.MinBatteryPercent}% — aguardando recarga ou tomada";
            return null;
        }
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

        public void NotifySystemWakeOrResume()
        {
            _lastWakeUtc = _inspector.UtcNow;
            _log.Write("Service", "Evento de energia detectado (retomada de suspensão/hibernação/Inicialização Rápida).", WarLogSeverity.Verbose);
        }

        public PendingCyclePlan SyncPolicyAndEvaluate(EffectivePolicy policy)
        {
            DateTime utcNow = _inspector.UtcNow;
            DateTime localNow = _inspector.LocalNow;

            _state.SetUtcDate("LastPolicySyncUtc", utcNow);
            _state.SetString("Version", WarConstants.Version);
            _state.SetInt("PolicyEnabled", policy.Agent.Enabled ? 1 : 0);

            string schedFp = policy.GetScheduleFingerprint();
            string prevSchedFp = _state.GetString("ScheduleFingerprint", "");
            if (!string.Equals(schedFp, prevSchedFp, StringComparison.Ordinal))
            {
                // Ao configurar ou alterar o calendário, marca a ocorrência imediatamente anterior como base
                // para não disparar execução retroativa surpresa no instante da mudança de horário.
                DateTime? currentLastOcc = ScheduleCalculator.GetLastOccurrence(policy.Schedule, localNow);
                if (currentLastOcc.HasValue)
                    _state.AdvanceCoveredOccurrence(currentLastOcc.Value.ToUniversalTime());

                _state.SetString("ScheduleFingerprint", schedFp);
                if (!string.IsNullOrEmpty(prevSchedFp))
                    _log.Write("Policy", $"Calendário atualizado em tempo real: {ScheduleCalculator.DescribeSchedule(policy.Schedule)}.");
            }

            string polFp = policy.GetPolicyFingerprint();
            string prevPolFp = _state.GetString("PolicyFingerprint", "");
            if (!string.Equals(polFp, prevPolFp, StringComparison.Ordinal))
            {
                _state.SetString("PolicyFingerprint", polFp);
                _log.Write("Policy", $"Política sincronizada (Agente={(policy.Agent.Enabled ? "Ativo" : "Standby")}, Modo={policy.Agent.OperationMode}, Agendamento={ScheduleCalculator.DescribeSchedule(policy.Schedule)}).");
            }

            // Se outro processo (ex.: 'WinAutoRepair.exe run --force' no console interativo) detém o mutex global agora,
            // não interfere no estado em andamento.
            if (_useGlobalMutex && IsGlobalExecutionMutexHeldByAnotherProcess())
            {
                _log.Write("Service", "Ciclo de manutenção em andamento em processo ativo (mutex global ocupado).", WarLogSeverity.Verbose);
                return null;
            }

            // 1) Recuperação de execução interrompida (reinicialização, desligamento ou queda de energia no meio do ciclo)
            string runState = _state.GetString("RunState", "Idle");
            if (string.Equals(runState, "Running", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(runState, "Interrupted", StringComparison.OrdinalIgnoreCase))
            {
                DateTime? activeStarted = _state.GetUtcDate("ActiveStartedUtc");
                string activeBootId = _state.GetString("ActiveBootId", "");
                bool wasInterruptedByShutdown = string.Equals(runState, "Interrupted", StringComparison.OrdinalIgnoreCase);
                bool bootChanged = (!string.IsNullOrEmpty(activeBootId) && !string.Equals(activeBootId, _inspector.CurrentBootId, StringComparison.Ordinal))
                                   || (activeStarted.HasValue && _inspector.BootTimeUtc > activeStarted.Value);

                bool restarted = wasInterruptedByShutdown || bootChanged;
                int attempts = _state.GetInt("ResumeAttempts", 0);

                if (restarted && policy.Resilience.Enabled && policy.Resilience.ResumeOnInterruption && attempts < policy.Resilience.MaxResumeAttempts)
                {
                    if (!IsBootGraceElapsed(policy.Resilience.BootDelayMinutes, out TimeSpan remaining))
                    {
                        _log.Write("Resilience", $"Retomada pós-reinício aguardando janela de estabilização pós-boot ({FormatUtils.FormatDuration(remaining)} restantes).", WarLogSeverity.Verbose);
                        return null;
                    }

                    int nextAttempt = attempts + 1;
                    AgentOperationMode savedMode = (AgentOperationMode)Math.Max(1, Math.Min(4, _state.GetInt("ActiveMode", (int)policy.Agent.OperationMode)));
                    return new PendingCyclePlan
                    {
                        Reason = "Resume",
                        EffectiveMode = savedMode,
                        ScheduledOccurrenceUtc = _state.GetUtcDate("ActiveOccurrenceUtc"),
                        IsResume = true,
                        ResumeAttemptNumber = nextAttempt
                    };
                }

                // Encerrado sem reboot (falha/timeout abrupto) ou limite de tentativas atingido
                string why = restarted
                    ? (policy.Resilience.Enabled && policy.Resilience.ResumeOnInterruption
                        ? $"interrompida por reinicialização — limite máximo de {policy.Resilience.MaxResumeAttempts} tentativas atingido"
                        : "interrompida por reinicialização — retomada desabilitada na política")
                    : "encerrada inesperadamente sem reinicialização do sistema";

                _log.Write("Resilience", $"Execução anterior {why}. Marcando ciclo como falha para evitar loop.", WarLogSeverity.Error);
                _log.WriteEvent(1002, $"WinAutoRepair: execução anterior {why}.", EventLogEntryType.Error);

                _state.SetString("LastRunResult", restarted ? "Interrupted" : "Failed");
                _state.SetString("LastRunSummary", $"Manutenção {why}.");
                _state.SetUtcDate("LastRunEndUtc", utcNow);
                _state.AdvanceCoveredOccurrence(_state.GetUtcDate("ActiveOccurrenceUtc"));
                _state.ClearActiveCheckpoint();
                _state.SetInt("ResumeAttempts", 0);
                _state.SetString("RunState", "Idle");
                return null;
            }

            // 2) Reparo adiado por reinicialização pendente -> executa assim que o sistema tiver reiniciado
            DateTime? deferredSince = _state.GetUtcDate("DeferredRepairSinceUtc");
            if (deferredSince.HasValue && _inspector.BootTimeUtc > deferredSince.Value)
            {
                if (!IsBootGraceElapsed(policy.Resilience.BootDelayMinutes, out _))
                    return null;

                return new PendingCyclePlan
                {
                    Reason = "DeferredReboot",
                    EffectiveMode = AgentOperationMode.RepairOnly,
                    ScheduledOccurrenceUtc = _state.GetUtcDate("DeferredOccurrenceUtc")
                };
            }

            // 3) Token de execução imediata sob demanda (WAR_OnDemand)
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

            // 4) Gatilho local via CLI / Remediation (WinAutoRepair.exe trigger)
            if (_state.GetInt("PendingServiceTrigger", 0) == 1)
            {
                return new PendingCyclePlan
                {
                    Reason = "ServiceTrigger",
                    EffectiveMode = policy.Agent.OperationMode
                };
            }

            // 5) Calendário regular e recuperação de máquina desligada (CatchUp)
            if (!policy.Agent.Enabled)
                return null;

            DateTime? lastOccLocal = ScheduleCalculator.GetLastOccurrence(policy.Schedule, localNow);
            if (!lastOccLocal.HasValue)
                return null;

            DateTime lastOccUtc = lastOccLocal.Value.ToUniversalTime();
            DateTime? coveredUtc = _state.GetUtcDate("LastCoveredOccurrenceUtc");
            if (coveredUtc.HasValue && coveredUtc.Value >= lastOccUtc)
                return null;

            int jitterMin = ScheduleCalculator.GetDeterministicJitterMinutes(_inspector.MachineName, lastOccLocal.Value, policy.Schedule.RandomJitterMinutes);
            DateTime dueLocal = lastOccLocal.Value.AddMinutes(jitterMin);
            if (localNow < dueLocal)
                return null;

            bool isOnTime = (localNow - dueLocal).TotalMinutes <= 20.0;
            if (!isOnTime)
            {
                if (!policy.Resilience.Enabled || !policy.Resilience.CatchUpIfOff)
                {
                    _log.Write("Schedule", $"Janela agendada de {lastOccLocal.Value:yyyy-MM-dd HH:mm} perdida e recuperação desativada na política. Avançando para o próximo ciclo.", WarLogSeverity.Warning);
                    _state.AdvanceCoveredOccurrence(lastOccUtc);
                    return null;
                }

                if (policy.Resilience.CatchUpMaxAgeDays > 0 &&
                    (localNow - lastOccLocal.Value).TotalDays > policy.Resilience.CatchUpMaxAgeDays)
                {
                    _log.Write("Schedule", $"Janela agendada de {lastOccLocal.Value:yyyy-MM-dd HH:mm} excede a idade máxima de {policy.Resilience.CatchUpMaxAgeDays} dias. Ignorando.", WarLogSeverity.Warning);
                    _state.AdvanceCoveredOccurrence(lastOccUtc);
                    return null;
                }

                if (!IsBootGraceElapsed(policy.Resilience.BootDelayMinutes, out TimeSpan waitLeft))
                {
                    _log.Write("Schedule", $"Recuperação da janela perdida ({lastOccLocal.Value:yyyy-MM-dd HH:mm}) aguardando estabilização pós-boot ({FormatUtils.FormatDuration(waitLeft)} restantes).", WarLogSeverity.Verbose);
                    return null;
                }
            }

            if (policy.MaintenanceWindow.Enabled)
            {
                bool enforceWindow = !isOnTime || !policy.MaintenanceWindow.ApplyToCatchUpOnly;
                if (enforceWindow && !ScheduleCalculator.IsWithinMaintenanceWindow(policy.MaintenanceWindow, localNow))
                {
                    string winMsg = $"fora da janela de manutenção permitida ({policy.MaintenanceWindow.StartHour:00}:00–{policy.MaintenanceWindow.EndHour:00}:00)";
                    RecordDeferral(winMsg, logWarning: false);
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
                try
                {
                    globalMutex = new Mutex(initiallyOwned: false, WarConstants.ExecutionMutexName);
                    try { acquired = globalMutex.WaitOne(0); }
                    catch (AbandonedMutexException) { acquired = true; }
                }
                catch
                {
                    acquired = true; // Fallback caso ambiente restrito não suporte Global\
                }

                if (!acquired)
                {
                    globalMutex?.Dispose();
                    _log.Write("Engine", "Já existe um ciclo de manutenção em execução neste dispositivo.", WarLogSeverity.Warning);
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
            // Pré-verificação de energia (AC / Bateria / Economia de bateria)
            if (!plan.BypassSafeguards)
            {
                PowerSnapshot power = _inspector.GetPowerStatus();
                string powerBlock = PowerGate.Evaluate(policy.Safeguards, power);
                if (powerBlock != null)
                {
                    RecordDeferral(powerBlock, logWarning: true, detail: $"bateria em {power.BatteryPercent}%");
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

            HashSet<string> completedCheckpoints = (plan.IsResume && policy.Resilience.UseStepCheckpoints)
                ? _state.GetCompletedSteps()
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string resumeTag = plan.IsResume ? $" | tentativa de retomada {plan.ResumeAttemptNumber}/{policy.Resilience.MaxResumeAttempts}" : "";
            _log.Write("Engine", $"==== Início da manutenção WinAutoRepair {WarConstants.Version} | motivo: {plan.Reason} | modo: {plan.EffectiveMode}{resumeTag} ====");
            if (plan.ScheduledOccurrenceUtc.HasValue)
                _log.Write("Engine", $"Janela agendada de referência: {plan.ScheduledOccurrenceUtc.Value.ToLocalTime():yyyy-MM-dd HH:mm}");
            _log.WriteEvent(1010, $"WinAutoRepair {WarConstants.Version}: ciclo de manutenção iniciado (motivo: {plan.Reason}, modo: {plan.EffectiveMode}).");

            var steps = new List<StepExecutionResult>();
            IReadOnlyList<string> pendingRebootBefore = _inspector.GetPendingRebootReasons();

            using (var timeoutCts = new CancellationTokenSource(TimeSpan.FromMinutes(Math.Max(30, policy.Safeguards.MaxCycleMinutes))))
            using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(serviceShutdownCt, timeoutCts.Token))
            {
                CancellationToken ct = linkedCts.Token;

                bool auditMode = plan.EffectiveMode == AgentOperationMode.AuditOnly;
                bool wantRepair = plan.EffectiveMode != AgentOperationMode.CleanupOnly && (policy.Dism.Enabled || policy.Sfc.Enabled);
                bool wantCleanup = !auditMode && plan.EffectiveMode != AgentOperationMode.RepairOnly && (policy.Cleanmgr.Enabled || policy.ProfileCleanup.Enabled);

                void RunCleanupGroup()
                {
                    if (!wantCleanup || ct.IsCancellationRequested) return;

                    if (policy.Cleanmgr.Enabled)
                    {
                        ExecuteCheckpointedStep("Cleanmgr", completedCheckpoints, steps, () => _tools.RunCleanmgr(policy, ct));
                    }
                    if (policy.ProfileCleanup.Enabled && !ct.IsCancellationRequested)
                    {
                        ExecuteCheckpointedStep("ProfileCleanup", completedCheckpoints, steps, () => _tools.RunProfileCleanup(policy, ct));
                    }
                }

                void RunRepairGroup()
                {
                    if (!wantRepair || ct.IsCancellationRequested) return;

                    // Verifica reinicialização pendente (exceto se já for o ciclo pós-reboot DeferredReboot ou BypassSafeguards)
                    if (!auditMode &&
                        !plan.BypassSafeguards &&
                        plan.Reason != "DeferredReboot" &&
                        policy.Safeguards.DeferRepairIfRebootPending &&
                        pendingRebootBefore.Count > 0)
                    {
                        string reasonsText = string.Join(", ", pendingRebootBefore);
                        _log.Write("Engine", $"Reinicialização pendente detectada ({reasonsText}). DISM e SFC adiados automaticamente para logo após o próximo boot.", WarLogSeverity.Warning);
                        _state.SetUtcDate("DeferredRepairSinceUtc", _inspector.UtcNow);
                        _state.SetUtcDate("DeferredOccurrenceUtc", plan.ScheduledOccurrenceUtc ?? startUtc);
                        steps.Add(new StepExecutionResult
                        {
                            StepId = "RepairDeferred",
                            DisplayName = "Reparo DISM/SFC",
                            Status = "Deferred",
                            Detail = $"Adiado por reinicialização pendente ({reasonsText})."
                        });
                        return;
                    }

                    // Verifica espaço livre mínimo na unidade do sistema (após eventual limpeza prévia!)
                    if (!auditMode && !plan.BypassSafeguards && policy.Safeguards.MinFreeSpaceGB > 0)
                    {
                        long freeBytes = _inspector.GetSystemDriveFreeBytes();
                        long minBytes = policy.Safeguards.MinFreeSpaceGB * 1024L * 1024L * 1024L;
                        if (freeBytes > 0 && freeBytes < minBytes)
                        {
                            string msg = $"Espaço livre insuficiente na unidade do sistema ({FormatUtils.FormatBytes(freeBytes)}; mínimo exigido: {policy.Safeguards.MinFreeSpaceGB} GB).";
                            _log.Write("Engine", msg, WarLogSeverity.Error);
                            steps.Add(new StepExecutionResult
                            {
                                StepId = "DiskSpaceCheck",
                                DisplayName = "Pré-verificação de espaço",
                                Status = "Failed",
                                Detail = msg
                            });
                            return;
                        }
                    }

                    if (auditMode)
                    {
                        if (policy.Dism.Enabled)
                            ExecuteCheckpointedStep("DISM_ScanHealth", completedCheckpoints, steps, () => _tools.RunDism(policy, "ScanHealth", _log.LogDirectory, ct));
                        if (policy.Sfc.Enabled && !ct.IsCancellationRequested)
                            ExecuteCheckpointedStep("SFC_VerifyOnly", completedCheckpoints, steps, () => _tools.RunSfc(policy, auditOverride: true, _log.LogDirectory, ct));
                        return;
                    }

                    bool dismRestoreRan = false;
                    void RunConfiguredDism()
                    {
                        if (!policy.Dism.Enabled || ct.IsCancellationRequested) return;

                        bool needsOnlineDownload = (policy.Dism.Mode == DismOperationMode.RestoreHealth || policy.Dism.Mode == DismOperationMode.Smart)
                                                   && !policy.Dism.LimitAccess
                                                   && string.IsNullOrWhiteSpace(policy.Dism.RepairSource);

                        if (!plan.BypassSafeguards && needsOnlineDownload && policy.Safeguards.SkipDismOnMeteredNetwork && _inspector.IsMeteredNetwork())
                        {
                            _log.Write("DISM", "Rede tarifada (4G/5G) detectada: executando ScanHealth sem download online de RestoreHealth.", WarLogSeverity.Warning);
                            ExecuteCheckpointedStep("DISM_ScanHealth", completedCheckpoints, steps, () => _tools.RunDism(policy, "ScanHealth", _log.LogDirectory, ct));
                            return;
                        }

                        if (policy.Dism.Mode == DismOperationMode.Smart)
                        {
                            StepExecutionResult scan = ExecuteCheckpointedStep("DISM_ScanHealth", completedCheckpoints, steps, () => _tools.RunDism(policy, "ScanHealth", _log.LogDirectory, ct));
                            if (!ct.IsCancellationRequested && scan != null && (scan.HealthCode == "Repairable" || scan.HealthCode == "Unknown") && scan.Status != "Failed")
                            {
                                ExecuteCheckpointedStep("DISM_RestoreHealth", completedCheckpoints, steps, () => _tools.RunDism(policy, "RestoreHealth", _log.LogDirectory, ct));
                                dismRestoreRan = true;
                            }
                        }
                        else
                        {
                            string op = policy.Dism.Mode switch
                            {
                                DismOperationMode.CheckHealth => "CheckHealth",
                                DismOperationMode.ScanHealth => "ScanHealth",
                                _ => "RestoreHealth"
                            };
                            ExecuteCheckpointedStep("DISM_" + op, completedCheckpoints, steps, () => _tools.RunDism(policy, op, _log.LogDirectory, ct));
                            if (op == "RestoreHealth") dismRestoreRan = true;
                        }
                    }

                    void RunConfiguredSfcWithEscalation()
                    {
                        if (!policy.Sfc.Enabled || ct.IsCancellationRequested) return;
                        StepExecutionResult sfc1 = ExecuteCheckpointedStep("SFC_Pass1", completedCheckpoints, steps, () => _tools.RunSfc(policy, auditOverride: false, _log.LogDirectory, ct));
                        if (!ct.IsCancellationRequested &&
                            sfc1 != null &&
                            policy.Sfc.RetryAfterDism &&
                            policy.Dism.Enabled &&
                            !dismRestoreRan &&
                            (sfc1.HealthCode == "Unrepaired" || sfc1.HealthCode == "CorruptionFound" || sfc1.HealthCode == "Failed"))
                        {
                            _log.Write("Engine", $"SFC reportou '{sfc1.HealthCode}'. Escalonando automaticamente para DISM /RestoreHealth seguido de nova verificação SFC.", WarLogSeverity.Warning);
                            sfc1.Status = "Warning";
                            ExecuteCheckpointedStep("DISM_RestoreHealth_Escalated", completedCheckpoints, steps, () => _tools.RunDism(policy, "RestoreHealth", _log.LogDirectory, ct));
                            dismRestoreRan = true;
                            if (!ct.IsCancellationRequested)
                                ExecuteCheckpointedStep("SFC_Pass2", completedCheckpoints, steps, () => _tools.RunSfc(policy, auditOverride: false, _log.LogDirectory, ct));
                        }
                    }

                    switch (policy.Repair.ExecutionOrder)
                    {
                        case RepairExecutionOrder.AdaptiveSmart:
                            if (policy.Sfc.Enabled)
                                RunConfiguredSfcWithEscalation();
                            else
                                RunConfiguredDism();
                            break;

                        case RepairExecutionOrder.SfcDismCleanup:
                            if (policy.Sfc.Enabled)
                                ExecuteCheckpointedStep("SFC_Pass1", completedCheckpoints, steps, () => _tools.RunSfc(policy, auditOverride: false, _log.LogDirectory, ct));
                            RunConfiguredDism();
                            break;

                        default:
                            RunConfiguredDism();
                            RunConfiguredSfcWithEscalation();
                            break;
                    }

                    // Limpeza periódica de componentes WinSxS (StartComponentCleanup)
                    if (!ct.IsCancellationRequested && !auditMode && policy.WinSxS.Enabled)
                    {
                        bool dueWinSxS = true;
                        if (policy.WinSxS.MinIntervalDays > 0)
                        {
                            DateTime? lastSxS = _state.GetUtcDate("LastWinSxSCleanupUtc");
                            if (lastSxS.HasValue && (_inspector.UtcNow - lastSxS.Value).TotalDays < policy.WinSxS.MinIntervalDays)
                            {
                                dueWinSxS = false;
                                _log.Write("DISM", $"Limpeza WinSxS dentro do intervalo mínimo de {policy.WinSxS.MinIntervalDays} dias — pulando neste ciclo.", WarLogSeverity.Verbose);
                            }
                        }
                        if (dueWinSxS)
                        {
                            StepExecutionResult sxs = ExecuteCheckpointedStep("DISM_WinSxSCleanup", completedCheckpoints, steps, () => _tools.RunDism(policy, "StartComponentCleanup", _log.LogDirectory, ct));
                            if (sxs != null && sxs.Status != "Failed" && sxs.Status != "Interrupted")
                                _state.SetUtcDate("LastWinSxSCleanupUtc", _inspector.UtcNow);
                        }
                    }
                }

                if (policy.Repair.ExecutionOrder == RepairExecutionOrder.CleanupDismSfc ||
                    policy.Repair.ExecutionOrder == RepairExecutionOrder.AdaptiveSmart)
                {
                    RunCleanupGroup();
                    RunRepairGroup();
                }
                else
                {
                    RunRepairGroup();
                    RunCleanupGroup();
                }

                // Verifica se o encerramento ocorreu por desligamento/parada do serviço
                if (serviceShutdownCt.IsCancellationRequested)
                {
                    string currentStep = _state.GetString("CurrentStep", "ciclo ativo");
                    _state.SetString("RunState", "Interrupted");
                    string msg = $"Desligamento/reinicialização do sistema detectado durante '{currentStep}'. Checkpoint salvo ({_state.GetCompletedSteps().Count} etapa(s) concluída(s)) para retomada automática no próximo boot.";
                    _log.Write("Resilience", msg, WarLogSeverity.Warning);
                    _log.WriteEvent(1011, "WinAutoRepair: " + msg, EventLogEntryType.Warning);
                    return 0;
                }

                if (timeoutCts.IsCancellationRequested)
                {
                    steps.Add(new StepExecutionResult
                    {
                        StepId = "CycleTimeout",
                        DisplayName = "Tempo limite global",
                        Status = "Failed",
                        Detail = $"Tempo máximo global do ciclo ({policy.Safeguards.MaxCycleMinutes} min) atingido."
                    });
                }
            }

            cycleSw.Stop();
            TimeSpan totalDuration = cycleSw.Elapsed;
            DateTime endUtc = _inspector.UtcNow;

            if (steps.Count == 0)
            {
                _log.Write("Engine", "Nenhuma ferramenta habilitada para o modo selecionado.", WarLogSeverity.Warning);
            }

            string overall = steps.Any(s => s.Status == "Failed")
                ? "Failed"
                : steps.Any(s => s.Status == "Warning" || s.Status == "Deferred")
                    ? "Warning"
                    : "Success";

            long totalFreed = steps.Sum(s => s.FreedBytes);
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
            _log.Write("Engine", "Resumo: " + summary, endSev);
            if (totalFreed > 0)
                _log.Write("Engine", $"Espaço total liberado: {FormatUtils.FormatBytes(totalFreed)}");
            _log.Write("Engine", $"==== Manutenção concluída: {overall} | duração {FormatUtils.FormatDuration(totalDuration)}{(rebootRequired ? " | reinicialização necessária" : "")} ====", endSev);

            int evId = overall == "Failed" ? 1002 : overall == "Warning" ? 1001 : 1000;
            EventLogEntryType evType = overall == "Failed" ? EventLogEntryType.Error : overall == "Warning" ? EventLogEntryType.Warning : EventLogEntryType.Information;
            string stepDetails = string.Join(Environment.NewLine, steps.Select(s => $"- {s.DisplayName}: {s.Status}. {s.Detail}"));
            _log.WriteEvent(
                evId,
                $"WinAutoRepair {WarConstants.Version}: manutenção concluída — {overall} (motivo: {plan.Reason}, duração: {FormatUtils.FormatDuration(totalDuration)}).{Environment.NewLine}{stepDetails}{Environment.NewLine}Espaço liberado: {FormatUtils.FormatBytes(totalFreed)}{Environment.NewLine}Log: {_log.MainLogPath}",
                evType);

            if (policy.Logging.ExportJsonSummary)
            {
                ExportSummaryJson(policy, plan, steps, startUtc, endUtc, totalDuration, overall, summary, totalFreed, rebootRequired);
            }

            // Sinaliza conclusão atômica no registro após todos os arquivos e eventos terem sido gravados
            _state.SetUtcDate("LastRunEndUtc", endUtc);
            _state.SetString("RunState", "Idle");

            if (rebootRequired)
                _tools.HandleRebootPolicy(policy, _inspector);

            return overall == "Failed" ? 1 : 0;
        }

        private StepExecutionResult ExecuteCheckpointedStep(
            string stepId,
            HashSet<string> completedCheckpoints,
            List<StepExecutionResult> results,
            Func<StepExecutionResult> action)
        {
            if (completedCheckpoints.Contains(stepId))
            {
                _log.Write("Checkpoint", $"Etapa '{stepId}' já concluída antes da interrupção — reutilizando checkpoint.");
                var cached = new StepExecutionResult
                {
                    StepId = stepId,
                    DisplayName = stepId + " (checkpoint)",
                    Status = "Success",
                    Detail = "Já concluída antes da reinicialização."
                };
                results.Add(cached);
                return cached;
            }

            _state.SetString("CurrentStep", stepId);
            StepExecutionResult step = action();
            if (step != null)
            {
                results.Add(step);
                if (step.Status != "Interrupted" && step.Status != "Failed")
                    _state.AddCompletedStep(stepId);
            }
            return step;
        }

        private bool IsBootGraceElapsed(int bootDelayMinutes, out TimeSpan remaining)
        {
            DateTime anchor = _inspector.BootTimeUtc > _lastWakeUtc ? _inspector.BootTimeUtc : _lastWakeUtc;
            DateTime readyAt = anchor.AddMinutes(Math.Max(0, bootDelayMinutes));
            remaining = readyAt - _inspector.UtcNow;
            return remaining <= TimeSpan.Zero;
        }

        private void RecordDeferral(string reason, bool logWarning, string detail = null)
        {
            string prev = _state.GetString("LastDeferredReason", "");
            string stamped = $"{_inspector.LocalNow:yyyy-MM-dd HH:mm} - {reason}";
            _state.SetString("LastDeferredReason", stamped);

            // Evita spam no log principal a cada batimento de 30s quando a razão permanece idêntica
            if (!prev.EndsWith(reason, StringComparison.Ordinal))
            {
                string extra = string.IsNullOrEmpty(detail) ? "" : $" ({detail})";
                _log.Write("Safeguards", $"Manutenção adiada: {reason}{extra}. O serviço iniciará automaticamente assim que a condição for atendida.", logWarning ? WarLogSeverity.Warning : WarLogSeverity.Info);
                if (logWarning)
                    _log.WriteEvent(1003, $"WinAutoRepair: manutenção adiada — {reason}.", EventLogEntryType.Warning);
            }
        }

        private static string BuildSummaryLine(IReadOnlyList<StepExecutionResult> steps)
        {
            if (steps == null || steps.Count == 0)
                return "Nenhuma etapa executada";

            var parts = new List<string>(steps.Count);
            foreach (StepExecutionResult s in steps)
            {
                string val = s.Status;
                if (!string.IsNullOrEmpty(s.HealthCode))
                    val = s.Status == "Success" || s.Status == "Warning" ? $"{s.Status}/{s.HealthCode}" : s.HealthCode;
                else if (s.FreedBytes > 0 || s.StepId == "Cleanmgr" || s.StepId == "ProfileCleanup")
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
                    ["schemaVersion"] = "2.0",
                    ["generatedUtc"] = FormatUtils.ToIsoUtc(endUtc),
                    ["computerName"] = _inspector.MachineName,
                    ["osVersion"] = Environment.OSVersion.VersionString,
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
                    ["status"] = BuildStatusReport(policy, forceIdleState: true, overrideLastEndUtc: endUtc)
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
                _log.Write("Engine", $"Não foi possível gravar {WarConstants.SummaryJsonFileName}: {ex.Message}", WarLogSeverity.Verbose);
            }
        }

        public AgentStatusReport BuildStatusReport(EffectivePolicy policy, bool forceIdleState = false, DateTime? overrideLastEndUtc = null)
        {
            string fmtLocal(DateTime? utc) => utc.HasValue ? utc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "-";

            DateTime? nextLocal = policy.Agent.Enabled
                ? ScheduleCalculator.GetNextOccurrence(policy.Schedule, _inspector.LocalNow)
                : null;
            // Exibe o horário real (com a dispersão determinística deste dispositivo), não só o nominal
            if (nextLocal.HasValue)
                nextLocal = nextLocal.Value.AddMinutes(ScheduleCalculator.GetDeterministicJitterMinutes(_inspector.MachineName, nextLocal.Value, policy.Schedule.RandomJitterMinutes));

            long freed = _state.GetLong("LastRunFreedBytes", 0);
            string svcStatus = QueryWindowsServiceStatus();
            DateTime? endUtc = overrideLastEndUtc ?? _state.GetUtcDate("LastRunEndUtc");

            return new AgentStatusReport
            {
                Version = WarConstants.Version,
                ServiceName = WarConstants.ServiceName,
                ServiceStatus = svcStatus,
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
                LogDirectory = _log.LogDirectory,
                MainLogFile = _log.MainLogPath,
                SummaryJsonFile = Path.Combine(_log.LogDirectory, WarConstants.SummaryJsonFileName)
            };
        }

        public static bool IsGlobalExecutionMutexHeldByAnotherProcess()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return false;

            Mutex existing = null;
            try
            {
                if (!Mutex.TryOpenExisting(WarConstants.ExecutionMutexName, out existing))
                    return false;

                bool acquired = false;
                try
                {
                    acquired = existing.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }

                if (acquired)
                {
                    try { existing.ReleaseMutex(); } catch { }
                    return false;
                }
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                existing?.Dispose();
            }
        }

        public static string QueryWindowsServiceStatus()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return "NotApplicable";
            try
            {
                using (var sc = new ServiceController(WarConstants.ServiceName))
                {
                    return sc.Status.ToString();
                }
            }
            catch
            {
                return "NotInstalled";
            }
        }
    }
}
