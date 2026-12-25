using System;
using System.Linq;
using System.Threading;
using WinAutoRepair.Core;
using Xunit;

namespace WinAutoRepair.Core.Tests
{
    /// <summary>"Clean up when disk space is low": below 10 GB, at most once every 24 hours.</summary>
    public class LowDiskSpaceTests
    {
        private const long GB = 1024L * 1024 * 1024;

        /// <summary>A device with little space, no schedule and nothing else to do. Monday 2026-12-07, 10:00.</summary>
        private static SimulatedDevice FullDevice()
        {
            var d = new SimulatedDevice("2026-12-07 10:00");
            d.Policy.Agent.Enabled = false;
            d.Policy.LowDiskSpace.Enabled = true;
            d.Inspector.FreeBytes = 8 * GB;
            return d;
        }

        [Fact]
        public void A_Cleanup_Starts_When_The_Free_Space_Falls_Below_The_Threshold()
        {
            using var d = FullDevice();
            d.Inspector.FreeBytes = 10 * GB;
            Assert.Empty(d.Live(TimeSpan.FromHours(1)));

            d.Inspector.FreeBytes = 10 * GB - 1;
            d.Tools.OnFileCleanup = () => d.Inspector.FreeBytes = 14 * GB;
            Assert.Equal(new[] { "LowDiskSpace 2026-12-07 11:00" }, d.Live(TimeSpan.FromDays(3)));
            Assert.Equal(new[] { "FileCleanup", "Cleanmgr", "DISM:StartComponentCleanup" }, d.Tools.Calls); // no repair
        }

        [Fact]
        public void A_Drive_That_Stays_Full_Is_Cleaned_Once_Per_Interval_And_Reported_Each_Time()
        {
            using var d = FullDevice();
            Assert.Equal(new[] { "LowDiskSpace 2026-12-07 10:00", "LowDiskSpace 2026-12-08 10:00", "LowDiskSpace 2026-12-09 10:00" }, d.Live(TimeSpan.FromHours(60)));
            Assert.Equal(3, d.Log.Events.Count(id => id == 1001));
            Assert.Contains(d.Log.Lines, l => l.Contains("8.00 GB free") && l.Contains("10 GB"));
        }

        [Fact]
        public void A_Cleanup_That_Solves_It_Raises_No_Warning()
        {
            using var d = FullDevice();
            d.Tools.OnFileCleanup = () => d.Inspector.FreeBytes = 14 * GB;
            Assert.Single(d.Live(TimeSpan.FromHours(1)));
            Assert.Contains(1000, d.Log.Events);
            Assert.DoesNotContain(1001, d.Log.Events);
        }

        [Fact]
        public void The_Interval_Counts_From_Any_Cleanup()
        {
            using var d = FullDevice();
            d.Inspector.FreeBytes = 50 * GB;
            d.Policy.Agent.Enabled = true;
            d.Policy.Schedule.Frequency = ScheduleFrequency.Weekly; // Wednesday 2026-12-09, 02:00
            Assert.Equal(new[] { "Scheduled 2026-12-09 02:00" }, d.Live(TimeSpan.FromHours(43)));

            d.Inspector.FreeBytes = 8 * GB; // Wednesday, 05:00
            Assert.Equal(new[] { "LowDiskSpace 2026-12-10 02:00" }, d.Live(TimeSpan.FromHours(24)));
        }

        [Fact]
        public void Maintenance_That_Comes_Due_During_A_Cleanup_Is_Not_Missed()
        {
            using var d = FullDevice();
            d.SetClock("2026-12-08 01:50");
            d.Policy.Agent.Enabled = true;
            d.Policy.Schedule.CatchUpIfMissed = false;
            d.Tools.OnFileCleanup = () => d.Pass(TimeSpan.FromMinutes(50));

            Assert.Equal(new[] { "LowDiskSpace 2026-12-08 02:40", "Scheduled 2026-12-08 03:35" }, d.Live(TimeSpan.FromMinutes(30)));
        }

