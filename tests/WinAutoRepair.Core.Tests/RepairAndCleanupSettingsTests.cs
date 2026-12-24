using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using WinAutoRepair.Core;
using Xunit;

namespace WinAutoRepair.Core.Tests
{
    /// <summary>"Check the file system first" and "Never clean these folders or files".</summary>
    public class RepairAndCleanupSettingsTests
    {
        private static SimulatedDevice Run(AgentOperationMode mode, Action<SimulatedDevice> prepare = null)
        {
            var d = new SimulatedDevice("2026-12-07 10:00");
            d.Policy.Repair.CheckFileSystem = true;
            prepare?.Invoke(d);
            d.Engine.ExecuteCycle(d.Policy, new PendingCyclePlan { Reason = "Manual", EffectiveMode = mode }, CancellationToken.None);
            return d;
        }

        [Fact]
        public void The_File_System_Is_Checked_Before_The_Repair()
        {
            using var d = Run(AgentOperationMode.RepairOnly);
            Assert.Equal(new[] { "CheckDisk", "DISM:RestoreHealth", "SFC:ScanNow" }, d.Tools.Calls);
        }

        [Fact]
        public void A_Damaged_File_System_Is_Reported_And_The_Repair_Goes_On()
        {
            using var d = Run(AgentOperationMode.RepairOnly, x => x.Tools.OnCheckDisk = () => new StepExecutionResult { DisplayName = "File system check", Status = "Warning", HealthCode = "NeedsAttention" });
            Assert.Contains("DISM:RestoreHealth", d.Tools.Calls);
            Assert.Equal("Warning", d.State.GetString("LastRunResult"));
            Assert.Contains("NeedsAttention", d.State.GetString("LastRunSummary"));
        }

        [Fact]
        public void The_File_System_Is_Not_Checked_By_An_Audit_A_Cleanup_Or_A_Repair_That_Waits_For_A_Restart()
        {
            using var audit = Run(AgentOperationMode.AuditOnly);
            using var cleanup = Run(AgentOperationMode.CleanupOnly);
            using var deferred = Run(AgentOperationMode.RepairOnly, x => x.Inspector.PendingReboot.Add("CBS"));
            Assert.DoesNotContain("CheckDisk", audit.Tools.Calls.Concat(cleanup.Tools.Calls).Concat(deferred.Tools.Calls));
        }

        // ------------------------------------------------------------------ Windows Disk Cleanup next to excluded folders

        private static List<string> Handlers(string excluded, Func<string, string> registeredFolders = null)
            => CleanmgrHandlers.Select(new CleanupPolicy { ExcludedPaths = excluded }, PathExclusions.Parse(excluded, new[] { @"C:\Users\ana" }), registeredFolders ?? (_ => null)).ToList();

        [Fact]
        public void Disk_Cleanup_Handlers_That_Work_In_An_Excluded_Folder_Are_Skipped()
        {
            List<string> all = Handlers("");
            Assert.Contains("Temporary Files", all);
            Assert.Equal(new[] { "Temporary Files" }, all.Except(Handlers(@"%SystemRoot%\Temp\Vendor")));
            Assert.Equal(new[] { "Windows Error Reporting Files" }, all.Except(Handlers(@"%ProgramData%\Microsoft\Windows\WER\ReportQueue")));
            Assert.Equal(all, Handlers(@"D:\Data;%SystemRoot%\Installer"));
        }

        [Fact]
        public void The_Folders_That_Windows_Registers_For_A_Handler_Count_Too()
        {
            string registered(string handler) => handler == "Temporary Files" ? Environment.ExpandEnvironmentVariables(@"%SystemRoot%\Temp|%SystemRoot%\Logs")
                : handler == "Old ChkDsk Files" ? @"?:\FOUND.000|?:\FOUND.001"
                : handler == "Setup Log Files" ? Environment.ExpandEnvironmentVariables("%SystemRoot%") : null;
            List<string> all = Handlers("", registered);
            Assert.Equal(new[] { "Temporary Files" }, all.Except(Handlers(@"%SystemRoot%\Logs\Vendor", registered)));
            Assert.Equal(new[] { "Old ChkDsk Files" }, all.Except(Handlers(@"%SystemDrive%\FOUND.001", registered)));
        }

        [Fact]
        public void The_Folders_Of_Every_Disk_Cleanup_Handler_Are_Known()
        {
            foreach (string handler in WarConstants.CleanmgrHandlers.Values.SelectMany(h => h))
                Assert.True(CleanmgrHandlers.KnownFolders.ContainsKey(handler), handler);
        }
    }
}
