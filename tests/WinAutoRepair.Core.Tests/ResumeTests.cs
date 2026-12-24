using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using WinAutoRepair.Core;
using Xunit;

namespace WinAutoRepair.Core.Tests
{
    /// <summary>Cycles that a restart cuts in two, and repairs that wait for one.</summary>
    public class ResumeTests
    {
        private static StepExecutionResult Sfc(string status, string health = "") =>
            new StepExecutionResult { DisplayName = "SFC /scannow", Status = status, HealthCode = health };

        /// <summary>Runs a repair that Windows interrupts while the given SFC pass runs.</summary>
        private static void RepairInterruptedAtSfcPass(SimulatedDevice d, int interruptedPass, AgentOperationMode mode = AgentOperationMode.RepairOnly)
        {
            using (var shutdown = new CancellationTokenSource())
            {
                int pass = 0;
                d.Tools.OnSfc = (verifyOnly, ct) =>
                {
                    if (++pass < interruptedPass) return Sfc("Success", "Repaired");
                    shutdown.Cancel();
                    return Sfc("Interrupted");
                };
                d.Engine.ExecuteCycle(d.Policy, new PendingCyclePlan { Reason = "Scheduled", EffectiveMode = mode }, shutdown.Token);
            }
            Assert.Equal("Interrupted", d.State.GetString("RunState"));
            d.Tools.OnSfc = null;
            d.Tools.OnDism = null;
            d.Tools.Calls.Clear();
        }

        private static List<string> Reasons(IEnumerable<string> runs) => runs.Select(r => r.Split(' ')[0]).ToList();

        [Fact]
        public void The_Second_Sfc_Pass_Is_Not_Lost_When_Windows_Restarts_In_Between()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            RepairInterruptedAtSfcPass(d, interruptedPass: 2);

            d.Restart();
            Assert.Equal(new[] { "Resume" }, Reasons(d.Live(TimeSpan.FromMinutes(10), 1)));

            Assert.Equal(new[] { "SFC:ScanNow" }, d.Tools.Calls);
            Assert.Contains("(pass 2)", d.State.GetString("LastRunSummary"));
        }

        [Fact]
        public void A_Resumed_Cycle_Reports_The_Work_Done_Before_The_Restart()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            RepairInterruptedAtSfcPass(d, interruptedPass: 1, mode: AgentOperationMode.Full);

            d.Restart();
            d.Live(TimeSpan.FromMinutes(10), 1);

