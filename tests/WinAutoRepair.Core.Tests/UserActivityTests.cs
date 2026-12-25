using System;
using System.Linq;
using System.Threading;
using WinAutoRepair.Core;
using Xunit;

namespace WinAutoRepair.Core.Tests
{
    /// <summary>"Wait until nobody is using the device", around a maintenance that is due every day at 02:00.</summary>
    public class UserActivityTests
    {
        private static SimulatedDevice DeviceInUse(int maxWaitHours = 24)
        {
            var d = new SimulatedDevice("2026-12-08 01:30");
            d.Policy.UserActivity.Enabled = true;
            d.Policy.UserActivity.MaxWaitHours = maxWaitHours;
            d.Inspector.UserActive = true;
            return d;
        }

        [Fact]
        public void Maintenance_Waits_Until_The_Device_Is_Left_Alone_For_Five_Minutes()
        {
            using var d = DeviceInUse();
            Assert.Empty(d.Live(TimeSpan.FromHours(6), stepMinutes: 1));

            d.Inspector.UserActive = false; // locked at 07:30; the last minute seen in use was 07:29
            Assert.Equal(new[] { "Scheduled 2026-12-08 07:34" }, d.Live(TimeSpan.FromHours(1), stepMinutes: 1));
        }

        [Fact]
        public void A_Short_Break_Does_Not_Start_It()
        {
            using var d = DeviceInUse();
            Assert.Empty(d.Live(TimeSpan.FromHours(2), stepMinutes: 1));
            for (int i = 0; i < 5; i++)
            {
                d.Inspector.UserActive = false;
                Assert.Empty(d.Live(TimeSpan.FromMinutes(3), stepMinutes: 1));
                d.Inspector.UserActive = true;
                Assert.Empty(d.Live(TimeSpan.FromMinutes(20), stepMinutes: 1));
            }
        }

        [Fact]
        public void A_Device_Without_Anybody_Starts_On_Time()
        {
            using var d = DeviceInUse();
            d.Inspector.UserActive = false;
            Assert.Equal(new[] { "Scheduled 2026-12-08 02:00" }, d.Live(TimeSpan.FromHours(2)));
        }

        [Fact]
        public void Without_The_Policy_It_Starts_Although_Somebody_Uses_The_Device()
        {
            using var d = DeviceInUse();
            d.Policy.UserActivity.Enabled = false;
            Assert.Equal(new[] { "Scheduled 2026-12-08 02:00" }, d.Live(TimeSpan.FromHours(2)));
        }

        [Fact]
        public void After_The_Longest_Wait_It_Starts_Anyway_And_The_Next_Wait_Begins_Again()
        {
            using var d = DeviceInUse(maxWaitHours: 6);
            Assert.Equal(new[] { "Scheduled 2026-12-08 08:00", "Scheduled 2026-12-09 08:00" }, d.Live(TimeSpan.FromDays(2)));
            Assert.Contains(d.Log.Lines, l => l.Contains("still in use after 6 hours"));
        }

        [Fact]
        public void The_Longest_Wait_Also_Ends_On_A_Laptop_That_Restarts_Every_Day()
        {
            using var d = DeviceInUse(maxWaitHours: 60);
            Assert.Empty(d.Live(TimeSpan.FromHours(16)));
            d.Restart();
            Assert.Empty(d.Live(TimeSpan.FromHours(24)));
            d.Restart();
            Assert.Equal(new[] { "Scheduled 2026-12-10 14:04" }, d.Live(TimeSpan.FromHours(24))); // the first pass after 14:00
        }

        [Fact]
        public void Without_A_Limit_It_Waits_For_Days()
        {
            using var d = DeviceInUse(maxWaitHours: 0);
            Assert.Empty(d.Live(TimeSpan.FromHours(5 * 24 + 4)));
            d.Inspector.UserActive = false;
            Assert.Equal(new[] { "Scheduled 2026-12-13 05:30" }, d.Live(TimeSpan.FromHours(1))); // one run for the five that waited
        }

        [Fact]
        public void A_Run_That_Waits_For_The_User_Is_Not_Missed_When_Catch_Up_Is_Off()
        {
            using var d = DeviceInUse();
            d.Policy.Schedule.CatchUpIfMissed = false;
            Assert.Empty(d.Live(TimeSpan.FromHours(6)));
            d.Inspector.UserActive = false;
            Assert.StartsWith("Scheduled 2026-12-08", Assert.Single(d.Live(TimeSpan.FromHours(1))));
        }

