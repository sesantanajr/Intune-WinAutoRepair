using System;
using System.Diagnostics;
using WinAutoRepair.Core;
using Xunit;

namespace WinAutoRepair.Core.Tests
{
    /// <summary>What the service leaves behind when an error that nothing caught ends it.</summary>
    public class CrashReportTests
    {
        private sealed class BrokenLogger : IWarLogger
        {
            public string LogDirectory => throw new InvalidOperationException("no folder");
            public string MainLogPath => throw new InvalidOperationException("no file");
            public bool Verbose => false;
            public void Configure(bool verbose, bool readOnly = false) { }
            public void Write(string component, string message, WarLogSeverity severity = WarLogSeverity.Info) => throw new InvalidOperationException("the log is locked");
            public void WriteEvent(int eventId, string message, EventLogEntryType type = EventLogEntryType.Information) => throw new InvalidOperationException("no event log");
        }

        private static Exception Thrown(Action action)
        {
            try { action(); } catch (Exception ex) { return ex; }
            throw new InvalidOperationException("nothing was thrown");
        }

        private static void LoseTheDisk() => throw new InvalidOperationException("the disk is gone");

        [Fact]
        public void The_Log_And_The_Event_Log_Say_Why_The_Service_Ended()
        {
            var log = new FakeLogger();

            CrashReport.Write(log, Thrown(LoseTheDisk));

            string line = Assert.Single(log.Lines);
            Assert.Contains("InvalidOperationException: the disk is gone", line);
            Assert.Contains(nameof(LoseTheDisk), line); // the place in the code, for whoever reads the log
            Assert.Equal(new[] { WarConstants.EventServiceCrashed }, log.Events);
        }

        [Fact]
        public void A_Report_That_Cannot_Be_Written_Does_Not_Fail_Too()
        {
            CrashReport.Write(new BrokenLogger(), new InvalidOperationException("first error"));
            CrashReport.Write(null, null);
        }
    }
}
