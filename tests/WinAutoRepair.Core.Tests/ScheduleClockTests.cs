using System;
using System.Collections.Generic;
using System.Threading;
using WinAutoRepair.Core;
using Xunit;

namespace WinAutoRepair.Core.Tests
{
    /// <summary>Scheduled runs on devices whose clock was wrong, whose user travels, or whose time zone has daylight saving.</summary>
    public class ScheduleClockTests
    {
        private const string Pacific = "Pacific Standard Time";

        private static TimeSpan Days(double n) => TimeSpan.FromDays(n);
        private static TimeSpan Hours(double n) => TimeSpan.FromHours(n);

        [Fact]
        public void A_Clock_That_Was_Ahead_Once_Does_Not_Stop_The_Schedule()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            Assert.Empty(d.Live(Hours(1)));

            d.SetClock("2028-03-01 10:00");
            d.Live(Hours(1));

            d.SetClock("2026-12-07 12:00");
            Assert.Equal(
                new[] { "Scheduled 2026-12-08 02:00", "Scheduled 2026-12-09 02:00", "Scheduled 2026-12-10 02:00" },
                d.Live(Days(3)));
            Assert.Contains(d.Log.Lines, l => l.Contains("clock"));
        }

        [Fact]
        public void A_Clock_That_Is_Behind_After_Boot_Does_Not_Repeat_The_Last_Run()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            Assert.Equal(new[] { "Scheduled 2026-12-08 02:00" }, d.Live(Days(1)));

            // An empty CMOS battery: every boot starts in 2019 until the time service corrects the clock
            d.Restart();
            d.SetClock("2019-01-01 00:00");
            Assert.Empty(d.Live(TimeSpan.FromMinutes(30)));
            d.SetClock("2026-12-08 11:00");
            Assert.Empty(d.Live(Hours(6)));
        }

        [Fact]
        public void Traveling_West_Does_Not_Repeat_An_Occurrence()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            Assert.Equal(new[] { "Scheduled 2026-12-08 02:00" }, d.Live(Days(1)));

            d.SetClock("2026-12-08 03:00"); // 2026-12-07 22:00 in Los Angeles: "02:00 on December 8" comes again
            d.TravelTo(Pacific);
            Assert.Equal(new[] { "Scheduled 2026-12-09 02:00" }, d.Live(Days(1.5)));
        }

        [Fact]
        public void A_Time_Skipped_By_Daylight_Saving_Runs_One_Hour_Later()
        {
            using var d = new SimulatedDevice("2027-03-13 10:00", Pacific);
            d.Policy.Schedule.Minute = 30;
            d.Policy.Schedule.CatchUpIfMissed = false;

            // 02:30 does not exist on March 14: the clock goes from 01:59 to 03:00
            Assert.Equal(new[] { "Scheduled 2027-03-14 03:30", "Scheduled 2027-03-15 02:30" }, d.Live(Days(2)));
        }

        [Fact]
        public void A_Time_Repeated_By_Daylight_Saving_Runs_Once()
        {
            using var d = new SimulatedDevice("2026-10-31 10:00", Pacific);
            d.Policy.Schedule.Hour = 1;
            d.Policy.Schedule.Minute = 30;

            // 01:30 happens twice on November 1
            Assert.Equal(new[] { "Scheduled 2026-11-01 01:30", "Scheduled 2026-11-02 01:30" }, d.Live(Days(2)));
        }

        [Fact]
        public void The_Last_Occurrence_Recorded_By_Version_1_1_0_Is_Not_Repeated()
        {
            using var d = new SimulatedDevice("2026-12-08 03:00", Pacific);
            d.State.SetInt("PolicyEnabled", 1);
            d.State.SetString("ScheduleFingerprint", d.Policy.GetScheduleFingerprint());
            d.State.SetString("LastCoveredOccurrenceUtc", "2026-12-08T10:00:00.0000000Z"); // 02:00 in Los Angeles

            Assert.Equal(new[] { "Scheduled 2026-12-09 02:00" }, d.Live(Days(1)));
        }

        [Fact]
        public void The_Next_Run_Is_The_Occurrence_That_Still_Waits_For_Its_Random_Delay()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            d.Policy.Schedule.RandomJitterMinutes = 240;
            d.Live(Hours(16)); // until 02:00 on December 8, before the start time of this device
            int delay = ScheduleCalculator.GetDeterministicJitterMinutes(d.Inspector.MachineName, SimulatedDevice.Local("2026-12-08 02:00"), 240);
            Assert.InRange(delay, 10, 240); // otherwise the test proves nothing

            string next = d.Engine.BuildStatusReport(d.Policy).NextScheduledRun;
            Assert.Equal(SimulatedDevice.Local("2026-12-08 02:00").AddMinutes(delay).ToString("yyyy-MM-dd HH:mm"), next);
        }

        [Fact]
        public void The_Component_Store_Cleanup_Is_Due_When_Its_Last_Date_Is_In_The_Future()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            d.State.SetString("LastWinSxSCleanupUtc", "2028-03-01T10:00:00.0000000Z");
            d.Engine.ExecuteCycle(d.Policy, new PendingCyclePlan { Reason = "ServiceTrigger" }, CancellationToken.None);
            Assert.Contains("DISM:StartComponentCleanup", d.Tools.Calls);
        }
    }
}
