using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace WinAutoRepair.Core
{
    public sealed class StepExecutionResult
    {
        public string StepId { get; set; }
        public string DisplayName { get; set; }
        public string Status { get; set; } = "Success"; // Success, Warning, Failed, Skipped, Deferred, Interrupted
        public int ExitCode { get; set; }
        public string Detail { get; set; } = string.Empty;
        public string HealthCode { get; set; } = string.Empty; // Healthy, Repairable, Repaired, NonRepairable, NoViolations, Unrepaired...
        public long FreedBytes { get; set; }
        public bool RebootRequired { get; set; }
        public TimeSpan Duration { get; set; }
    }

    public interface IToolExecutor
    {
        /// <summary>DISM /Online /Cleanup-Image /&lt;operation&gt; (RestoreHealth, ScanHealth, StartComponentCleanup).</summary>
        StepExecutionResult RunDism(EffectivePolicy policy, string operation, CancellationToken ct);
        /// <param name="appendLog">Append to WinAutoRepair-SFC.log (second pass of the same cycle) instead of replacing it.</param>
        StepExecutionResult RunSfc(bool verifyOnly, CancellationToken ct, bool appendLog = false);
        StepExecutionResult RunFileCleanup(EffectivePolicy policy, bool dryRun, CancellationToken ct);
        StepExecutionResult RunCleanmgr(EffectivePolicy policy, CancellationToken ct);
    }

    public static class SfcClassifier
    {
        /// <summary>
        /// Classifies an SFC run. CBS.log [SR] lines are always English, so they are checked first; the console text is
        /// a fallback (English and Portuguese).
        /// </summary>
        public static string Classify(IReadOnlyList<string> consoleOutput, IReadOnlyList<string> cbsSrLines)
        {
            string sr = cbsSrLines != null ? string.Join("\n", cbsSrLines) : string.Empty;
            if (!string.IsNullOrWhiteSpace(sr))
            {
                if (Regex.IsMatch(sr, @"Cannot repair member file|Could not reproject corrupted file|Cannot repair corrupted file|could not be repaired", RegexOptions.IgnoreCase))
                    return "Unrepaired";
                if (Regex.IsMatch(sr, @"Repairing corrupted file|Repaired file|Repairing \d+ components", RegexOptions.IgnoreCase) &&
                    !Regex.IsMatch(sr, @"Repairing 0 components", RegexOptions.IgnoreCase))
                    return "Repaired";
            }

            string outText = consoleOutput != null ? string.Join(" ", consoleOutput) : string.Empty;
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
            if (Regex.IsMatch(outText, @"did not find any integrity violations|n[ãa]o encontrou nenhuma viola", RegexOptions.IgnoreCase))
                return "NoViolations";

            if (Regex.IsMatch(sr, @"Verify complete|Repairing 0 components", RegexOptions.IgnoreCase))
                return "NoViolations";
            return "Unknown";
        }
    }

    public static class DismClassifier
    {
        /// <summary>
        /// Classifies a DISM run. RestoreHealth prints "The restore operation completed successfully" whether or not it
        /// found anything, so its result comes from the CBS.log summary ("Total Detected Corruption" and
        /// "Total Repaired Corruption", always English) written during the run.
        /// </summary>
        public static string Classify(IReadOnlyList<string> output, IReadOnlyList<string> cbsSummaryLines = null)
        {
            string text = output != null ? string.Join("\n", output) : string.Empty;
            if (text.IndexOf("component store cannot be repaired", StringComparison.OrdinalIgnoreCase) >= 0) return "NonRepairable";
            if (text.IndexOf("restore operation completed successfully", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                string summary = cbsSummaryLines != null ? string.Join("\n", cbsSummaryLines) : string.Empty;
                Match detected = Regex.Match(summary, @"Total Detected Corruption:\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.RightToLeft);
                Match repaired = Regex.Match(summary, @"Total Repaired Corruption:\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.RightToLeft);
                if (!detected.Success) return "Completed";
                int found = int.Parse(detected.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                if (found == 0) return "Healthy";
                int fixedCount = repaired.Success ? int.Parse(repaired.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
                return fixedCount >= found ? "Repaired" : "Unrepaired";
            }
            if (text.IndexOf("No component store corruption detected", StringComparison.OrdinalIgnoreCase) >= 0) return "Healthy";
            if (text.IndexOf("component store is repairable", StringComparison.OrdinalIgnoreCase) >= 0) return "Repairable";
            if (text.IndexOf("component store cannot be repaired", StringComparison.OrdinalIgnoreCase) >= 0) return "NonRepairable";
            return "Unknown";
        }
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

        // ------------------------------------------------------------------------------------------------- DISM
        public StepExecutionResult RunDism(EffectivePolicy policy, string operation, CancellationToken ct)
        {
            bool restore = string.Equals(operation, "RestoreHealth", StringComparison.OrdinalIgnoreCase);
            bool componentCleanup = string.Equals(operation, "StartComponentCleanup", StringComparison.OrdinalIgnoreCase);
            var args = new StringBuilder("/Online /Cleanup-Image /").Append(operation);

            if (restore)
            {
                foreach (string rawSrc in (policy.Repair.RepairSource ?? string.Empty).Split(';'))
                {
                    string src = rawSrc.Trim().Trim('"');
                    if (src.Length > 0) args.Append(" /Source:\"").Append(src).Append('"');
                }
                if (policy.Repair.LimitAccess) args.Append(" /LimitAccess");
            }
            if (componentCleanup && policy.Cleanup.ResetBase)
                args.Append(" /ResetBase");
            if (restore || componentCleanup)
                args.Append(" /NoRestart");
            args.Append(" /English");
            args.Append(" /LogPath:\"").Append(Path.Combine(_log.LogDirectory, WarConstants.DismLogFileName)).Append("\" /LogLevel:3");

            int timeout = componentCleanup ? EngineDefaults.ComponentCleanupTimeoutMinutes : EngineDefaults.DismTimeoutMinutes;
            long freeBefore = componentCleanup ? _inspector.GetSystemDriveFreeBytes() : 0;
            string cbsPath = Path.Combine(SystemPaths.WindowsDir, @"Logs\CBS\CBS.log");
            long cbsOffset = restore ? CurrentLength(cbsPath) : 0;
            _log.Write("DISM", $"Running: dism.exe {args} (timeout {timeout} min)");
            ProcessRunResult r = ProcessRunner.Run(SystemPaths.Exe("dism.exe"), args.ToString(), timeout, ct);
            LogToolLines("DISM", r.OutputLines);

            var step = new StepExecutionResult
            {
                StepId = componentCleanup ? "ComponentCleanup" : "DISM_" + operation,
                DisplayName = componentCleanup ? "Component store cleanup (WinSxS)" : "DISM " + operation,
                ExitCode = r.ExitCode,
                Duration = r.Duration,
                HealthCode = componentCleanup ? string.Empty
                    : DismClassifier.Classify(r.OutputLines, restore ? ReadCbsLines(cbsPath, cbsOffset, "Corruption:") : null)
            };

            if (r.Cancelled)
            {
                step.Status = "Interrupted";
                step.Detail = "Interrupted by shutdown or service stop.";
                return step;
            }
            if (componentCleanup)
                step.FreedBytes = Math.Max(0L, _inspector.GetSystemDriveFreeBytes() - freeBefore);

            if (!string.IsNullOrEmpty(r.LaunchError))
            {
                step.Status = "Failed";
                step.Detail = "Could not start dism.exe: " + r.LaunchError;
            }
            else if (r.TimedOut)
            {
                step.Status = "Failed";
                step.Detail = $"Timed out after {timeout} minutes; process tree ended.";
            }
            else if (r.ExitCode == 0)
            {
                step.Status = "Success";
                switch (step.HealthCode)
                {
                    case "Healthy": step.Detail = "No component store corruption detected."; break;
                    case "Repaired": step.Detail = "Component store corruption found and repaired (see CBS.log)."; break;
                    case "Unrepaired":
                        step.Status = "Warning";
                        step.Detail = "Component store corruption found; DISM did not repair all of it (see CBS.log).";
                        break;
                    case "Completed": step.Detail = "Restore operation completed successfully."; break;
                    case "Repairable":
                        step.Detail = "Component store corruption detected (repairable).";
                        if (!restore) step.Status = "Warning";
                        break;
                    case "NonRepairable":
                        step.Status = "Failed";
                        step.Detail = "Component store corruption that cannot be repaired.";
                        break;
                    default:
                        step.Detail = componentCleanup
                            ? $"Superseded components removed ({FormatUtils.FormatBytes(step.FreedBytes)} freed)."
                            : "Completed successfully.";
                        break;
                }
            }
            else if (r.ExitCode == 3010 || r.ExitCode == 0xBC2)
            {
                step.Status = "Warning";
                step.RebootRequired = true;
                step.Detail = "Completed; a restart is required to finish.";
            }
            else
            {
                string hex = string.Format(CultureInfo.InvariantCulture, "0x{0:X8}", r.ExitCode);
                WarConstants.DismErrorHints.TryGetValue(hex, out string hint);
                step.Status = "Failed";
                step.Detail = $"Exit code {r.ExitCode} ({hex})." + (string.IsNullOrEmpty(hint) ? "" : " " + hint);
            }

            _log.Write("DISM", $"{step.DisplayName}: {step.Status} - {step.Detail} ({FormatUtils.FormatDuration(r.Duration)})", Severity(step));
            return step;
        }

        // -------------------------------------------------------------------------------------------------- SFC
        public StepExecutionResult RunSfc(bool verifyOnly, CancellationToken ct, bool appendLog = false)
        {
            string arg = verifyOnly ? "/verifyonly" : "/scannow";
            string cbsPath = Path.Combine(SystemPaths.WindowsDir, @"Logs\CBS\CBS.log");
            long startOffset = 0;
            try
            {
                var fi = new FileInfo(cbsPath);
                if (fi.Exists) startOffset = fi.Length;
            }
            catch { }

            _log.Write("SFC", $"Running: sfc.exe {arg} (timeout {EngineDefaults.SfcTimeoutMinutes} min)");
            ProcessRunResult r = ProcessRunner.Run(SystemPaths.Exe("sfc.exe"), arg, EngineDefaults.SfcTimeoutMinutes, ct);
            LogToolLines("SFC", r.OutputLines);

            var step = new StepExecutionResult
            {
                StepId = verifyOnly ? "SFC_VerifyOnly" : "SFC",
                DisplayName = "SFC " + arg,
                ExitCode = r.ExitCode,
                Duration = r.Duration
            };

            if (r.Cancelled)
            {
                step.Status = "Interrupted";
                step.Detail = "Interrupted by shutdown or service stop.";
                return step;
            }

            try
            {
                var fiAfter = new FileInfo(cbsPath);
                if (fiAfter.Exists && fiAfter.Length < startOffset) startOffset = 0; // CBS.log rotated during the scan
            }
            catch { }

            List<string> srLines = ReadCbsLines(cbsPath, startOffset, "[SR]");
            try
            {
                var export = new List<string>(srLines.Count + 2)
                {
                    $"WinAutoRepair {WarConstants.Version} - CBS.log [SR] lines - sfc.exe {arg} - {DateTime.Now:yyyy-MM-dd HH:mm:ss}",
                    new string('-', 88)
                };
                export.AddRange(srLines);
                string sfcLog = Path.Combine(_log.LogDirectory, WarConstants.SfcLogFileName);
                if (appendLog && File.Exists(sfcLog))
                    File.AppendAllLines(sfcLog, new[] { string.Empty }.Concat(export), new UTF8Encoding(false));
                else
                    File.WriteAllLines(sfcLog, export, new UTF8Encoding(true));
            }
            catch (Exception ex)
            {
                _log.Write("SFC", $"Could not write {WarConstants.SfcLogFileName}: {ex.Message}", WarLogSeverity.Warning);
            }

            string classification = SfcClassifier.Classify(r.OutputLines, srLines);
            step.HealthCode = classification;

            if (!string.IsNullOrEmpty(r.LaunchError))
            {
                step.Status = "Failed";
                step.HealthCode = "Failed";
                step.Detail = "Could not start sfc.exe: " + r.LaunchError;
            }
            else if (r.TimedOut)
            {
                step.Status = "Failed";
                step.HealthCode = "Failed";
                step.Detail = $"Timed out after {EngineDefaults.SfcTimeoutMinutes} minutes; process ended.";
            }
            else
            {
                switch (classification)
                {
                    case "NoViolations":
                        step.Status = "Success";
                        step.Detail = "No integrity violations found.";
                        break;
                    case "Repaired":
                        step.Status = "Success";
                        step.Detail = "Corrupt system files were found and repaired.";
                        break;
                    case "CorruptionFound":
                        step.Status = "Warning";
                        step.Detail = "Integrity violations found (verify only, nothing changed).";
                        break;
                    case "Unrepaired":
                        step.Status = "Failed";
                        step.Detail = $"Corrupt files that could not be repaired. See {WarConstants.SfcLogFileName}.";
                        break;
                    case "PendingReboot":
                        step.Status = "Warning";
                        step.RebootRequired = true;
                        step.Detail = "A system repair is pending and needs a restart.";
                        break;
                    case "Failed":
                        step.Status = "Failed";
                        step.Detail = "SFC could not perform the requested operation.";
                        break;
                    default:
                        step.Status = r.ExitCode == 0 ? "Success" : "Warning";
                        step.Detail = $"Finished (exit code {r.ExitCode}); see {WarConstants.SfcLogFileName}.";
                        break;
                }
            }

            _log.Write("SFC", $"SFC: {step.Status} - {step.Detail} ({FormatUtils.FormatDuration(r.Duration)})", Severity(step));
            return step;
        }

        // ------------------------------------------------------------------------------------- Native cleanup
        public StepExecutionResult RunFileCleanup(EffectivePolicy policy, bool dryRun, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            var step = new StepExecutionResult
            {
                StepId = dryRun ? "FileCleanup_Estimate" : "FileCleanup",
                DisplayName = dryRun ? "Disk cleanup estimate (all profiles)" : "Disk cleanup (all profiles)"
            };

            bool servicingBusy = WindowsSystemInspector.IsServicingBusy();
            bool rebootPending = _inspector.GetPendingRebootReasons().Count > 0;
            bool includeWuCache = !servicingBusy && !rebootPending;
            if (policy.Cleanup.WindowsUpdateFiles && !includeWuCache)
                _log.Write("Cleanup", "Windows Update download cache skipped: servicing is busy or a restart is pending.");

            IReadOnlyList<string> profiles = SystemPaths.UserProfiles();
            IReadOnlyList<CleanupTarget> targets = DiskCleaner.BuildTargets(policy.Cleanup, profiles, SystemPaths.WindowsDir, SystemPaths.ProgramData, includeWuCache);
            var cleaner = new DiskCleaner(dryRun, log: _log);
            var perGroup = new Dictionary<CleanupGroup, CleanupStats>();

            foreach (CleanupTarget t in targets)
            {
                if (ct.IsCancellationRequested) break;
                CleanupStats s = cleaner.Clean(t, ct);
                if (!perGroup.TryGetValue(t.Group, out CleanupStats acc)) perGroup[t.Group] = acc = new CleanupStats();
                acc.Add(s);
                if (s.Files > 0 || s.Skipped > 0)
                    _log.Write("Cleanup", $"{t.PathPattern}\\{t.FilePattern}: {s.Files} files, {FormatUtils.FormatBytes(s.Bytes)}, {s.Skipped} in use/skipped", WarLogSeverity.Verbose);
            }

            if (policy.Cleanup.RecycleBin && !ct.IsCancellationRequested)
            {
                CleanupStats rb = cleaner.CleanRecycleBins(policy.Cleanup.RecycleBinMinAgeDays, ct);
                perGroup[CleanupGroup.RecycleBin] = rb;
            }

            sw.Stop();
            step.Duration = sw.Elapsed;
            step.FreedBytes = perGroup.Values.Sum(v => v.Bytes);
            int files = perGroup.Values.Sum(v => v.Files);
            int skipped = perGroup.Values.Sum(v => v.Skipped);
            string parts = string.Join("; ", perGroup.Where(kv => kv.Value.Bytes > 0 || kv.Value.Files > 0)
                .Select(kv => $"{kv.Key} {FormatUtils.FormatBytes(kv.Value.Bytes)}"));

            if (ct.IsCancellationRequested)
            {
                step.Status = "Interrupted";
                step.Detail = "Interrupted by shutdown or service stop.";
                return step;
            }

            step.Status = "Success";
            step.Detail = (dryRun ? "Would free " : "Freed ") +
                          $"{FormatUtils.FormatBytes(step.FreedBytes)} in {files} files across {profiles.Count} profile(s)" +
                          (parts.Length > 0 ? $" ({parts})" : "") +
                          (skipped > 0 ? $"; {skipped} in use/skipped." : ".");
            _log.Write("Cleanup", $"{step.DisplayName}: {step.Detail} ({FormatUtils.FormatDuration(step.Duration)})");
            return step;
        }

        // ------------------------------------------------------------------------------------------ cleanmgr
        public StepExecutionResult RunCleanmgr(EffectivePolicy policy, CancellationToken ct)
        {
            var step = new StepExecutionResult { StepId = "Cleanmgr", DisplayName = "Windows Disk Cleanup handlers" };
            string exe = SystemPaths.Exe("cleanmgr.exe");
            if (!File.Exists(exe))
            {
                step.Status = "Skipped";
                step.Detail = "cleanmgr.exe is not present on this edition.";
                _log.Write("Cleanmgr", step.Detail, WarLogSeverity.Warning);
                return step;
            }

            // cleanmgr is built for an interactive user: outside the SYSTEM service (an administrator console run)
            // it can wait forever on a hidden window. The native cleaner already covered every profile.
            if (WindowsSystemInspector.IsWindows && !WindowsSystemInspector.IsRunningAsSystem())
            {
                step.Status = "Skipped";
                step.Detail = "Disk Cleanup handlers run only in the SYSTEM service (use 'WinAutoRepair.exe trigger').";
                _log.Write("Cleanmgr", step.Detail);
                return step;
            }

            var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (CleanupGroup g in policy.Cleanup.EnabledGroups())
                foreach (string h in WarConstants.CleanmgrHandlers[g])
                    wanted.Add(h);

            List<string> applied = ConfigureVolumeCacheFlags(wanted);
            if (applied.Count == 0)
            {
                step.Status = "Skipped";
                step.Detail = "No Disk Cleanup handler selected or available.";
                return step;
            }

            _log.Write("Cleanmgr", $"Handlers ({applied.Count}): {string.Join("; ", applied)}");
            long before = _inspector.GetSystemDriveFreeBytes();
            ProcessRunResult r = ProcessRunner.Run(exe, "/sagerun:" + WarConstants.SageSetNumber.ToString(CultureInfo.InvariantCulture),
                EngineDefaults.CleanmgrTimeoutMinutes, ct);
            step.FreedBytes = Math.Max(0L, _inspector.GetSystemDriveFreeBytes() - before);
            step.ExitCode = r.ExitCode;
            step.Duration = r.Duration;

            if (r.Cancelled)
            {
                step.Status = "Interrupted";
                step.Detail = "Interrupted by shutdown or service stop.";
            }
            else if (!string.IsNullOrEmpty(r.LaunchError))
            {
                step.Status = "Failed";
                step.Detail = "Could not start cleanmgr.exe: " + r.LaunchError;
            }
            else if (r.TimedOut)
            {
                step.Status = "Warning";
                step.Detail = $"Timed out after {EngineDefaults.CleanmgrTimeoutMinutes} min; freed until then: {FormatUtils.FormatBytes(step.FreedBytes)}.";
            }
            else
            {
                step.Status = "Success";
                step.Detail = $"Freed {FormatUtils.FormatBytes(step.FreedBytes)} ({applied.Count} handlers).";
            }
            _log.Write("Cleanmgr", $"{step.DisplayName}: {step.Status} - {step.Detail} ({FormatUtils.FormatDuration(step.Duration)})", Severity(step));
            return step;
        }

        private List<string> ConfigureVolumeCacheFlags(HashSet<string> wantedHandlers)
        {
            var applied = new List<string>();
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return applied;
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
                                else
                                {
                                    handlerKey.DeleteValue(WarConstants.SageSetFlagName, throwOnMissingValue: false);
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            _log.Write("Cleanmgr", $"Could not configure handler '{subName}': {ex.Message}", WarLogSeverity.Verbose);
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
                                handlerKey?.DeleteValue(WarConstants.SageSetFlagName, throwOnMissingValue: false);
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        private static long CurrentLength(string path)
        {
            try
            {
                var fi = new FileInfo(path);
                return fi.Exists ? fi.Length : 0;
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>Lines of CBS.log written after <paramref name="offset"/> that contain <paramref name="marker"/>.</summary>
        private static List<string> ReadCbsLines(string cbsPath, long offset, string marker)
        {
            if (CurrentLength(cbsPath) < offset) offset = 0; // CBS.log was rotated during the run
            var list = new List<string>();
            if (!File.Exists(cbsPath)) return list;
            try
            {
                using (var fs = new FileStream(cbsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (offset > 0 && offset < fs.Length) fs.Seek(offset, SeekOrigin.Begin);
                    using (var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
                    {
                        string line;
                        while ((line = sr.ReadLine()) != null)
                            if (line.IndexOf(marker, StringComparison.Ordinal) >= 0) list.Add(line);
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
                _log.Write(component, "  > (output truncated)", WarLogSeverity.Verbose);
        }

        private static WarLogSeverity Severity(StepExecutionResult s)
        {
            return s.Status == "Failed" ? WarLogSeverity.Error : s.Status == "Warning" ? WarLogSeverity.Warning : WarLogSeverity.Info;
        }
    }
}
