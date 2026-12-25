using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using WinAutoRepair.Core;
using Xunit;

namespace WinAutoRepair.Core.Tests
{
    /// <summary>The service between two wake-ups: what it starts, what it leaves alone and how long it rests.</summary>
    public sealed class AgentLoopTests : IDisposable
    {
        private readonly string _work = Path.Combine(Path.GetTempPath(), "war-loop-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            try { Directory.Delete(_work, recursive: true); } catch { }
        }

        /// <summary>The service on a device whose policies arrive value by value, as Group Policy and Intune write them.</summary>
        private sealed class Device
        {
            public DictionaryPolicyValueProvider Policies = new DictionaryPolicyValueProvider();
            public readonly UpdateRig Rig;
            public readonly FakeToolExecutor Tools = new FakeToolExecutor();
            public readonly CancellationTokenSource Stop = new CancellationTokenSource();
            public Exception PolicyError;
            public int KeyProtections;
            public AgentLoop Loop;

            public Device(string work)
            {
                Rig = new UpdateRig(work);
                Rig.Inspector.Uptime = TimeSpan.FromHours(3);
                Rig.Inspector.UtcNow = SimulatedDevice.Local("2026-12-07 10:00").ToUniversalTime();
                StartService();
            }

            public void StartService()
            {
                var engine = new MaintenanceOrchestrator(Rig.State, Rig.Inspector, Tools, Rig.Log, useGlobalMutex: false);
                Loop = new AgentLoop(LoadPolicy, engine, Rig.Manager(), Rig.State, Rig.Log, () => KeyProtections++, () => Rig.Awake);
            }

            private EffectivePolicy LoadPolicy() => PolicyError == null ? PolicyLoader.Load(Policies) : throw PolicyError;

            /// <summary>Automatic maintenance every day at 02:00, without random delay.</summary>
            public static DictionaryPolicyValueProvider DailyAtTwo()
            {
                var values = new DictionaryPolicyValueProvider();
                values.Set("", "Enabled", 1);
                values.Set("Schedule", "Configured", 1);
                values.Set("Schedule", "Frequency", (int)ScheduleFrequency.Daily);
                values.Set("Schedule", "Hour", 2);
                values.Set("Schedule", "RandomJitterMinutes", 0);
                return values;
            }

            public TimeSpan Pass() => Loop.RunPass(Stop.Token);

            public void Wait(TimeSpan time)
            {
                Rig.Inspector.UtcNow += time;
                Rig.Inspector.Uptime += time;
                Rig.Awake += time;
            }

            /// <summary>Works for a while as the service does: a pass, then the rest that the pass asked for.</summary>
            public void Live(TimeSpan time)
            {
                for (TimeSpan end = Rig.Awake + time; Rig.Awake < end;)
                {
                    TimeSpan rest = Pass();
                    Assert.True(rest >= TimeSpan.FromSeconds(1), "the service must rest between two passes");
                    Wait(rest);
                }
            }

            public int CyclesStarted => Rig.Log.Events.Count(id => id == 1010);
            public List<string> LinesWith(string text) => Rig.Log.Lines.Where(l => l.Contains(text)).ToList();
        }

        [Fact]
        public void The_Memory_That_A_Run_Used_Is_Given_Back_When_It_Ends()
        {
            var d = new Device(_work) { Policies = Device.DailyAtTwo() };
            d.Live(TimeSpan.FromMinutes(5));
            WeakReference usedByTheRun = null;
            d.Tools.OnFileCleanup = () => usedByTheRun = new WeakReference(new byte[200000]);
            d.Wait(TimeSpan.FromHours(16)); // 02:05: the occurrence is due

            d.Pass();

            // The service now rests for a day and allocates too little for the garbage collector to start by itself
            Assert.Equal(1, d.CyclesStarted);
            Assert.False(usedByTheRun.IsAlive);
        }

        [Fact]
        public void An_Error_In_A_Pass_Is_Logged_Once_With_The_Place_Where_It_Happened()
        {
            var d = new Device(_work) { PolicyError = new InvalidOperationException("the registry is not there") };

            Assert.Equal(TimeSpan.FromSeconds(30), d.Pass());
            d.Pass();

            string line = Assert.Single(d.LinesWith("the registry is not there"));
            Assert.Contains("InvalidOperationException", line);
            Assert.Contains("LoadPolicy", line);
        }

