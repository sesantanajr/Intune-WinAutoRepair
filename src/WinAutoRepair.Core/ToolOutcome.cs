using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace WinAutoRepair.Core
{
    /// <summary>Command lines of the Windows tools.</summary>
    internal static class ToolCommand
    {
        internal const string ComponentCleanup = "StartComponentCleanup";

        internal static string Dism(EffectivePolicy policy, string operation, string logPath)
        {
            bool restore = operation == "RestoreHealth";
            var args = new StringBuilder("/Online /Cleanup-Image /").Append(operation);
            if (restore)
            {
                foreach (string entry in (policy.Repair.RepairSource ?? string.Empty).Split(';'))
                {
                    string source = entry.Trim().Trim('"');
                    if (source.Length > 0) args.Append(" /Source:").Append(Quote(source));
                }
                if (policy.Repair.LimitAccess) args.Append(" /LimitAccess");
            }
            if (operation == ComponentCleanup && policy.Cleanup.ResetBase) args.Append(" /ResetBase");
            if (restore || operation == ComponentCleanup) args.Append(" /NoRestart");
            return args.Append(" /English /LogPath:").Append(Quote(logPath)).Append(" /LogLevel:3").ToString();
        }

        /// <summary>
        /// Quotes a value the way CommandLineToArgvW reads it back: a backslash before a quotation mark escapes it, so the ones
        /// at the end of a folder ("D:\win11\") are doubled. Otherwise the folder would swallow every option after it.
        /// </summary>
        private static string Quote(string value)
        {
            var quoted = new StringBuilder("\"");
            int backslashes = 0;
            foreach (char c in value)
            {
                if (c == '\\') { backslashes++; continue; }
                quoted.Append('\\', c == '"' ? backslashes * 2 + 1 : backslashes).Append(c);
                backslashes = 0;
            }
            return quoted.Append('\\', backslashes * 2).Append('"').ToString();
        }
    }

    /// <summary>Turns the result of a tool into a step of the cycle: what happened and what the administrator can do.</summary>
    internal static class ToolOutcome
    {
        internal static int DismTimeoutMinutes(string operation)
            => operation == ToolCommand.ComponentCleanup ? EngineDefaults.ComponentCleanupTimeoutMinutes : EngineDefaults.DismTimeoutMinutes;

        internal static StepExecutionResult Dism(string operation, ProcessRunResult run, IReadOnlyList<string> cbsSummaryLines, long freedBytes)
        {
            bool componentCleanup = operation == ToolCommand.ComponentCleanup;
            var step = new StepExecutionResult
            {
                StepId = componentCleanup ? "ComponentCleanup" : "DISM_" + operation,
                DisplayName = componentCleanup ? "Component store cleanup (WinSxS)" : "DISM " + operation,
                FreedBytes = freedBytes
            };
            if (!Finished(step, run, "dism.exe", DismTimeoutMinutes(operation))) return step;

            if (run.ExitCode == 3010) // ERROR_SUCCESS_REBOOT_REQUIRED
            {
                step.RebootRequired = true;
                return Set(step, "Warning", "", "Completed; a restart is required to finish.");
            }
            if (run.ExitCode != 0)
            {
                string code = string.Format(CultureInfo.InvariantCulture, "0x{0:X8}", run.ExitCode);
                WarConstants.DismErrorHints.TryGetValue(code, out string hint);
                return Set(step, "Failed", "", $"Exit code {run.ExitCode} ({code}). {hint}".TrimEnd());
            }
            if (componentCleanup)
                return Set(step, "Success", "", $"Superseded components removed ({FormatUtils.FormatBytes(freedBytes)} freed).");

            string health = DismClassifier.Classify(run.OutputLines, cbsSummaryLines);
            switch (health)
            {
                case "Healthy": return Set(step, "Success", health, "No component store corruption detected.");
                case "Repaired": return Set(step, "Success", health, "Component store corruption found and repaired (see CBS.log).");
                case "Completed": return Set(step, "Success", health, "Restore operation completed successfully.");
                case "Unrepaired": return Set(step, "Warning", health, "Component store corruption found; DISM did not repair all of it (see CBS.log).");
                case "Repairable": return Set(step, "Warning", health, "Component store corruption detected (repairable).");
                case "NonRepairable": return Set(step, "Failed", health, "Component store corruption that DISM cannot repair. " + WarConstants.ReinstallAdvice);
                default: return Set(step, "Success", health, "Completed successfully.");
            }
        }

        internal static StepExecutionResult Sfc(bool verifyOnly, ProcessRunResult run, IReadOnlyList<string> cbsSrLines, SfcMessageCatalog messages)
        {
            var step = new StepExecutionResult
            {
                StepId = verifyOnly ? "SFC_VerifyOnly" : "SFC",
                DisplayName = verifyOnly ? "SFC /verifyonly" : "SFC /scannow"
            };
            if (!Finished(step, run, "sfc.exe", EngineDefaults.SfcTimeoutMinutes)) return step;

            step.RebootRequired = messages.SaysRestartIsNeeded(run.OutputLines);
            string afterRestart = step.RebootRequired ? " A restart finishes the repair." : "";
            string result = SfcClassifier.Classify(run.OutputLines, cbsSrLines, messages);
            switch (result)
            {
                case "NoViolations": return Set(step, "Success", result, "No integrity violations found.");
                case "Repaired": return Set(step, "Success", result, "Corrupt system files were found and repaired." + afterRestart);
                case "CorruptionFound": return Set(step, "Warning", result, "Integrity violations found (verify only, nothing changed).");
                case "Unrepaired": return Set(step, "Failed", result, $"Corrupt files that could not be repaired. See {WarConstants.SfcLogFileName}." + afterRestart);
                case "StoreCorrupt": return Set(step, "Warning", result, "No integrity violations found, but the metadata of the component store is corrupt: DISM has to repair it first.");
                case "Busy": return Set(step, "Warning", result, "Another servicing or repair operation was running, so SFC did not check the files.");
                case "PendingReboot":
                    step.RebootRequired = true;
                    return Set(step, "Warning", result, "A system repair is pending and needs a restart.");
                case "Failed": return Set(step, "Failed", result, "SFC could not perform the requested operation.");
                default: return Set(step, "Warning", result, $"SFC finished (exit code {run.ExitCode}), but its result was not recognized. See {WarConstants.SfcLogFileName}.");
            }
        }

        /// <summary>
        /// chkdsk /scan repairs what it can while Windows runs and queues the rest for the next start. Exit codes 0 to 3 are the
        /// documented ones.
        /// </summary>
        internal static StepExecutionResult CheckDisk(string drive, ProcessRunResult run)
        {
            var step = new StepExecutionResult { StepId = "CheckDisk", DisplayName = "File system check (chkdsk /scan)" };
            if (!Finished(step, run, "chkdsk.exe", EngineDefaults.CheckDiskTimeoutMinutes)) return step;
            switch (run.ExitCode)
            {
                case 0:
                case 2: return Set(step, "Success", "Healthy", $"No file system errors on {drive}");
                case 1: return Set(step, "Success", "Repaired", $"File system errors on {drive} were found and fixed.");
                default: return Set(step, "Warning", "NeedsAttention",
                    $"The file system of {drive} needs attention (exit code {run.ExitCode}). Run 'chkdsk {drive} /spotfix' and restart; if it repeats, check the health of the disk.");
            }
        }

        private static bool Finished(StepExecutionResult step, ProcessRunResult run, string exe, int timeoutMinutes)
        {
            step.ExitCode = run.ExitCode;
            step.Duration = run.Duration;
            if (run.Cancelled) Set(step, "Interrupted", "", "Interrupted before it finished.");
            else if (!string.IsNullOrEmpty(run.LaunchError)) Set(step, "Failed", "Failed", $"Could not start {exe}: {run.LaunchError}");
            else if (run.TimedOut) Set(step, "Failed", "Failed", $"Timed out after {timeoutMinutes} minutes; process tree ended.");
            else return true;
            return false;
        }

        private static StepExecutionResult Set(StepExecutionResult step, string status, string healthCode, string detail)
        {
            step.Status = status;
            step.HealthCode = healthCode;
            step.Detail = detail;
            return step;
        }
    }
}
