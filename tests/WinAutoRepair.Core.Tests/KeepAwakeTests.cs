using System;
using System.Threading;
using WinAutoRepair.Core;
using Xunit;

namespace WinAutoRepair.Core.Tests
{
    /// <summary>"Keep the device awake during maintenance (on AC power)".</summary>
    public class KeepAwakeTests
    {
        private sealed class FakePowerRequest : IPowerRequest
        {
            public bool Held;
            public bool Disposed;
            public bool Set() => Held = true;
            public bool Clear() => !(Held = false);
            public void Dispose() => Disposed = true;
        }

        private static readonly PowerSnapshot Charger = new PowerSnapshot { HasBattery = true, OnAcPower = true, BatteryPercent = 80 };
        private static readonly PowerSnapshot Battery = new PowerSnapshot { HasBattery = true, OnAcPower = false, BatteryPercent = 80 };

        [Fact]
        public void The_Device_Stays_Awake_Only_While_The_Charger_Is_Connected()
        {
            var inspector = new FakeSystemInspector { Power = Battery };
            var request = new FakePowerRequest();
            using (var awake = new KeepAwake(inspector, request))
            {
                Assert.False(request.Held);
                inspector.Power = Charger;
                awake.Update();
                Assert.True(request.Held);
                inspector.Power = Battery;
                awake.Update();
                Assert.False(request.Held);
                inspector.Power = Charger;
                awake.Update();
            }
            Assert.False(request.Held);
            Assert.True(request.Disposed);
        }

        [Fact]
        public void A_Failed_Look_At_The_Power_Does_Not_End_The_Service()
        {
            var inspector = new FakeSystemInspector { Power = Charger };
            var request = new FakePowerRequest();
            using (var awake = new KeepAwake(inspector, request))
            {
                inspector.Power = null; // the query fails on the timer thread, where an exception would end the whole service
                awake.OnTimer();
                Assert.True(request.Held);
            }
            Assert.False(request.Held);
        }

        [Fact]
        public void A_Desktop_Stays_Awake_From_The_Start()
        {
            var request = new FakePowerRequest();
            using (new KeepAwake(new FakeSystemInspector(), request)) Assert.True(request.Held);
        }

        [Fact]
        public void Windows_Accepts_The_Request()
        {
            if (!WindowsSystemInspector.IsWindows) return;
            using var request = new WindowsPowerRequest("WinAutoRepair unit test");
            Assert.True(request.Set());
            Assert.True(request.Clear());
        }

        [Fact]
        public void A_Cycle_Keeps_The_Device_Awake_From_Start_To_End()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            int held = 0, heldDuringDism = -1, heldDuringSfc = -1;
            d.Engine.KeepAwake = () => { held++; return new Release(() => held--); };
            d.Tools.OnDism = (operation, _) => { heldDuringDism = held; return new StepExecutionResult { DisplayName = operation, Status = "Success" }; };
            d.Tools.OnSfc = (_, __) => { heldDuringSfc = held; throw new InvalidOperationException("stop here"); };

            Assert.Throws<InvalidOperationException>(() => d.Engine.ExecuteCycle(d.Policy, new PendingCyclePlan { Reason = "Manual" }, CancellationToken.None));
            Assert.Equal((1, 1, 0), (heldDuringDism, heldDuringSfc, held));
        }

        [Fact]
        public void Without_The_Setting_Or_While_A_Cycle_Waits_The_Device_May_Sleep()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            int asked = 0;
            d.Engine.KeepAwake = () => { asked++; return new Release(() => { }); };

            d.Policy.Safeguards.KeepAwake = false;
            d.Engine.ExecuteCycle(d.Policy, new PendingCyclePlan { Reason = "Manual" }, CancellationToken.None);
            d.Policy.Safeguards.KeepAwake = true;
            d.Policy.Safeguards.RequireAcPower = true;
            d.Inspector.Power = Battery;
            d.Engine.ExecuteCycle(d.Policy, new PendingCyclePlan { Reason = "Manual" }, CancellationToken.None);
            Assert.Equal(0, asked);
        }

        private sealed class Release : IDisposable
        {
            private readonly Action _action;
            public Release(Action action) => _action = action;
            public void Dispose() => _action();
        }
    }
}