        [Fact]
        public void A_Cycle_That_Waits_For_Power_Does_Not_Keep_The_Processor_Busy()
        {
            var d = new Device(_work) { Policies = Device.DailyAtTwo() };
            d.Live(TimeSpan.FromMinutes(5));
            d.Rig.Inspector.Power = new PowerSnapshot { HasBattery = true, OnAcPower = false, BatteryPercent = 5 };
            d.Wait(TimeSpan.FromHours(16)); // 02:05: the occurrence is due and the battery is low

            Assert.Equal(TimeSpan.FromSeconds(30), d.Pass());
            Assert.Contains("battery", d.Rig.State.GetString("LastDeferredReason"));

            d.Live(TimeSpan.FromMinutes(5));
            Assert.Equal(0, d.CyclesStarted);
            Assert.Single(d.LinesWith("Maintenance deferred"));

            d.Rig.Inspector.Power.OnAcPower = true;
            d.Pass();
            Assert.Equal(1, d.CyclesStarted);
        }

        [Fact]
        public void An_Update_Requested_By_Hand_Runs_While_A_Cycle_Waits_For_Power()
        {
            var d = new Device(_work) { Policies = Device.DailyAtTwo() };
            d.Live(TimeSpan.FromMinutes(5));
            d.Rig.Inspector.Power = new PowerSnapshot { HasBattery = true, OnAcPower = false, BatteryPercent = 5 };
            d.Wait(TimeSpan.FromHours(16));
            SelfUpdateManager.RequestManualRun(d.Rig.State);

            d.Pass();

            Assert.Single(d.Rig.Installer.Launched);
        }

        [Fact]
        public void The_Service_Rests_After_A_Cycle_Too()
        {
            var d = new Device(_work);
            d.Policies.Set("OnDemand", "Enabled", 1);
            d.Policies.Set("OnDemand", "RunToken", "now");
            d.Live(TimeSpan.FromMinutes(5));
            Assert.Equal(1, d.CyclesStarted);
        }

        [Fact]
        public void A_Policy_That_Is_Applied_Again_Does_Not_Cost_A_Run()
        {
            var d = new Device(_work) { Policies = Device.DailyAtTwo() };
            d.Live(TimeSpan.FromMinutes(5));
            d.Wait(TimeSpan.FromHours(16)); // 02:05

            // Group Policy removes the values and writes them again; the service wakes up in between
            d.Policies = new DictionaryPolicyValueProvider();
            d.Pass();
            d.Wait(TimeSpan.FromMilliseconds(500));
            d.Policies.Set("", "Enabled", 1);
            d.Pass();
            d.Wait(TimeSpan.FromMilliseconds(500));
            d.Policies = Device.DailyAtTwo();
            d.Pass();

            Assert.Equal(1, d.CyclesStarted);
            Assert.Single(d.LinesWith("Policy applied"));
        }

        [Fact]
        public void The_Log_Shows_What_A_Changed_Policy_Turned_On()
        {
            var d = new Device(_work) { Policies = Device.DailyAtTwo() };
            d.Live(TimeSpan.FromMinutes(5));
            string first = Assert.Single(d.LinesWith("Policy applied"));
            Assert.Contains("wait for the user off, low disk space cleanup off", first);
            Assert.DoesNotContain("run token", first);

            d.Policies.Set("UserActivity", "Enabled", 1);
            d.Policies.Set("LowDiskSpace", "Enabled", 1);
            d.Policies.Set("OnDemand", "Enabled", 1);
            d.Policies.Set("OnDemand", "RunToken", "INC-4711");
            d.Live(TimeSpan.FromMinutes(5));

            string second = d.LinesWith("Policy applied").Last();
            Assert.Contains("wait for the user on, low disk space cleanup on", second);
            Assert.Contains("run token INC-4711", second);
        }

