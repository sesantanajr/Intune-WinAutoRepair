using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace WinAutoRepair.Core
{
    public sealed class PowerSnapshot
    {
        public bool HasBattery { get; set; }
        public bool OnAcPower { get; set; } = true;
        public int BatteryPercent { get; set; } = 100;
        public bool BatterySaverOn { get; set; }
    }

    public sealed class ProcessRunResult
    {
        public int ExitCode { get; set; } = -1;
        public bool TimedOut { get; set; }
        public bool Cancelled { get; set; }
        public IReadOnlyList<string> OutputLines { get; set; } = Array.Empty<string>();
        public TimeSpan Duration { get; set; }
        public string LaunchError { get; set; }
    }

    public sealed class StepExecutionResult
    {
        public string StepId { get; set; }
        public string DisplayName { get; set; }
        public string Status { get; set; } = "Success"; // Success, Warning, Failed, Skipped, Deferred
        public int ExitCode { get; set; }
        public string Detail { get; set; } = string.Empty;
        public string HealthCode { get; set; } = string.Empty; // Healthy, Repairable, Repaired, NoViolations, Unrepaired, etc.
        public long FreedBytes { get; set; }
        public bool RebootRequired { get; set; }
        public TimeSpan Duration { get; set; }
    }

    public interface ISystemInspector
    {
        string MachineName { get; }
        DateTime UtcNow { get; }
        DateTime LocalNow { get; }
        DateTime BootTimeUtc { get; }
        string CurrentBootId { get; }
        PowerSnapshot GetPowerStatus();
        bool IsMeteredNetwork();
        long GetSystemDriveFreeBytes();
        IReadOnlyList<string> GetPendingRebootReasons();
        bool IsInteractiveUserSignedIn();
    }

    public sealed class WindowsSystemInspector : ISystemInspector
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public int BatteryLifeTime;
            public int BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS sps);

        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        public string MachineName => Environment.MachineName;
        public DateTime UtcNow => DateTime.UtcNow;
        public DateTime LocalNow => DateTime.Now;

        public DateTime BootTimeUtc
        {
            get
            {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    ulong uptimeMs = GetTickCount64();
                    return DateTime.UtcNow.AddMilliseconds(-(double)uptimeMs);
                }
                return DateTime.UtcNow.AddHours(-1);
            }
        }

        public string CurrentBootId
        {
            get
            {
                // Arredonda o horário de boot para janelas de 30s para estabilidade contra jitter de relógio
                long epochSec = (long)(BootTimeUtc - new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                long bucket = epochSec / 30;
                return bucket.ToString(CultureInfo.InvariantCulture);
            }
        }

        public PowerSnapshot GetPowerStatus()
        {
            var snap = new PowerSnapshot { HasBattery = false, OnAcPower = true, BatteryPercent = 100 };
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return snap;

            try
            {
                if (GetSystemPowerStatus(out SYSTEM_POWER_STATUS sps))
                {
                    // BatteryFlag: 128 = No system battery, 255 = Unknown
                    bool hasBat = sps.BatteryFlag != 128 && sps.BatteryFlag != 255;
                    snap.HasBattery = hasBat;
                    if (hasBat)
                    {
                        snap.OnAcPower = sps.ACLineStatus != 0; // 1=Online, 255=Unknown->assume AC
                        snap.BatteryPercent = sps.BatteryLifePercent <= 100 ? sps.BatteryLifePercent : 100;
                    }
                    // SystemStatusFlag: 1 = Economia de bateria (Battery Saver / Energy Saver) ativa
                    snap.BatterySaverOn = sps.SystemStatusFlag == 1;
                }
            }
            catch { }
            return snap;
        }

        public bool IsMeteredNetwork()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return false;

            // 1) Custo da conexão segundo o Windows (Network List Manager): cobre Wi-Fi/Ethernet marcados como
            //    "conexão limitada", hotspot do celular, roaming e limite de dados — o mesmo sinal usado pelo Windows Update.
            bool? nlm = NetworkCostProbe.IsMetered();
            if (nlm.HasValue)
                return nlm.Value;

            // 2) Fallback: interfaces WWAN (banda larga móvel) ativas
            try
            {
                foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up)
                        continue;
                    // Interfaces WWAN (243/244 = 3GPP/CDMA mobile broadband) são tarifadas por padrão
                    int typeCode = (int)ni.NetworkInterfaceType;
                    if (typeCode == 243 || typeCode == 244)
                        return true;
                }
            }
            catch { }
            return false;
        }

        public long GetSystemDriveFreeBytes()
        {
            try
            {
                string sysDrive = Environment.GetEnvironmentVariable("SystemDrive");
                if (string.IsNullOrWhiteSpace(sysDrive))
                    sysDrive = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
                if (!sysDrive.EndsWith("\\", StringComparison.Ordinal))
                    sysDrive += "\\";

                var di = new DriveInfo(sysDrive);
                return di.IsReady ? di.AvailableFreeSpace : 0L;
            }
            catch
            {
                return 0L;
            }
        }

        public IReadOnlyList<string> GetPendingRebootReasons()
        {
            var reasons = new List<string>(2);
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return reasons;

            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                {
                    using (RegistryKey cbs = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending"))
                    {
                        if (cbs != null) reasons.Add("CBS");
                    }
                    using (RegistryKey wu = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"))
                    {
                        if (wu != null) reasons.Add("WindowsUpdate");
                    }
                }
            }
            catch { }
            return reasons;
        }

        public bool IsInteractiveUserSignedIn()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return false;
            try
            {
                return Process.GetProcessesByName("explorer").Length > 0;
            }
            catch
            {
                return true;
            }
        }
    }

    /// <summary>
    /// Consulta INetworkCostManager (netprofm) para obter o custo agregado da conectividade da máquina.
    /// Retorna null quando a API não está disponível (Server Core sem NLM, contexto restrito etc.).
    /// </summary>
    internal static class NetworkCostProbe
    {
        private const uint NLM_CONNECTION_COST_FIXED = 0x2;
        private const uint NLM_CONNECTION_COST_VARIABLE = 0x4;
        private const uint NLM_CONNECTION_COST_OVERDATALIMIT = 0x10000;
        private const uint NLM_CONNECTION_COST_ROAMING = 0x40000;

        [ComImport]
        [Guid("DCB00008-570F-4A9B-8D69-199FDBA5723B")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface INetworkCostManager
        {
            [PreserveSig]
            int GetCost(out uint pCost, IntPtr pDestIPAddr);
        }

        public static bool? IsMetered()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return null;

            object instance = null;
            try
            {
                Type t = Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"), throwOnError: false);
                if (t == null) return null;
                instance = Activator.CreateInstance(t);
                if (!(instance is INetworkCostManager mgr)) return null;
                if (mgr.GetCost(out uint cost, IntPtr.Zero) != 0) return null;
                const uint meteredMask = NLM_CONNECTION_COST_FIXED | NLM_CONNECTION_COST_VARIABLE |
                                         NLM_CONNECTION_COST_OVERDATALIMIT | NLM_CONNECTION_COST_ROAMING;
                return (cost & meteredMask) != 0;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (instance != null && Marshal.IsComObject(instance))
                {
                    try { Marshal.ReleaseComObject(instance); } catch { }
                }
            }
        }
    }

    public static class ProcessOutputDecoder
    {
        private static readonly Regex DismProgressBar = new Regex(@"^\s*\[[=\s\d\.,%]*\]\s*", RegexOptions.Compiled);
        private static readonly Regex PercentLine = new Regex(@"\d{1,3}(?:[\.,]\d+)?\s?%", RegexOptions.Compiled);

        public static IReadOnlyList<string> DecodeToolOutput(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
                return Array.Empty<string>();

            bool isUtf16Le = false;
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                isUtf16Le = true;
            }
            else
            {
                int sample = Math.Min(bytes.Length, 2000);
                int zeros = 0;
                for (int i = 1; i < sample; i += 2)
                {
                    if (bytes[i] == 0) zeros++;
                }
                if (sample > 4 && zeros > (sample / 2) * 0.30)
                    isUtf16Le = true;
            }

            string text;
            if (isUtf16Le)
            {
                text = Encoding.Unicode.GetString(bytes);
            }
            else
            {
                Encoding enc = Encoding.UTF8;
                try
                {
                    int oemCp = CultureInfo.CurrentCulture.TextInfo.OEMCodePage;
                    if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                        enc = Encoding.GetEncoding(oemCp);
                }
                catch
                {
                    enc = Encoding.UTF8;
                }
                text = enc.GetString(bytes);
            }

            text = text.Replace("\uFEFF", string.Empty).Replace("\0", string.Empty);
            var lines = new List<string>();
            string prev = null;

            foreach (string rawLine in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string cleaned = DismProgressBar.Replace(rawLine, string.Empty).Trim();
                if (string.IsNullOrEmpty(cleaned)) continue;
                if (cleaned.Length < 85 && PercentLine.IsMatch(cleaned)) continue;
                if (string.Equals(cleaned, prev, StringComparison.Ordinal)) continue;
                lines.Add(cleaned);
                prev = cleaned;
            }

            return lines;
        }
    }

    public static class SfcClassifier
    {
        public static string Classify(IReadOnlyList<string> consoleOutput, IReadOnlyList<string> cbsSrLines)
        {
            string outText = consoleOutput != null ? string.Join(" ", consoleOutput) : string.Empty;

            if (Regex.IsMatch(outText, @"did not find any integrity violations|n[ãa]o encontrou nenhuma viola", RegexOptions.IgnoreCase))
                return "NoViolations";
            if (Regex.IsMatch(outText, @"unable to fix some|n[ãa]o p[ôo]de (corrigir|reparar) alguns|n[ãa]o foi poss[íi]vel (corrigir|reparar) alguns", RegexOptions.IgnoreCase))
                return "Unrepaired";
            if (Regex.IsMatch(outText, @"successfully repaired|os reparou com [êe]xito|reparou-os com [êe]xito|reparados com [êe]xito", RegexOptions.IgnoreCase))
                return "Repaired";
            if (Regex.IsMatch(outText, @"system repair pending|reparo do sistema pendente|reparo pendente", RegexOptions.IgnoreCase))
                return "PendingReboot";
            if (Regex.IsMatch(outText, @"found integrity violations|encontrou viola[çc][õo]es de integridade", RegexOptions.IgnoreCase))
                return "CorruptionFound";
            if (Regex.IsMatch(outText, @"could not perform the requested operation|n[ãa]o p[ôo]de executar a opera[çc][ãa]o|could not start the repair service", RegexOptions.IgnoreCase))
                return "Failed";

            string sr = cbsSrLines != null ? string.Join("\n", cbsSrLines) : string.Empty;
            if (!string.IsNullOrWhiteSpace(sr))
            {
                if (Regex.IsMatch(sr, @"Could not reproject corrupted file|Cannot repair corrupted file|could not be repaired", RegexOptions.IgnoreCase))
                    return "Unrepaired";
                if (Regex.IsMatch(sr, @"Repaired file|Repairing corrupted file", RegexOptions.IgnoreCase))
                    return "Repaired";
                if (Regex.IsMatch(sr, @"Verify complete", RegexOptions.IgnoreCase))
                    return "NoViolations";
            }

            return "Unknown";
        }
    }

    public interface IToolExecutor
    {
        StepExecutionResult RunDism(EffectivePolicy policy, string operation, string logDir, CancellationToken ct);
        StepExecutionResult RunSfc(EffectivePolicy policy, bool auditOverride, string logDir, CancellationToken ct);
        StepExecutionResult RunCleanmgr(EffectivePolicy policy, CancellationToken ct);
        StepExecutionResult RunProfileCleanup(EffectivePolicy policy, CancellationToken ct);
        void HandleRebootPolicy(EffectivePolicy policy, ISystemInspector inspector);
    }

    public sealed class WindowsToolExecutor : IToolExecutor
    {
        private readonly IWarLogger _log;
        private readonly ISystemInspector _inspector;

        public WindowsToolExecutor(IWarLogger log, ISystemInspector inspector)
        {
            _log = log;
            _inspector = inspector;
        }

        private static string GetSystem32Exe(string exeName)
        {
            string sysRoot = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
            return Path.Combine(sysRoot, "System32", exeName);
        }

        public static ProcessRunResult ExecuteProcess(
            string filePath,
            string arguments,
            int timeoutMinutes,
            CpuPriorityMode priority,
            CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            var res = new ProcessRunResult();

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = filePath,
                    Arguments = arguments ?? string.Empty,
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };

                using (var proc = new Process { StartInfo = psi })
                using (var outMs = new MemoryStream())
                using (var errMs = new MemoryStream())
                {
                    proc.Start();
                    ApplyPriority(proc, priority);

                    Thread outReader = new Thread(() => CopyStreamSafe(proc.StandardOutput.BaseStream, outMs)) { IsBackground = true };
                    Thread errReader = new Thread(() => CopyStreamSafe(proc.StandardError.BaseStream, errMs)) { IsBackground = true };
                    outReader.Start();
                    errReader.Start();

                    long deadlineMs = Math.Max(1, timeoutMinutes) * 60_000L;
                    while (!proc.WaitForExit(250))
                    {
                        if (ct.IsCancellationRequested)
                        {
                            res.Cancelled = true;
                            KillProcessTree(proc.Id);
                            break;
                        }
                        if (sw.ElapsedMilliseconds >= deadlineMs)
                        {
                            res.TimedOut = true;
                            KillProcessTree(proc.Id);
                            break;
                        }
                    }

                    if (!res.Cancelled && !res.TimedOut)
                    {
                        proc.WaitForExit();
                        res.ExitCode = proc.ExitCode;
                    }

                    outReader.Join(3000);
                    errReader.Join(3000);

                    var combined = new List<string>();
                    combined.AddRange(ProcessOutputDecoder.DecodeToolOutput(outMs.ToArray()));
                    combined.AddRange(ProcessOutputDecoder.DecodeToolOutput(errMs.ToArray()));
                    res.OutputLines = combined;
                }
            }
            catch (Exception ex)
            {
                res.LaunchError = ex.Message;
            }
            finally
            {
                sw.Stop();
                res.Duration = sw.Elapsed;
            }

            return res;
        }

        private static void CopyStreamSafe(Stream src, MemoryStream dst)
        {
            try { src.CopyTo(dst); } catch { }
        }

        private static void ApplyPriority(Process proc, CpuPriorityMode mode)
        {
            try
            {
                proc.PriorityClass = mode switch
                {
                    CpuPriorityMode.Idle => ProcessPriorityClass.Idle,
                    CpuPriorityMode.Normal => ProcessPriorityClass.Normal,
                    _ => ProcessPriorityClass.BelowNormal
                };
            }
            catch { }
        }

        private static void KillProcessTree(int pid)
        {
            try
            {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = GetSystem32Exe("taskkill.exe"),
                        Arguments = $"/T /F /PID {pid}",
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    using (Process p = Process.Start(psi))
                    {
                        p?.WaitForExit(5000);
                    }
                }
            }
            catch { }

            try
            {
                Process.GetProcessById(pid).Kill();
            }
            catch { }
        }

        public StepExecutionResult RunDism(EffectivePolicy policy, string operation, string logDir, CancellationToken ct)
        {
            string exe = GetSystem32Exe("dism.exe");
            var args = new StringBuilder();
            args.Append("/Online /Cleanup-Image /").Append(operation);

            int timeout = policy.Dism.TimeoutMinutes;
            if (string.Equals(operation, "RestoreHealth", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(policy.Dism.RepairSource))
                {
                    foreach (string rawSrc in policy.Dism.RepairSource.Split(';'))
                    {
                        string src = rawSrc.Trim().Trim('"');
                        if (src.Length > 0)
                            args.Append(" /Source:\"").Append(src).Append('"');
                    }
                }
                if (policy.Dism.LimitAccess)
                    args.Append(" /LimitAccess");
            }
            else if (string.Equals(operation, "StartComponentCleanup", StringComparison.OrdinalIgnoreCase))
            {
                if (policy.WinSxS.ResetBase)
                    args.Append(" /ResetBase");
                timeout = policy.WinSxS.TimeoutMinutes;
            }

            args.Append(" /English");
            if (string.Equals(operation, "RestoreHealth", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(operation, "StartComponentCleanup", StringComparison.OrdinalIgnoreCase))
            {
                args.Append(" /NoRestart");
            }

            if (policy.Logging.ExportDismLog && !string.IsNullOrWhiteSpace(logDir))
            {
                string dismLogPath = Path.Combine(logDir, WarConstants.DismLogFileName);
                args.Append(" /LogPath:\"").Append(dismLogPath).Append("\" /LogLevel:3");
            }

            _log.Write("DISM", $"Executando: dism.exe {args} (tempo limite: {timeout} min)");
            ProcessRunResult r = ExecuteProcess(exe, args.ToString(), timeout, policy.Safeguards.ProcessPriority, ct);
            LogToolLines("DISM", r.OutputLines);

            var step = new StepExecutionResult
            {
                StepId = "DISM_" + operation,
                DisplayName = "DISM " + operation,
                ExitCode = r.ExitCode,
                Duration = r.Duration,
                HealthCode = "Unknown"
            };

            if (r.Cancelled)
            {
                step.Status = "Interrupted";
                step.Detail = "Interrompido por desligamento ou parada do serviço.";
                return step;
            }

            string text = string.Join("\n", r.OutputLines);
            if (text.IndexOf("No component store corruption detected", StringComparison.OrdinalIgnoreCase) >= 0)
                step.HealthCode = "Healthy";
            else if (text.IndexOf("component store is repairable", StringComparison.OrdinalIgnoreCase) >= 0)
                step.HealthCode = "Repairable";
            else if (text.IndexOf("component store cannot be repaired", StringComparison.OrdinalIgnoreCase) >= 0)
                step.HealthCode = "NonRepairable";
            else if (text.IndexOf("restore operation completed successfully", StringComparison.OrdinalIgnoreCase) >= 0)
                step.HealthCode = "Repaired";

            if (!string.IsNullOrEmpty(r.LaunchError))
            {
                step.Status = "Failed";
                step.Detail = "Falha ao iniciar dism.exe: " + r.LaunchError;
            }
            else if (r.TimedOut)
            {
                step.Status = "Failed";
                step.Detail = $"Tempo limite de {timeout} minutos excedido; árvore de processos encerrada.";
            }
            else if (r.ExitCode == 0)
            {
                step.Status = "Success";
                step.Detail = step.HealthCode switch
                {
                    "Healthy" => "Nenhuma corrupção detectada no repositório de componentes.",
                    "Repairable" => string.Equals(operation, "RestoreHealth", StringComparison.OrdinalIgnoreCase)
                        ? "Operação concluída."
                        : "Corrupção reparável detectada.",
                    "NonRepairable" => "Corrupção não reparável detectada.",
                    "Repaired" => "Operação de restauração concluída com êxito.",
                    _ => "Concluído com êxito."
                };
                if (!string.Equals(operation, "RestoreHealth", StringComparison.OrdinalIgnoreCase) &&
                    (step.HealthCode == "Repairable" || step.HealthCode == "NonRepairable"))
                {
                    step.Status = "Warning";
                }
            }
            else if (r.ExitCode == 3010)
            {
                step.Status = "Warning";
                step.RebootRequired = true;
                step.Detail = "Concluído com êxito — reinicialização necessária para finalizar.";
            }
            else
            {
                string hex = string.Format(CultureInfo.InvariantCulture, "0x{0:X8}", r.ExitCode);
                WarConstants.DismErrorHints.TryGetValue(hex, out string hint);
                step.Status = "Failed";
                step.Detail = $"Código {r.ExitCode} ({hex})." + (string.IsNullOrEmpty(hint) ? "" : " " + hint);
            }

            WarLogSeverity sev = step.Status == "Failed" ? WarLogSeverity.Error : step.Status == "Warning" ? WarLogSeverity.Warning : WarLogSeverity.Info;
            _log.Write("DISM", $"DISM {operation}: {step.Status} - {step.Detail} (duração {FormatUtils.FormatDuration(r.Duration)})", sev);
            return step;
        }

        public StepExecutionResult RunSfc(EffectivePolicy policy, bool auditOverride, string logDir, CancellationToken ct)
        {
            string exe = GetSystem32Exe("sfc.exe");
            bool verifyOnly = auditOverride || policy.Sfc.Mode == SfcOperationMode.VerifyOnly;
            string arg = verifyOnly ? "/verifyonly" : "/scannow";
            string sysRoot = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
            string cbsPath = Path.Combine(sysRoot, @"Logs\CBS\CBS.log");

            long startOffset = 0;
            try
            {
                var fi = new FileInfo(cbsPath);
                if (fi.Exists) startOffset = fi.Length;
            }
            catch { }

            _log.Write("SFC", $"Executando: sfc.exe {arg} (tempo limite: {policy.Sfc.TimeoutMinutes} min)");
            ProcessRunResult r = ExecuteProcess(exe, arg, policy.Sfc.TimeoutMinutes, policy.Safeguards.ProcessPriority, ct);
            LogToolLines("SFC", r.OutputLines);

            var step = new StepExecutionResult
            {
                StepId = "SFC",
                DisplayName = "SFC " + arg,
                ExitCode = r.ExitCode,
                Duration = r.Duration
            };

            if (r.Cancelled)
            {
                step.Status = "Interrupted";
                step.Detail = "Interrompido por desligamento ou parada do serviço.";
                return step;
            }

            try
            {
                var fiAfter = new FileInfo(cbsPath);
                if (fiAfter.Exists && fiAfter.Length < startOffset)
                    startOffset = 0; // CBS.log foi rotacionado durante a verificação
            }
            catch { }

            List<string> srLines = ReadCbsSrLines(cbsPath, startOffset);
            if (policy.Logging.ExportSfcCbsLog && !string.IsNullOrWhiteSpace(logDir))
            {
                try
                {
                    var exportLines = new List<string>(srLines.Count + 2)
                    {
                        $"WinAutoRepair {WarConstants.Version} - linhas [SR] do CBS.log - sfc.exe {arg} - {DateTime.Now:yyyy-MM-dd HH:mm:ss}",
                        new string('-', 88)
                    };
                    exportLines.AddRange(srLines);
                    File.WriteAllLines(Path.Combine(logDir, WarConstants.SfcLogFileName), exportLines, new UTF8Encoding(true));
                }
                catch (Exception ex)
                {
                    _log.Write("SFC", $"Não foi possível exportar {WarConstants.SfcLogFileName}: {ex.Message}", WarLogSeverity.Warning);
                }
            }

            string classification = SfcClassifier.Classify(r.OutputLines, srLines);
            step.HealthCode = classification;

            if (!string.IsNullOrEmpty(r.LaunchError))
            {
                step.Status = "Failed";
                step.HealthCode = "Failed";
                step.Detail = "Falha ao iniciar sfc.exe: " + r.LaunchError;
            }
            else if (r.TimedOut)
            {
                step.Status = "Failed";
                step.HealthCode = "Failed";
                step.Detail = $"Tempo limite de {policy.Sfc.TimeoutMinutes} minutos excedido; processo encerrado.";
            }
            else
            {
                switch (classification)
                {
                    case "NoViolations":
                        step.Status = "Success";
                        step.Detail = "Nenhuma violação de integridade encontrada.";
                        break;
                    case "Repaired":
                        step.Status = "Warning";
                        step.Detail = "Arquivos corrompidos encontrados e reparados com êxito.";
                        break;
                    case "CorruptionFound":
                        step.Status = "Warning";
                        step.Detail = "Violações de integridade detectadas (modo auditoria /verifyonly).";
                        break;
                    case "Unrepaired":
                        step.Status = "Failed";
                        step.Detail = $"Arquivos corrompidos que NÃO puderam ser reparados. Consulte {WarConstants.SfcLogFileName}.";
                        break;
                    case "PendingReboot":
                        step.Status = "Warning";
                        step.RebootRequired = true;
                        step.Detail = "Reparo do sistema pendente aguardando reinicialização.";
                        break;
                    case "Failed":
                        step.Status = "Failed";
                        step.Detail = "O SFC não pôde concluir a operação solicitada.";
                        break;
                    default:
                        step.Status = "Warning";
                        step.Detail = $"Resultado não classificado (código {r.ExitCode}). Consulte {WarConstants.SfcLogFileName}.";
                        break;
                }
            }

            WarLogSeverity sev = step.Status == "Failed" ? WarLogSeverity.Error : step.Status == "Warning" ? WarLogSeverity.Warning : WarLogSeverity.Info;
            _log.Write("SFC", $"SFC: {step.Status} - {step.Detail} (duração {FormatUtils.FormatDuration(r.Duration)})", sev);
            return step;
        }

        public StepExecutionResult RunCleanmgr(EffectivePolicy policy, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            var step = new StepExecutionResult
            {
                StepId = "Cleanmgr",
                DisplayName = "Limpeza de Disco (cleanmgr)"
            };

            IReadOnlyList<string> selectedIds = policy.Cleanmgr.GetSelectedCategoryIds();
            bool cleanThumbnailsNative = selectedIds.Contains("ThumbnailCache", StringComparer.OrdinalIgnoreCase);

            string exe = GetSystem32Exe("cleanmgr.exe");
            bool hasCleanmgrExe = File.Exists(exe);
            if (!hasCleanmgrExe && !cleanThumbnailsNative)
            {
                step.Status = "Skipped";
                step.Detail = "cleanmgr.exe ausente nesta edição do Windows.";
                _log.Write("Cleanmgr", step.Detail, WarLogSeverity.Warning);
                return step;
            }

            List<string> applied = hasCleanmgrExe ? ConfigureVolumeCacheFlags(selectedIds) : new List<string>();
            int volumeCacheHandlerCount = applied.Count;
            if (cleanThumbnailsNative)
            {
                applied.Add("Thumbnail Cache");
                applied.Sort(StringComparer.OrdinalIgnoreCase);
            }

            if (applied.Count == 0)
            {
                step.Status = "Skipped";
                step.Detail = "Nenhuma categoria selecionada ou disponível neste dispositivo.";
                _log.Write("Cleanmgr", step.Detail, WarLogSeverity.Warning);
                return step;
            }

            _log.Write("Cleanmgr", $"Categorias habilitadas ({applied.Count}): {string.Join("; ", applied)}");

            ProcessRunResult r = new ProcessRunResult { ExitCode = 0 };
            if (volumeCacheHandlerCount > 0 && hasCleanmgrExe)
            {
                long before = _inspector.GetSystemDriveFreeBytes();
                r = ExecuteProcess(exe, $"/sagerun:{WarConstants.SageSetNumber}", policy.Cleanmgr.TimeoutMinutes, policy.Safeguards.ProcessPriority, ct);
                long after = _inspector.GetSystemDriveFreeBytes();
                step.FreedBytes += Math.Max(0L, after - before);
                step.ExitCode = r.ExitCode;
            }

            if (cleanThumbnailsNative && !r.Cancelled && !ct.IsCancellationRequested)
            {
                (_, long thumbBytes, _) = CleanAllThumbnailCaches(ct);
                step.FreedBytes += thumbBytes;
            }

            sw.Stop();
            step.Duration = sw.Elapsed;

            if (r.Cancelled || ct.IsCancellationRequested)
            {
                step.Status = "Interrupted";
                step.Detail = "Interrompido por desligamento do sistema.";
                return step;
            }

            if (!string.IsNullOrEmpty(r.LaunchError))
            {
                step.Status = "Failed";
                step.Detail = "Falha ao iniciar cleanmgr.exe: " + r.LaunchError;
            }
            else if (r.TimedOut)
            {
                step.Status = "Warning";
                step.Detail = $"Tempo limite de {policy.Cleanmgr.TimeoutMinutes} min atingido; liberado até o encerramento: {FormatUtils.FormatBytes(step.FreedBytes)}.";
            }
            else
            {
                step.Status = "Success";
                step.Detail = $"Espaço liberado: {FormatUtils.FormatBytes(step.FreedBytes)}.";
            }

            WarLogSeverity sev = step.Status == "Failed" ? WarLogSeverity.Error : step.Status == "Warning" ? WarLogSeverity.Warning : WarLogSeverity.Info;
            _log.Write("Cleanmgr", $"Limpeza de Disco: {step.Status} - {step.Detail} (duração {FormatUtils.FormatDuration(step.Duration)})", sev);
            return step;
        }

        public StepExecutionResult RunProfileCleanup(EffectivePolicy policy, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            var step = new StepExecutionResult
            {
                StepId = "ProfileCleanup",
                DisplayName = "Limpeza multiusuário"
            };

            ProfileCleanupPolicy cfg = policy.ProfileCleanup;
            var parts = new List<string>();
            DateTime now = DateTime.Now;

            if (cfg.RecycleBinAllUsers && !ct.IsCancellationRequested)
            {
                (int files, long bytes, int errs) = CleanAllRecycleBins(cfg.RecycleBinMinAgeDays, ct);
                step.FreedBytes += bytes;
                parts.Add($"Lixeira: {FormatUtils.FormatBytes(bytes)}");
                _log.Write("Cleanup", $"Lixeira de todos os usuários (> {cfg.RecycleBinMinAgeDays} dias): {files} itens, {FormatUtils.FormatBytes(bytes)}, {errs} ignorados.");
            }

            DateTime tempCutoff = now.AddDays(-Math.Max(1, cfg.TempMinAgeDays));
            if (cfg.UserTempAllProfiles && !ct.IsCancellationRequested)
            {
                int files = 0, errs = 0;
                long bytes = 0;
                foreach (string profilePath in EnumerateUserProfileDirectories())
                {
                    if (ct.IsCancellationRequested) break;
                    string userTemp = Path.Combine(profilePath, @"AppData\Local\Temp");
                    (int f, long b, int e) = DeleteStaleFilesSafe(userTemp, tempCutoff, removeRootIfEmpty: false, ct);
                    files += f;
                    bytes += b;
                    errs += e;
                }
                step.FreedBytes += bytes;
                parts.Add($"Temp perfis: {FormatUtils.FormatBytes(bytes)}");
                _log.Write("Cleanup", $"Temp de todos os perfis (> {cfg.TempMinAgeDays} dias): {files} arquivos, {FormatUtils.FormatBytes(bytes)}, {errs} em uso/ignorados.");
            }

            if (cfg.WindowsTemp && !ct.IsCancellationRequested)
            {
                string winTemp = Path.Combine(Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows", "Temp");
                (int f, long b, int e) = DeleteStaleFilesSafe(winTemp, tempCutoff, removeRootIfEmpty: false, ct);
                step.FreedBytes += b;
                parts.Add($"Windows\\Temp: {FormatUtils.FormatBytes(b)}");
                _log.Write("Cleanup", $"C:\\Windows\\Temp (> {cfg.TempMinAgeDays} dias): {f} arquivos, {FormatUtils.FormatBytes(b)}, {e} em uso/ignorados.");
            }

            if (cfg.SoftwareDistributionCache && !ct.IsCancellationRequested && !IsWindowsUpdateServiceBusy())
            {
                DateTime wuCutoff = now.AddDays(-Math.Max(7, cfg.SoftwareDistributionAgeDays));
                string wuDownload = Path.Combine(Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows", @"SoftwareDistribution\Download");
                (int f, long b, int e) = DeleteStaleFilesSafe(wuDownload, wuCutoff, removeRootIfEmpty: false, ct);
                step.FreedBytes += b;
                parts.Add($"SoftwareDistribution: {FormatUtils.FormatBytes(b)}");
                _log.Write("Cleanup", $"SoftwareDistribution\\Download (> {cfg.SoftwareDistributionAgeDays} dias): {f} arquivos, {FormatUtils.FormatBytes(b)}, {e} ignorados.");
            }

            sw.Stop();
            step.Duration = sw.Elapsed;

            if (ct.IsCancellationRequested)
            {
                step.Status = "Interrupted";
                step.Detail = "Interrompido por desligamento do sistema.";
                return step;
            }

            if (parts.Count == 0)
            {
                step.Status = "Skipped";
                step.Detail = "Nenhuma subopção habilitada.";
            }
            else
            {
                step.Status = "Success";
                step.Detail = $"{FormatUtils.FormatBytes(step.FreedBytes)} liberados ({string.Join("; ", parts)}).";
            }

            return step;
        }

        public void HandleRebootPolicy(EffectivePolicy policy, ISystemInspector inspector)
        {
            RebootBehaviorMode behavior = policy.Reboot.Behavior;
            if (behavior == RebootBehaviorMode.Never)
            {
                _log.Write("Reboot", "Reinicialização necessária para concluir o reparo. Política configurada para não reiniciar automaticamente.", WarLogSeverity.Warning);
                return;
            }

            int seconds;
            string msg = policy.Reboot.CustomMessage;

            if (behavior == RebootBehaviorMode.OnlyIfNoUser)
            {
                if (inspector.IsInteractiveUserSignedIn())
                {
                    _log.Write("Reboot", "Reinicialização necessária, porém há usuário conectado; política restringe reinício apenas sem sessão ativa.", WarLogSeverity.Warning);
                    return;
                }
                seconds = 60;
                if (string.IsNullOrWhiteSpace(msg))
                    msg = "O Windows será reiniciado para concluir o reparo de integridade do sistema (WinAutoRepair).";
            }
            else
            {
                seconds = Math.Max(5, policy.Reboot.CountdownMinutes) * 60;
                if (string.IsNullOrWhiteSpace(msg))
                    msg = $"O Windows será reiniciado em {policy.Reboot.CountdownMinutes} minutos para concluir o reparo do sistema (WinAutoRepair). Salve seu trabalho.";
            }

            if (msg.Length > 400) msg = msg.Substring(0, 400);
            string escaped = msg.Replace("\"", "'");
            ProcessRunResult r = ExecuteProcess(GetSystem32Exe("shutdown.exe"), $"/r /t {seconds} /d p:4:1 /c \"{escaped}\"", 1, CpuPriorityMode.Normal, CancellationToken.None);
            _log.Write("Reboot", r.ExitCode == 0
                ? $"Reinicialização agendada em {seconds} segundos."
                : $"shutdown.exe retornou código {r.ExitCode}.", WarLogSeverity.Warning);
        }

        public static (int files, long bytes, int errors) DeleteStaleFilesSafe(
            string rootPath,
            DateTime cutoffLocal,
            bool removeRootIfEmpty,
            CancellationToken ct)
        {
            int files = 0, errors = 0;
            long bytes = 0;

            DirectoryInfo root;
            try { root = new DirectoryInfo(rootPath); }
            catch { return (0, 0, 0); }

            if (!root.Exists) return (0, 0, 0);
            if ((root.Attributes & FileAttributes.ReparsePoint) != 0) return (0, 0, 0);

            var stack = new Stack<DirectoryInfo>();
            var visitedDirs = new List<DirectoryInfo>();
            stack.Push(root);

            while (stack.Count > 0 && !ct.IsCancellationRequested)
            {
                DirectoryInfo current = stack.Pop();
                FileSystemInfo[] children;
                try { children = current.GetFileSystemInfos(); }
                catch { errors++; continue; }

                foreach (FileSystemInfo child in children)
                {
                    if (ct.IsCancellationRequested) break;
                    if ((child.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue; // Nunca segue links simbólicos ou junções

                    if (child is DirectoryInfo subDir)
                    {
                        stack.Push(subDir);
                        visitedDirs.Add(subDir);
                        continue;
                    }

                    if (child is FileInfo fi)
                    {
                        DateTime stamp = fi.CreationTime > fi.LastWriteTime ? fi.CreationTime : fi.LastWriteTime;
                        if (stamp >= cutoffLocal) continue;
                        try
                        {
                            long len = fi.Length;
                            if (fi.IsReadOnly) fi.IsReadOnly = false;
                            fi.Delete();
                            files++;
                            bytes += len;
                        }
                        catch
                        {
                            errors++;
                        }
                    }
                }
            }

            for (int i = visitedDirs.Count - 1; i >= 0 && !ct.IsCancellationRequested; i--)
            {
                try
                {
                    DirectoryInfo d = visitedDirs[i];
                    d.Refresh();
                    if (d.Exists && d.CreationTime < cutoffLocal && d.GetFileSystemInfos().Length == 0)
                        d.Delete();
                }
                catch { }
            }

            if (removeRootIfEmpty && !ct.IsCancellationRequested)
            {
                try
                {
                    root.Refresh();
                    if (root.Exists && root.GetFileSystemInfos().Length == 0)
                        root.Delete();
                }
                catch { }
            }

            return (files, bytes, errors);
        }

        private List<string> ConfigureVolumeCacheFlags(IReadOnlyList<string> selectedCategoryIds)
        {
            var wantedHandlers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (CleanmgrCategoryDef def in WarConstants.CleanmgrCatalog)
            {
                // ThumbnailCache é limpo nativamente em todos os perfis para evitar o bloqueio COM/UI
                // do handler legado dataclen.dll ("Cleaning: Thumbnails") em execução não assistida ou SYSTEM.
                if (string.Equals(def.Id, "ThumbnailCache", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (selectedCategoryIds.Contains(def.Id, StringComparer.OrdinalIgnoreCase))
                {
                    foreach (string h in def.RegistryHandlers)
                        wantedHandlers.Add(h);
                }
            }

            var applied = new List<string>();
            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey vcRoot = hklm.OpenSubKey(WarConstants.VolumeCachesKey, writable: false))
                {
                    if (vcRoot == null) return applied;
                    foreach (string subName in vcRoot.GetSubKeyNames())
                    {
                        try
                        {
                            using (RegistryKey handlerKey = hklm.OpenSubKey(WarConstants.VolumeCachesKey + "\\" + subName, writable: true))
                            {
                                if (handlerKey == null) continue;
                                if (wantedHandlers.Contains(subName))
                                {
                                    handlerKey.SetValue(WarConstants.SageSetFlagName, 2, RegistryValueKind.DWord);
                                    applied.Add(subName);
                                }
                                else if (handlerKey.GetValue(WarConstants.SageSetFlagName, null) != null)
                                {
                                    handlerKey.DeleteValue(WarConstants.SageSetFlagName, throwOnMissingValue: false);
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            _log.Write("Cleanmgr", $"Não foi possível ajustar handler '{subName}': {ex.Message}", WarLogSeverity.Verbose);
                        }
                    }
                }
            }
            catch { }

            applied.Sort(StringComparer.OrdinalIgnoreCase);
            return applied;
        }

        public static void ClearVolumeCacheFlags()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey vcRoot = hklm.OpenSubKey(WarConstants.VolumeCachesKey, writable: false))
                {
                    if (vcRoot == null) return;
                    foreach (string subName in vcRoot.GetSubKeyNames())
                    {
                        try
                        {
                            using (RegistryKey handlerKey = hklm.OpenSubKey(WarConstants.VolumeCachesKey + "\\" + subName, writable: true))
                            {
                                handlerKey?.DeleteValue(WarConstants.SageSetFlagName, throwOnMissingValue: false);
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        private static List<string> ReadCbsSrLines(string cbsPath, long offset)
        {
            var list = new List<string>();
            if (!File.Exists(cbsPath)) return list;
            try
            {
                using (var fs = new FileStream(cbsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (offset > 0 && offset < fs.Length)
                        fs.Seek(offset, SeekOrigin.Begin);
                    using (var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
                    {
                        string line;
                        while ((line = sr.ReadLine()) != null)
                        {
                            if (line.IndexOf("[SR]", StringComparison.Ordinal) >= 0)
                                list.Add(line);
                        }
                    }
                }
            }
            catch { }
            return list;
        }

        private void LogToolLines(string component, IReadOnlyList<string> lines)
        {
            if (lines == null) return;
            int max = Math.Min(lines.Count, 350);
            for (int i = 0; i < max; i++)
                _log.Write(component, "  > " + lines[i], WarLogSeverity.Verbose);
            if (lines.Count > max)
                _log.Write(component, "  > (saída truncada)", WarLogSeverity.Verbose);
        }

        private static IEnumerable<string> EnumerateUserProfileDirectories()
        {
            var results = new List<string>();
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return results;

            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey profList = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList", writable: false))
                {
                    if (profList == null) return results;
                    foreach (string sid in profList.GetSubKeyNames())
                    {
                        if (!sid.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase) &&
                            !sid.StartsWith("S-1-12-1-", StringComparison.OrdinalIgnoreCase))
                            continue;

                        using (RegistryKey sk = profList.OpenSubKey(sid, writable: false))
                        {
                            string rawPath = sk?.GetValue("ProfileImagePath", null) as string;
                            if (!string.IsNullOrWhiteSpace(rawPath))
                            {
                                string expanded = Environment.ExpandEnvironmentVariables(rawPath);
                                if (Directory.Exists(expanded))
                                    results.Add(expanded);
                            }
                        }
                    }
                }
            }
            catch { }
            return results;
        }

        private static (int files, long bytes, int errors) CleanAllRecycleBins(int minAgeDays, CancellationToken ct)
        {
            int files = 0, errors = 0;
            long bytes = 0;
            DateTime cutoff = minAgeDays <= 0 ? DateTime.MaxValue : DateTime.Now.AddDays(-minAgeDays);

            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                if (ct.IsCancellationRequested) break;
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;

                var binDir = new DirectoryInfo(Path.Combine(drive.RootDirectory.FullName, "$Recycle.Bin"));
                if (!binDir.Exists) continue;

                DirectoryInfo[] sidDirs;
                try { sidDirs = binDir.GetDirectories(); }
                catch { continue; }

                foreach (DirectoryInfo sidDir in sidDirs)
                {
                    if (ct.IsCancellationRequested) break;
                    if ((sidDir.Attributes & FileAttributes.ReparsePoint) != 0) continue;

                    FileInfo[] metaFiles;
                    try { metaFiles = sidDir.GetFiles("$I*"); }
                    catch { errors++; continue; }

                    foreach (FileInfo meta in metaFiles)
                    {
                        if (ct.IsCancellationRequested) break;
                        if (minAgeDays > 0 && meta.LastWriteTime >= cutoff) continue;

                        string suffix = meta.Name.Substring(2);
                        string payloadPath = Path.Combine(sidDir.FullName, "$R" + suffix);
                        try
                        {
                            if (Directory.Exists(payloadPath))
                            {
                                (int f, long b, int e) = DeleteStaleFilesSafe(payloadPath, DateTime.MaxValue, removeRootIfEmpty: true, ct);
                                files += f;
                                bytes += b;
                                errors += e;
                            }
                            else if (File.Exists(payloadPath))
                            {
                                var pfi = new FileInfo(payloadPath);
                                long len = pfi.Length;
                                if (pfi.IsReadOnly) pfi.IsReadOnly = false;
                                pfi.Delete();
                                files++;
                                bytes += len;
                            }
                            if (meta.IsReadOnly) meta.IsReadOnly = false;
                            meta.Delete();
                        }
                        catch
                        {
                            errors++;
                        }
                    }
                }
            }
            return (files, bytes, errors);
        }

        private static (int files, long bytes, int errors) CleanAllThumbnailCaches(CancellationToken ct)
        {
            int files = 0, errors = 0;
            long bytes = 0;

            var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string profilePath in EnumerateUserProfileDirectories())
            {
                dirs.Add(Path.Combine(profilePath, @"AppData\Local\Microsoft\Windows\Explorer"));
            }

            string localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                dirs.Add(Path.Combine(localAppData, @"Microsoft\Windows\Explorer"));
            }

            foreach (string explorerCacheDir in dirs)
            {
                if (ct.IsCancellationRequested) break;
                DirectoryInfo di;
                try { di = new DirectoryInfo(explorerCacheDir); }
                catch { continue; }

                if (!di.Exists || (di.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;

                FileInfo[] cacheFiles;
                try { cacheFiles = di.GetFiles("thumbcache_*.db"); }
                catch { errors++; continue; }

                foreach (FileInfo fi in cacheFiles)
                {
                    if (ct.IsCancellationRequested) break;
                    if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    try
                    {
                        long len = fi.Length;
                        if (fi.IsReadOnly) fi.IsReadOnly = false;
                        fi.Delete();
                        files++;
                        bytes += len;
                    }
                    catch
                    {
                        errors++;
                    }
                }
            }

            return (files, bytes, errors);
        }

        private static bool IsWindowsUpdateServiceBusy()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return false;
            try
            {
                using (var sc = new ServiceController("wuauserv"))
                {
                    return sc.Status == ServiceControllerStatus.StartPending ||
                           sc.Status == ServiceControllerStatus.StopPending;
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
