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
        /// <summary>chkdsk /scan: online check of the file system of the system drive.</summary>
        StepExecutionResult RunCheckDisk(CancellationToken ct);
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

        private static string CbsLogPath => Path.Combine(SystemPaths.WindowsDir, @"Logs\CBS\CBS.log");

        public WindowsToolExecutor(IWarLogger log, ISystemInspector inspector)
        {
            _log = log;
            _inspector = inspector;
        }

        // ------------------------------------------------------------------------------------------------- DISM
        public StepExecutionResult RunDism(EffectivePolicy policy, string operation, CancellationToken ct)
        {
            bool restore = operation == "RestoreHealth";
            bool componentCleanup = operation == ToolCommand.ComponentCleanup;
            string args = ToolCommand.Dism(policy, operation, Path.Combine(_log.LogDirectory, WarConstants.DismLogFileName));
            int timeout = ToolOutcome.DismTimeoutMinutes(operation);
            long freeBefore = _inspector.GetSystemDriveFreeBytes();
            long cbsOffset = CurrentLength(CbsLogPath);

            _log.Write("DISM", $"Running: dism.exe {args} (timeout {timeout} min)");
            ProcessRunResult r = ProcessRunner.Run(SystemPaths.Exe("dism.exe"), args, timeout, ct);
            LogToolLines("DISM", r.OutputLines);

            long freed = componentCleanup ? FreedSince(freeBefore) : 0;
            return Report("DISM", ToolOutcome.Dism(operation, r, restore ? ReadCbsLines(cbsOffset, "Corruption:") : null, freed));
        }

        // -------------------------------------------------------------------------------------------------- SFC
        public StepExecutionResult RunSfc(bool verifyOnly, CancellationToken ct, bool appendLog = false)
        {
            string arg = verifyOnly ? "/verifyonly" : "/scannow";
            long cbsOffset = CurrentLength(CbsLogPath);

            _log.Write("SFC", $"Running: sfc.exe {arg} (timeout {EngineDefaults.SfcTimeoutMinutes} min)");
            ProcessRunResult r = ProcessRunner.Run(SystemPaths.Exe("sfc.exe"), arg, EngineDefaults.SfcTimeoutMinutes, ct);
            LogToolLines("SFC", r.OutputLines);

            List<string> srLines = ReadCbsLines(cbsOffset, "[SR]");
            if (!r.Cancelled) ExportSfcLog(arg, srLines, appendLog);
            return Report("SFC", ToolOutcome.Sfc(verifyOnly, r, srLines, SfcMessageCatalog.LoadInstalled()));
        }

        private void ExportSfcLog(string arg, IReadOnlyCollection<string> srLines, bool append)
        {
            try
            {
                var export = new List<string>(srLines.Count + 3);
                string path = Path.Combine(_log.LogDirectory, WarConstants.SfcLogFileName);
                append = append && File.Exists(path);
                if (append) export.Add(string.Empty);
                export.Add($"WinAutoRepair {WarConstants.Version} - CBS.log [SR] lines - sfc.exe {arg} - {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                export.Add(new string('-', 88));
                export.AddRange(srLines);
                if (append) File.AppendAllLines(path, export, new UTF8Encoding(false));
                else File.WriteAllLines(path, export, new UTF8Encoding(true));
            }
            catch (Exception ex)
            {
                _log.Write("SFC", $"Could not write {WarConstants.SfcLogFileName}: {ex.Message}", WarLogSeverity.Warning);
            }
        }

        // ----------------------------------------------------------------------------------------------- chkdsk
        public StepExecutionResult RunCheckDisk(CancellationToken ct)
        {
            string drive = SystemPaths.SystemDrive.TrimEnd('\\');
            string format = "unknown";
            try { format = new DriveInfo(SystemPaths.SystemDrive).DriveFormat; } catch { }
            if (!string.Equals(format, "NTFS", StringComparison.OrdinalIgnoreCase))
            {
                return Report("ChkDsk", new StepExecutionResult
                {
                    StepId = "CheckDisk",
                    DisplayName = "File system check (chkdsk /scan)",
                    Status = "Skipped",
                    Detail = $"The online check needs NTFS; the file system of {drive} is {format}."
                });
            }

            _log.Write("ChkDsk", $"Running: chkdsk.exe {drive} /scan (timeout {EngineDefaults.CheckDiskTimeoutMinutes} min)");
            ProcessRunResult r = ProcessRunner.Run(SystemPaths.Exe("chkdsk.exe"), drive + " /scan", EngineDefaults.CheckDiskTimeoutMinutes, ct);
            StepExecutionResult step = ToolOutcome.CheckDisk(drive, r);
            LogToolLines("ChkDsk", r.OutputLines, step.Status == "Warning" ? WarLogSeverity.Info : WarLogSeverity.Verbose);
            return Report("ChkDsk", step);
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
            var cleaner = new DiskCleaner(dryRun, log: _log, exclusions: PathExclusions.Parse(policy.Cleanup.ExcludedPaths, profiles));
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

        private long FreedSince(long before)
        {
            long now = _inspector.GetSystemDriveFreeBytes();
            return before < 0 || now < before ? 0 : now - before;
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

            PathExclusions exclusions = PathExclusions.Parse(policy.Cleanup.ExcludedPaths, SystemPaths.UserProfiles());
            var wanted = new HashSet<string>(CleanmgrHandlers.Select(policy.Cleanup, exclusions, RegisteredFolders), StringComparer.OrdinalIgnoreCase);
            List<string> spared = CleanmgrHandlers.Select(policy.Cleanup, PathExclusions.None, RegisteredFolders).Where(h => !wanted.Contains(h)).ToList();
            if (spared.Count > 0)
                _log.Write("Cleanmgr", $"Handlers skipped because they work in an excluded folder: {string.Join("; ", spared)}");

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
            step.FreedBytes = FreedSince(before);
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
            return Report("Cleanmgr", step);
        }

        /// <summary>The folders that Windows registers for a Disk Cleanup handler, separated by '|', or null.</summary>
        private static string RegisteredFolders(string handler)
        {
            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey key = hklm.OpenSubKey(WarConstants.VolumeCachesKey + "\\" + handler, writable: false))
                {
                    object folder = key?.GetValue("Folder");
                    return folder is string[] list ? string.Join("|", list) : folder as string;
                }
            }
            catch
            {
                return null;
            }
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
        private static List<string> ReadCbsLines(long offset, string marker)
        {
            if (CurrentLength(CbsLogPath) < offset) offset = 0; // CBS.log was rotated during the run
            var list = new List<string>();
            if (!File.Exists(CbsLogPath)) return list;
            try
            {
                using (var fs = new FileStream(CbsLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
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

        private void LogToolLines(string component, IReadOnlyList<string> lines, WarLogSeverity severity = WarLogSeverity.Verbose)
        {
            const int max = 350;
            foreach (string line in lines.Take(max))
                _log.Write(component, "  > " + line, severity);
            if (lines.Count > max)
                _log.Write(component, "  > (output truncated)", severity);
        }

        private StepExecutionResult Report(string component, StepExecutionResult step)
        {
            if (step.Status != "Interrupted")
                _log.Write(component, $"{step.DisplayName}: {step.Status} - {step.Detail} ({FormatUtils.FormatDuration(step.Duration)})", Severity(step));
            return step;
        }

        private static WarLogSeverity Severity(StepExecutionResult s)
        {
            return s.Status == "Failed" ? WarLogSeverity.Error : s.Status == "Warning" ? WarLogSeverity.Warning : WarLogSeverity.Info;
        }
    }
}
