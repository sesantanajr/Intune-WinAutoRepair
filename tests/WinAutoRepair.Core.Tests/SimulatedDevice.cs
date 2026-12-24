using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using WinAutoRepair.Core;

namespace WinAutoRepair.Core.Tests
{
    /// <summary>
    /// A device with its own clock, time zone and restarts around the real engine. Time only passes when the test says so,
    /// and the clock can be wrong: <see cref="SetClock"/> changes what the device believes without any time passing.
    /// </summary>
    internal sealed class SimulatedDevice : IDisposable
    {
        public InMemoryStateStore State { get; } = new InMemoryStateStore();
        public FakeSystemInspector Inspector { get; } = new FakeSystemInspector();
        public FakeToolExecutor Tools { get; } = new FakeToolExecutor();
        public FakeLogger Log { get; } = new FakeLogger();
        public EffectivePolicy Policy { get; } = new EffectivePolicy();
        public MaintenanceOrchestrator Engine { get; private set; }

        private int _boots = 1;

        public SimulatedDevice(string localNow, string timeZone = "E. South America Standard Time")
        {
            Log.LogDirectory = Path.Combine(Path.GetTempPath(), "war-dev-" + Guid.NewGuid().ToString("N"));
            Inspector.TimeZone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
            Inspector.CurrentBootId = "S1";
            Inspector.Uptime = TimeSpan.FromHours(3);
            SetClock(localNow);
            Policy.Agent.Enabled = true;
            Policy.Schedule.Frequency = ScheduleFrequency.Daily;
            Policy.Schedule.Hour = 2;
            Policy.Schedule.RandomJitterMinutes = 0;
            StartService();
        }

        public void Dispose()
        {
            try { Directory.Delete(Log.LogDirectory, recursive: true); } catch { }
        }

        public static DateTime Local(string text) => DateTime.ParseExact(text, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

        /// <summary>A new service process on the same device: only the state in the registry survives.</summary>
        public void StartService() => Engine = new MaintenanceOrchestrator(State, Inspector, Tools, Log, useGlobalMutex: false);

        public void Pass(TimeSpan time)
        {
            Inspector.UtcNow += time;
            Inspector.Uptime += time;
        }

        /// <summary>Corrects (or breaks) the clock. No time passes.</summary>
        public void SetClock(string localNow)
        {
            Inspector.UtcNow = TimeZoneInfo.ConvertTimeToUtc(Local(localNow), Inspector.TimeZone);
        }

        /// <summary>The user arrives in another time zone.</summary>
        public void TravelTo(string timeZone) => Inspector.TimeZone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);

        public void Restart()
        {
            Pass(TimeSpan.FromMinutes(2));
            Inspector.Uptime = TimeSpan.Zero;
            Inspector.CurrentBootId = "S" + (++_boots).ToString(CultureInfo.InvariantCulture);
            StartService();
        }

        /// <summary>Lets the service work for a while. Returns every cycle it started, as "reason local-start-time".</summary>
        public List<string> Live(TimeSpan time, int stepMinutes = 5)
        {
            var runs = new List<string>();
            TimeSpan step = TimeSpan.FromMinutes(stepMinutes);
            for (TimeSpan passed = TimeSpan.Zero; passed < time; passed += step)
            {
                PendingCyclePlan plan = Engine.SyncPolicyAndEvaluate(Policy);
                if (plan != null)
                {
                    runs.Add(string.Format(CultureInfo.InvariantCulture, "{0} {1:yyyy-MM-dd HH:mm}", plan.Reason, Inspector.LocalNow));
                    Engine.ExecuteCycle(Policy, plan, CancellationToken.None);
                }
                Pass(step);
            }
            return runs;
        }
    }
}