            Assert.Equal(new[] { "SFC:ScanNow", "DISM:StartComponentCleanup" }, d.Tools.Calls);
            Assert.Equal((120 + 250) * 1024L * 1024L, d.State.GetLong("LastRunFreedBytes"));
            string summary = d.State.GetString("LastRunSummary");
            Assert.Contains("DISM RestoreHealth=Success/Repaired", summary);
            Assert.Contains("Disk cleanup=Success (120.0 MB)", summary);
        }

        [Theory]
        [InlineData(true, 0)]  // the restart that DISM asked for already happened
        [InlineData(false, 1)] // only the service restarted: Windows still needs it
        public void A_Restart_That_A_Finished_Step_Asked_For_Is_Reported_Until_It_Happens(bool windowsRestarts, int restartRequired)
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            d.Tools.OnDism = (operation, ct) => new StepExecutionResult { DisplayName = "DISM " + operation, Status = "Success", RebootRequired = true };
            RepairInterruptedAtSfcPass(d, interruptedPass: 1);

            if (windowsRestarts) d.Restart(); else d.StartService();
            Assert.Equal(new[] { "Resume" }, Reasons(d.Live(TimeSpan.FromMinutes(10), 1)));

            Assert.Equal(restartRequired, d.State.GetInt("LastRunRebootRequired", -1));
        }

        [Fact]
        public void A_Cycle_Interrupted_Under_Version_1_1_0_Does_Not_Repeat_Its_Steps()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            d.State.SetString("RunState", "Interrupted");
            d.State.SetInt("ActiveMode", (int)AgentOperationMode.RepairOnly);
            d.State.SetString("ActiveBootId", "B126");
            d.State.SetString("CompletedSteps", "DISM_RestoreHealth");

            Assert.Equal(new[] { "Resume" }, Reasons(d.Live(TimeSpan.FromMinutes(5), 1)));

            Assert.Equal(new[] { "SFC:ScanNow" }, d.Tools.Calls);
            Assert.Equal("", d.State.GetString("CompletedSteps"));
        }

        [Fact]
        public void A_Clock_Correction_Is_Not_A_Restart()
        {
            using var d = new SimulatedDevice("2019-01-01 00:20"); // the clock is not set yet
            d.Policy.Agent.Enabled = false;
            d.Inspector.PendingReboot.Add("CBS");
            d.Engine.ExecuteCycle(d.Policy, new PendingCyclePlan { Reason = "Manual", EffectiveMode = AgentOperationMode.RepairOnly }, CancellationToken.None);

            d.SetClock("2026-12-07 10:00");
            Assert.Empty(d.Live(TimeSpan.FromHours(12))); // Windows still waits for the restart

            d.Inspector.PendingReboot.Clear();
            d.Restart();
            Assert.Equal(new[] { "DeferredReboot" }, Reasons(d.Live(TimeSpan.FromMinutes(10), 1)));
        }

        [Fact]
        public void A_Deferred_Repair_Runs_After_The_Restart_Even_If_The_Clock_Moved_Back()
        {
            using var d = new SimulatedDevice("2028-03-01 10:00");
            d.Policy.Agent.Enabled = false;
            d.Inspector.PendingReboot.Add("CBS");
            d.Engine.ExecuteCycle(d.Policy, new PendingCyclePlan { Reason = "Manual", EffectiveMode = AgentOperationMode.RepairOnly }, CancellationToken.None);

            d.Inspector.PendingReboot.Clear();
            d.Restart();
            d.SetClock("2026-12-07 10:00");
            Assert.Equal(new[] { "DeferredReboot" }, Reasons(d.Live(TimeSpan.FromMinutes(10), 1)));
        }

        [Fact]
        public void A_Repair_Deferred_By_Version_1_1_0_Runs_After_The_Restart()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            d.Policy.Agent.Enabled = false;
            d.State.SetUtcDate("DeferredRepairSinceUtc", d.Inspector.UtcNow); // it recorded only the time
            Assert.Empty(d.Live(TimeSpan.FromHours(1)));

            d.Restart();
            Assert.Equal(new[] { "DeferredReboot" }, Reasons(d.Live(TimeSpan.FromMinutes(10), 1)));
        }

        [Fact]
        public void A_Cycle_Whose_Process_Died_Is_Not_Resumed_Because_The_Clock_Changed()
        {
            using var d = new SimulatedDevice("2019-01-01 00:20");
            d.State.SetString("RunState", "Running");
            d.State.SetString("ActiveBootId", d.Inspector.CurrentBootId);
            d.State.SetUtcDate("ActiveStartedUtc", d.Inspector.UtcNow);

            d.SetClock("2026-12-07 10:00");
            Assert.Empty(d.Live(TimeSpan.FromHours(1)));
            Assert.Equal("Failed", d.State.GetString("LastRunResult"));
        }

        [Fact]
        public void Waking_Up_With_A_Wrong_Clock_Does_Not_Hold_A_Catch_Up()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            d.Live(TimeSpan.FromHours(1));

            d.SetClock("2028-03-01 10:00"); // the clock is wrong for a moment when the device wakes up
            d.Engine.NotifySystemWakeOrResume();
            d.SetClock("2026-12-08 10:00");

            Assert.Equal(new[] { "CatchUp 2026-12-08 10:05" }, d.Live(TimeSpan.FromMinutes(30)));
        }

        [Fact]
        public void The_Second_Sfc_Pass_Waits_When_The_First_One_Needs_A_Restart()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            d.Tools.OnSfc = (verifyOnly, ct) => new StepExecutionResult { DisplayName = "SFC /scannow", Status = "Success", HealthCode = "Repaired", RebootRequired = true };

            d.Engine.ExecuteCycle(d.Policy, new PendingCyclePlan { Reason = "Manual", EffectiveMode = AgentOperationMode.RepairOnly }, CancellationToken.None);

            Assert.Equal(new[] { "DISM:RestoreHealth", "SFC:ScanNow" }, d.Tools.Calls);
            Assert.Equal(1, d.State.GetInt("LastRunRebootRequired"));
        }

        [Fact]
        public void A_Failed_Step_Shows_Its_Error_Code_In_The_Summary()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            d.Tools.OnDism = (operation, ct) => new StepExecutionResult { DisplayName = "DISM " + operation, Status = "Failed", ExitCode = unchecked((int)0x800F081F), HealthCode = "" };

            d.Engine.ExecuteCycle(d.Policy, new PendingCyclePlan { Reason = "Manual", EffectiveMode = AgentOperationMode.RepairOnly }, CancellationToken.None);

            Assert.Contains("DISM RestoreHealth=Failed (0x800F081F)", d.State.GetString("LastRunSummary"));
        }
    }
}