        [Fact]
        public void Maintenance_That_Comes_Due_During_Two_Runs_In_A_Row_Is_Not_Missed()
        {
            using var d = FullDevice();
            d.SetClock("2026-12-08 01:50");
            d.Policy.Agent.Enabled = true;
            d.Policy.Schedule.CatchUpIfMissed = false;
            d.Tools.OnFileCleanup = () =>
            {
                d.Pass(TimeSpan.FromMinutes(50));
                d.Tools.OnFileCleanup = () => d.Pass(TimeSpan.FromMinutes(40));
                d.State.SetInt("PendingServiceTrigger", 1);
            };

            Assert.Equal(new[] { "LowDiskSpace", "ServiceTrigger", "Scheduled" }, d.Live(TimeSpan.FromMinutes(30)).Select(r => r.Split(' ')[0]));
        }

        [Fact]
        public void Maintenance_That_Was_Held_Back_Long_After_A_Cleanup_Is_Missed()
        {
            using var d = FullDevice();
            d.SetClock("2026-12-08 01:50");
            d.Policy.Agent.Enabled = true;
            d.Policy.Schedule.CatchUpIfMissed = false;
            d.Tools.OnFileCleanup = () =>
            {
                d.Pass(TimeSpan.FromMinutes(50));
                d.Inspector.Power = new PowerSnapshot { HasBattery = true, OnAcPower = false, BatteryPercent = 5 };
            };
            Assert.Single(d.Live(TimeSpan.FromMinutes(60)));
            Assert.Contains(d.Log.Lines, l => l.Contains("was missed and catch-up is off"));
        }

        [Fact]
        public void It_Does_Not_Hide_The_Result_Of_The_Last_Maintenance()
        {
            using var d = FullDevice();
            d.Inspector.FreeBytes = 50 * GB;
            d.Policy.Agent.Enabled = true;
            d.Tools.OnDism = (operation, _) => new StepExecutionResult { DisplayName = "DISM " + operation, Status = "Failed", ExitCode = unchecked((int)0x800F081F) };
            Assert.Equal(new[] { "Scheduled 2026-12-08 02:00" }, d.Live(TimeSpan.FromHours(20)));
            string[] Results() => new[] { "LastRunResult", "LastRunSummary", "LastRunReason", "LastRunStartUtc", "LastRunEndUtc", "LastSuccessUtc", "LastRunFreedBytes" }
                .Select(name => d.State.GetString(name, "-")).ToArray();
            string[] before = Results();
            Assert.Equal("Failed", before[0]);

            d.Tools.OnDism = null;
            d.Policy.Schedule.Frequency = ScheduleFrequency.MonthlyDay; // not before the 15th
            d.Inspector.FreeBytes = 8 * GB;
            Assert.Equal(new[] { "LowDiskSpace 2026-12-09 02:00" }, d.Live(TimeSpan.FromHours(24)));

            Assert.Equal(before, Results());
            Assert.Equal("Idle", d.State.GetString("RunState"));
        }

        [Fact]
        public void It_Never_Starts_In_Audit_Mode_Or_Without_A_Cleanup_Group_Or_Without_Knowing_The_Free_Space()
        {
            using var audit = FullDevice();
            audit.Policy.Agent.OperationMode = AgentOperationMode.AuditOnly;
            Assert.Empty(audit.Live(TimeSpan.FromHours(1)));

            using var noGroup = FullDevice();
            CleanupPolicy c = noGroup.Policy.Cleanup;
            c.TempFiles = c.BrowserCaches = c.WindowsUpdateFiles = c.ErrorReportsAndLogs = c.SystemCaches = c.RecycleBin = false;
            Assert.Empty(noGroup.Live(TimeSpan.FromHours(1)));

            using var unknown = FullDevice();
            unknown.Inspector.FreeBytes = -1;
            Assert.Empty(unknown.Live(TimeSpan.FromHours(1)));
        }

        [Fact]
        public void A_Drive_Without_A_Single_Free_Byte_Is_Cleaned()
        {
            using var d = FullDevice();
            d.Inspector.FreeBytes = 0;
            Assert.Single(d.Live(TimeSpan.FromHours(1)));
        }

