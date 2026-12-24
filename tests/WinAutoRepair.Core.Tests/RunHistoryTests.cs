using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using WinAutoRepair.Core;
using Xunit;

namespace WinAutoRepair.Core.Tests
{
    /// <summary>What "WinAutoRepair.exe history", "status" and the summary file say about past runs.</summary>
    public class RunHistoryTests
    {
        private static string[] Lines(SimulatedDevice d) => RunHistory.Load(d.State)
            .Select(r => $"{d.Inspector.ToLocal(r.StartedUtc):MM-dd HH:mm} {r.Reason} {r.Mode} {r.Result}").ToArray();

        [Fact]
        public void The_Last_Ten_Runs_Are_Listed_Newest_First()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            d.Live(TimeSpan.FromDays(12));
            string[] lines = Lines(d);
            Assert.Equal(10, lines.Length);
            Assert.Equal("12-19 02:00 Scheduled Full Success", lines[0]);
            Assert.Equal("12-10 02:00 Scheduled Full Success", lines[9]);
        }

        [Fact]
        public void A_Run_Is_Listed_With_What_It_Did()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            d.Tools.OnDism = (operation, _) =>
            {
                d.Pass(TimeSpan.FromMinutes(20));
                return new StepExecutionResult { DisplayName = "DISM " + operation, Status = "Success", HealthCode = "Repaired", FreedBytes = 5000, RebootRequired = true };
            };
            d.Engine.ExecuteCycle(d.Policy, new PendingCyclePlan { Reason = "Manual", EffectiveMode = AgentOperationMode.RepairOnly }, CancellationToken.None);