        [Fact]
        public void An_Urgent_Run_And_A_Run_From_The_Console_Do_Not_Wait()
        {
            using var d = DeviceInUse();
            d.Policy.OnDemand.Enabled = true;
            d.Policy.OnDemand.RunToken = "INC-1";
            Assert.Empty(d.Live(TimeSpan.FromMinutes(10)));
            d.Policy.OnDemand.BypassSafeguards = true;
            Assert.Single(d.Live(TimeSpan.FromMinutes(5)));

            var console = new PendingCyclePlan { Reason = "Manual", FromConsole = true };
            d.Engine.SyncPolicyAndEvaluate(d.Policy);
            Assert.True(d.Engine.TryExecuteCycle(d.Policy, console, CancellationToken.None, out _));
        }

        [Fact]
        public void An_Urgent_Run_Does_Not_Wait_Behind_An_Interrupted_One()
        {
            using var d = DeviceInUse(maxWaitHours: 0);
            d.Inspector.UserActive = false;
            using (var stop = new CancellationTokenSource())
            {
                d.Tools.OnFileCleanup = stop.Cancel; // Windows restarts during the cleanup
                d.State.SetInt("PendingServiceTrigger", 1);
                d.Engine.TryExecuteCycle(d.Policy, d.Engine.SyncPolicyAndEvaluate(d.Policy), stop.Token, out _);
            }
            d.Tools.OnFileCleanup = null;
            d.Restart();
            d.Inspector.UserActive = true;
            Assert.Empty(d.Live(TimeSpan.FromMinutes(20)));

            d.Policy.OnDemand.Enabled = true;
            d.Policy.OnDemand.RunToken = "INC-2";
            Assert.Empty(d.Live(TimeSpan.FromMinutes(10)));
            d.Policy.OnDemand.BypassSafeguards = true;
            Assert.Equal(new[] { "Resume", "OnDemand" }, d.Live(TimeSpan.FromMinutes(10)).Select(r => r.Split(' ')[0]));
        }

        [Theory]
        [InlineData("2026-12-08 01:30")] // the other run waits first
        [InlineData("2026-12-08 03:00")] // the scheduled run waits first
        public void A_Scheduled_Run_Is_Not_Missed_Because_Another_One_Waits_Too(string triggeredAt)
        {
            using var d = DeviceInUse();
            d.Policy.Schedule.CatchUpIfMissed = false;
            Assert.Empty(d.Live(SimulatedDevice.Local(triggeredAt) - d.Inspector.LocalNow));
            d.State.SetInt("PendingServiceTrigger", 1);
            Assert.Empty(d.Live(TimeSpan.FromHours(4)));

            d.Inspector.UserActive = false;
            Assert.Equal(new[] { "ServiceTrigger", "Scheduled" }, d.Live(TimeSpan.FromHours(1)).Select(r => r.Split(' ')[0]));
        }

        [Fact]
        public void A_Run_Does_Not_Inherit_The_Wait_Of_A_Cleanup()
        {
            using var d = DeviceInUse(maxWaitHours: 6);
            d.SetClock("2026-12-07 21:30");
            d.Policy.LowDiskSpace.Enabled = true;
            d.Inspector.FreeBytes = 1;

            Assert.Equal("Scheduled 2026-12-08 08:00", d.Live(TimeSpan.FromHours(11)).First());
        }

        [Fact]
        public void The_Log_Says_Once_Why_It_Waits_And_Until_When()
        {
            using var d = DeviceInUse();
            d.Live(TimeSpan.FromHours(3), stepMinutes: 1);

            string line = Assert.Single(d.Log.Lines, l => l.Contains("deferred"));
            Assert.Contains("somebody is using the device", line);
            Assert.Contains("2026-12-09 02:00 at the latest", line);
            Assert.Single(d.Log.Events, id => id == 1003);
            Assert.Contains("somebody is using the device", d.State.GetString("LastDeferredReason"));
        }

        [Fact]
        public void A_Wait_Recorded_By_A_Wrong_Clock_Does_Not_Last_Forever()
        {
            using var d = DeviceInUse(maxWaitHours: 6);
            d.SetClock("2028-03-01 01:30");
            Assert.Empty(d.Live(TimeSpan.FromHours(2)));
            d.SetClock("2026-12-08 03:30"); // corrected
            Assert.Single(d.Live(TimeSpan.FromHours(32)));
        }

        [Fact]
        public void A_Wait_That_Ended_With_The_Schedule_Does_Not_Count_For_The_Next_One()
        {
            using var d = DeviceInUse(maxWaitHours: 6);
            Assert.Empty(d.Live(TimeSpan.FromHours(3)));
            d.Policy.Agent.Enabled = false;
            Assert.Empty(d.Live(TimeSpan.FromDays(3)));
            d.Policy.Agent.Enabled = true; // at 04:30: the first run is the next one, 02:00
            Assert.Equal(new[] { "Scheduled 2026-12-12 08:00" }, d.Live(TimeSpan.FromHours(30)));
        }
    }
}
