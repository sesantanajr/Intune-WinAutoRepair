using System.Threading;
using WinAutoRepair.Core;
using Xunit;

namespace WinAutoRepair.Core.Tests
{
    /// <summary>The lock is one per device and the engine of other tests looks at it, so these tests run alone.</summary>
    [CollectionDefinition("Device lock", DisableParallelization = true)]
    public class DeviceLockCollection
    {
    }

    [Collection("Device lock")]
    public class ExecutionLockTests
    {
        [Fact]
        public void A_Console_Run_Is_Not_Refused_Because_The_Service_Looks_At_The_Lock()
        {
            if (!WindowsSystemInspector.IsWindows) return;
            using var d = new SimulatedDevice("2026-12-07 10:00");
            using var held = new ManualResetEventSlim();
            var service = new Thread(() =>
            {
                using Mutex mutex = ExecutionLock.CreateOrOpen(d.Log);
                mutex.WaitOne();
                held.Set();
                Thread.Sleep(200);
                mutex.ReleaseMutex();
            });
            service.Start();
            held.Wait();

            var engine = new MaintenanceOrchestrator(d.State, d.Inspector, d.Tools, d.Log, useGlobalMutex: true);
            bool started = engine.TryExecuteCycle(d.Policy, new PendingCyclePlan { Reason = "Manual", FromConsole = true }, CancellationToken.None, out _);
            service.Join();
            Assert.True(started);
        }
    }
}