            RunRecord run = Assert.Single(RunHistory.Load(d.State));
            Assert.Equal(TimeSpan.FromMinutes(20), run.EndedUtc - run.StartedUtc);
            Assert.Equal((5000, true), (run.FreedBytes, run.RestartRequired));
            Assert.Contains("DISM RestoreHealth=Success/Repaired", run.Summary);
        }

        [Fact]
        public void A_Cleanup_For_Low_Disk_Space_Is_Listed_Too()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            d.Policy.LowDiskSpace.Enabled = true;
            d.Inspector.FreeBytes = 1024 * 1024 * 1024L;
            d.Live(TimeSpan.FromMinutes(5));
            Assert.Equal(new[] { "12-07 10:00 LowDiskSpace CleanupOnly Warning" }, Lines(d));
        }

        [Fact]
        public void A_Run_That_Took_The_Agent_Down_Is_Shown_With_Its_Own_Start_And_Reason()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            d.Live(TimeSpan.FromHours(20)); // the run of 02:00 is fine
            d.State.SetInt("PendingServiceTrigger", 1);
            d.Tools.OnSfc = (_, __) => throw new InvalidOperationException("crash");
            Assert.Throws<InvalidOperationException>(() => d.Live(TimeSpan.FromMinutes(5))); // 06:00
            d.Tools.OnSfc = null;
            d.StartService();
            d.Live(TimeSpan.FromMinutes(5));

            Assert.Equal(new[] { "12-08 06:00 ServiceTrigger Full Failed", "12-08 02:00 Scheduled Full Success" }, Lines(d));
            AgentStatusReport status = d.Engine.BuildStatusReport(d.Policy);
            Assert.Equal(("ServiceTrigger", "2026-12-08 06:00:00", "Failed"), (status.LastRunReason, status.LastRunStart, status.LastRunResult));
            Assert.Equal("2026-12-08 02:00:00", status.LastSuccess);
        }

        [Fact]
        public void A_Run_Cancelled_From_The_Console_Is_Shown_With_Its_Own_Start_And_Reason()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            d.Live(TimeSpan.FromHours(20));
            using (var ctrlC = new CancellationTokenSource())
            {
                d.Tools.OnSfc = (_, __) => { ctrlC.Cancel(); return new StepExecutionResult { DisplayName = "SFC", Status = "Interrupted" }; };
                Assert.Equal(1223, d.Engine.ExecuteCycle(d.Policy, new PendingCyclePlan { Reason = "Manual", FromConsole = true }, ctrlC.Token));
            }

            Assert.Equal("12-08 06:00 Manual Full Cancelled", Lines(d)[0]);
            AgentStatusReport status = d.Engine.BuildStatusReport(d.Policy);
            Assert.Equal(("Manual", "2026-12-08 06:00:00", "Cancelled"), (status.LastRunReason, status.LastRunStart, status.LastRunResult));
        }

        [Fact]
        public void A_Run_That_Continues_After_A_Restart_Is_One_Line()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            using (var shutdown = new CancellationTokenSource())
            {
                d.Tools.OnSfc = (_, __) => { shutdown.Cancel(); return new StepExecutionResult { DisplayName = "SFC", Status = "Interrupted" }; };
                d.Engine.ExecuteCycle(d.Policy, new PendingCyclePlan { Reason = "ServiceTrigger" }, shutdown.Token);
            }
            Assert.Empty(Lines(d));
            d.Tools.OnSfc = null;
            d.Restart();
            d.Live(TimeSpan.FromMinutes(20));
            Assert.EndsWith("Resume Full Success", Assert.Single(Lines(d)));
        }

        [Fact]
        public void A_Damaged_History_Is_Replaced_By_The_Next_Run()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            foreach (string damaged in new[] { "[{\"startedUtc\":", "7", "[1, null]" })
            {
                d.State.SetString("RunHistory", damaged);
                Assert.Empty(RunHistory.Load(d.State));
            }
            d.Engine.ExecuteCycle(d.Policy, new PendingCyclePlan { Reason = "Manual" }, CancellationToken.None);
            Assert.Single(RunHistory.Load(d.State));
        }

        [Fact]
        public void A_Long_Summary_Is_Shortened_Only_In_The_History()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            d.Tools.OnDism = (operation, _) => new StepExecutionResult { DisplayName = new string('x', 900), Status = "Success" };
            d.Engine.ExecuteCycle(d.Policy, new PendingCyclePlan { Reason = "Manual" }, CancellationToken.None);
            string shortened = Assert.Single(RunHistory.Load(d.State)).Summary;
            Assert.Equal(300, shortened.Length);
            Assert.EndsWith("...", shortened);
            Assert.True(d.State.GetString("LastRunSummary").Length > 900);
        }

        [Fact]
        public void The_Summary_File_Has_The_History_With_The_Run_That_Just_Ended()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            d.Live(TimeSpan.FromDays(2));
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(d.Log.LogDirectory, WarConstants.SummaryJsonFileName)));
            Assert.Equal("1.1", doc.RootElement.GetProperty("schemaVersion").GetString());
            List<JsonElement> history = doc.RootElement.GetProperty("history").EnumerateArray().ToList();
            Assert.Equal(2, history.Count);
            Assert.Equal(doc.RootElement.GetProperty("lastRun").GetProperty("startedUtc").GetString(), history[0].GetProperty("startedUtc").GetString());
            Assert.Equal("Success", history[0].GetProperty("result").GetString());
        }

        [Fact]
        public void The_Summary_File_Never_Disappears_While_It_Is_Replaced()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            void run() => d.Engine.ExecuteCycle(d.Policy, new PendingCyclePlan { Reason = "Manual" }, CancellationToken.None);
            run();
            string file = Path.Combine(d.Log.LogDirectory, WarConstants.SummaryJsonFileName);
            bool done = false;
            int missing = 0;
            var watcher = new Thread(() => { while (!Volatile.Read(ref done)) if (!File.Exists(file)) missing++; });
            watcher.Start();
            for (int i = 0; i < 150; i++) run();
            Volatile.Write(ref done, true);
            watcher.Join();
            Assert.Equal(0, missing);
        }

        [Fact]
        public void A_Reader_That_Has_The_Summary_File_Open_For_A_Moment_Does_Not_Cost_The_New_One()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            d.Engine.ExecuteCycle(d.Policy, new PendingCyclePlan { Reason = "Manual" }, CancellationToken.None);
            string file = Path.Combine(d.Log.LogDirectory, WarConstants.SummaryJsonFileName);
            using (var opened = new ManualResetEventSlim())
            {
                var reader = new Thread(() =>
                {
                    using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        opened.Set();
                        Thread.Sleep(300);
                    }
                });
                reader.Start();
                opened.Wait();
                d.Engine.ExecuteCycle(d.Policy, new PendingCyclePlan { Reason = "OnDemand" }, CancellationToken.None);
                reader.Join();
            }
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(file));
            Assert.Equal("OnDemand", doc.RootElement.GetProperty("lastRun").GetProperty("reason").GetString());
            Assert.Empty(Directory.GetFiles(d.Log.LogDirectory, "*.tmp"));
        }

        [Fact]
        public void The_Uninstall_Protection_Is_Unknown_To_A_Caller_Who_May_Not_Read_It()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            var store = new DictionaryPolicyValueProvider();
            Assert.False(d.Engine.BuildStatusReport(PolicyLoader.Load(store)).UninstallProtection);
            store.Deny("UninstallProtection"); // what a standard user gets from Windows
            Assert.Null(d.Engine.BuildStatusReport(PolicyLoader.Load(store)).UninstallProtection);
        }
    }
}