        [Fact]
        public void Nothing_Starts_Until_A_New_Policy_Has_Been_Quiet_For_Ten_Seconds()
        {
            var d = new Device(_work) { Policies = Device.DailyAtTwo() };
            d.Live(TimeSpan.FromMinutes(5));

            d.Policies.Set("OnDemand", "Enabled", 1);
            d.Policies.Set("OnDemand", "RunToken", "ticket-42");
            Assert.Equal(TimeSpan.FromSeconds(10), d.Pass());

            d.Wait(TimeSpan.FromSeconds(4));
            d.Policies.Set("OnDemand", "Scope", (int)AgentOperationMode.CleanupOnly); // the last value arrives late
            Assert.Equal(TimeSpan.FromSeconds(10), d.Pass());

            d.Wait(TimeSpan.FromSeconds(7));
            Assert.Equal(TimeSpan.FromSeconds(3), d.Pass());
            Assert.Equal(0, d.CyclesStarted);

            d.Wait(TimeSpan.FromSeconds(3));
            d.Pass();
            Assert.Equal(new[] { "FileCleanup", "Cleanmgr" }, d.Tools.Calls.Take(2));
            Assert.DoesNotContain("SFC:ScanNow", d.Tools.Calls);
        }

        [Fact]
        public void A_Restarted_Service_Uses_A_Known_Policy_At_Once()
        {
            var d = new Device(_work) { Policies = Device.DailyAtTwo() };
            d.Live(TimeSpan.FromMinutes(5));

            d.StartService();
            d.Rig.State.SetInt("PendingServiceTrigger", 1);
            d.Pass();
            Assert.Equal(1, d.CyclesStarted);
        }

        [Fact]
        public void The_Policy_Key_Is_Protected_Before_The_Policy_Settles()
        {
            var d = new Device(_work);
            d.Policies.Set("UninstallProtection", "Enabled", 1);
            d.Policies.Set("UninstallProtection", "Password", "secret");
            d.Pass();
            Assert.Equal(1, d.KeyProtections);
        }

        [Fact]
        public void No_Cycle_Starts_While_An_Update_Is_Being_Installed()
        {
            var d = new Device(_work) { Policies = Device.DailyAtTwo() };
            d.Live(TimeSpan.FromMinutes(5));
            SelfUpdateManager.RequestManualRun(d.Rig.State);
            d.Pass();
            Assert.Single(d.Rig.Installer.Launched);

            d.Rig.State.SetInt("PendingServiceTrigger", 1);
            d.Live(TimeSpan.FromMinutes(5));
            Assert.Equal(0, d.CyclesStarted);
        }

        [Fact]
        public void The_Service_Survives_An_Error_And_Reports_It_Once()
        {
            var d = new Device(_work) { Policies = Device.DailyAtTwo(), PolicyError = new InvalidOperationException("registry unavailable") };
            d.Live(TimeSpan.FromMinutes(10));
            Assert.Single(d.LinesWith("registry unavailable"));

            d.PolicyError = null;
            d.Rig.State.SetInt("PendingServiceTrigger", 1);
            d.Live(TimeSpan.FromMinutes(1));
            Assert.Equal(1, d.CyclesStarted);

            d.PolicyError = new InvalidOperationException("registry unavailable");
            d.Pass();
            Assert.Equal(2, d.LinesWith("registry unavailable").Count);
        }

        [Fact]
        public void A_Reason_To_Wait_Disappears_From_The_Status_With_The_Run_It_Held_Back()
        {
            var d = new Device(_work) { Policies = Device.DailyAtTwo() };
            d.Policies.Set("Schedule", "CatchUpIfMissed", 0);
            d.Live(TimeSpan.FromMinutes(5));
            d.Rig.Inspector.Power = new PowerSnapshot { HasBattery = true, OnAcPower = false, BatteryPercent = 5 };
            d.Wait(TimeSpan.FromHours(16));
            d.Pass();
            Assert.NotEqual("", d.Rig.State.GetString("LastDeferredReason"));
            Assert.DoesNotContain("starts automatically", d.LinesWith("Maintenance deferred").Single()); // not after 02:20

            d.Live(TimeSpan.FromMinutes(30));
            Assert.Single(d.LinesWith("was missed and catch-up is off"));
            Assert.Equal("", d.Rig.State.GetString("LastDeferredReason"));
        }
    }
}