        [Fact]
        public void The_Status_Shows_The_Threshold_The_Free_Space_And_The_Last_Cleanup()
        {
            using var d = FullDevice();
            d.Live(TimeSpan.FromHours(1));
            AgentStatusReport on = d.Engine.BuildStatusReport(d.Policy);
            Assert.Equal("Below 10 GB free, at most every 24 h", on.LowDiskSpaceCleanup);
            Assert.Equal("8.00 GB", on.SystemDriveFree);
            Assert.Equal("2026-12-07 10:00:00", on.LastCleanup);

            d.Policy.LowDiskSpace.Enabled = false;
            Assert.Equal("Off", d.Engine.BuildStatusReport(d.Policy).LowDiskSpaceCleanup);
        }

        [Fact]
        public void It_Follows_The_Conditions_Of_The_Other_Policies()
        {
            using var d = FullDevice();
            d.Inspector.Power = new PowerSnapshot { HasBattery = true, OnAcPower = false, BatteryPercent = 12 };
            Assert.Empty(d.Live(TimeSpan.FromHours(1)));
            d.Inspector.Power = new PowerSnapshot { HasBattery = true, OnAcPower = true, BatteryPercent = 13 };
            d.Policy.UserActivity.Enabled = true;
            d.Inspector.UserActive = true;
            Assert.Empty(d.Live(TimeSpan.FromHours(1)));
            d.Inspector.UserActive = false;
            Assert.Single(d.Live(TimeSpan.FromHours(1)));
        }

        [Fact]
        public void After_A_Restart_It_Waits_For_The_Boot_Delay()
        {
            using var d = FullDevice();
            d.Restart(); // 10:02
            Assert.Equal(new[] { "LowDiskSpace 2026-12-07 10:07" }, d.Live(TimeSpan.FromMinutes(20), stepMinutes: 1));
        }

        [Fact]
        public void A_Cleanup_Cut_By_A_Shutdown_Starts_Again_Instead_Of_Being_Resumed()
        {
            using var d = FullDevice();
            using (var shutdown = new CancellationTokenSource())
            {
                d.Tools.OnFileCleanup = shutdown.Cancel;
                d.Engine.TryExecuteCycle(d.Policy, d.Engine.SyncPolicyAndEvaluate(d.Policy), shutdown.Token, out _);
            }
            d.Tools.OnFileCleanup = null;
            d.Restart();

            Assert.StartsWith("LowDiskSpace", Assert.Single(d.Live(TimeSpan.FromHours(1))));
            Assert.Equal("NeverRun", d.Engine.BuildStatusReport(d.Policy).LastRunResult);
        }

        [Fact]
        public void A_Cleanup_That_Takes_The_Agent_Down_Is_Not_Repeated_Before_The_Interval()
        {
            using var d = FullDevice();
            d.Tools.OnFileCleanup = () => throw new InvalidOperationException("crash");
            Assert.Throws<InvalidOperationException>(() => d.Live(TimeSpan.FromMinutes(5)));
            d.Tools.OnFileCleanup = null;
            d.StartService(); // Windows starts the service again after a crash

            Assert.Equal("LowDiskSpace 2026-12-08 10:00", Assert.Single(d.Live(TimeSpan.FromHours(30))));
            Assert.Contains(1002, d.Log.Events);
            Assert.Equal("NeverRun", d.Engine.BuildStatusReport(d.Policy).LastRunResult);
        }

        [Fact]
        public void A_Cleanup_Recorded_By_A_Wrong_Clock_Does_Not_Block_The_Next_One()
        {
            using var d = FullDevice();
            d.State.SetUtcDate("LastCleanupUtc", d.Inspector.UtcNow.AddYears(2));
            Assert.Single(d.Live(TimeSpan.FromHours(1)));
        }

        [Fact]
        public void Maintenance_That_Is_Due_Goes_First()
        {
            using var d = FullDevice();
            d.State.SetInt("PendingServiceTrigger", 1);
            Assert.Equal(new[] { "ServiceTrigger 2026-12-07 10:00", "LowDiskSpace 2026-12-08 10:00" }, d.Live(TimeSpan.FromHours(30)));
        }
    }
}
