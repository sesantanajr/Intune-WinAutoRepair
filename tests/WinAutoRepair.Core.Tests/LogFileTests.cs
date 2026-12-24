using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using WinAutoRepair.Core;
using Xunit;

namespace WinAutoRepair.Core.Tests
{
    /// <summary>The CMTrace log in the Intune logs folder, written by the service and by the commands of the console.</summary>
    public sealed class LogFileTests : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "war-log-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
        }

        private CmTraceLogger NewLogger()
        {
            var log = new CmTraceLogger(echoConsole: false, logDirectory: _folder);
            log.Configure(verbose: false);
            return log;
        }

        private string[] Archives() => Directory.GetFiles(_folder, "WinAutoRepair-????????-??????.log");

        [Fact]
        public void The_Service_And_A_Console_Command_Never_Lose_Each_Others_Lines()
        {
            // Two loggers share nothing but the file, like two processes
            CmTraceLogger[] loggers = { NewLogger(), NewLogger() };
            const int lines = 400;
            var threads = loggers.Select((log, i) => new Thread(() =>
            {
                for (int n = 0; n < lines; n++) log.Write("Test", $"writer {i} line {n}.");
            })).ToList();
            threads.ForEach(t => t.Start());
            threads.ForEach(t => t.Join());

            string[] written = File.ReadAllLines(loggers[0].MainLogPath);
            Assert.Equal(loggers.Length * lines, written.Length);
            Assert.All(written, line => Assert.StartsWith("<![LOG[", line));
        }

        [Fact]
        public void A_Log_That_Is_Open_In_A_Viewer_Is_Still_Written()
        {
            CmTraceLogger log = NewLogger();
            log.Write("Test", "first");
            using (new FileStream(log.MainLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                log.Write("Test", "second");
            Assert.Equal(2, File.ReadAllLines(log.MainLogPath).Length);
        }

        [Fact]
        public void A_Full_Log_Is_Archived_And_Only_The_Newest_Archives_Are_Kept()
        {
            CmTraceLogger log = NewLogger();
            log.Write("Test", "before");
            for (int day = 1; day <= 6; day++)
                File.WriteAllText(Path.Combine(_folder, $"WinAutoRepair-2026120{day}-020000.log"), "old");
            using (FileStream fs = File.OpenWrite(log.MainLogPath)) fs.SetLength(WarConstants.MaxLogSizeMB * 1024L * 1024L);

            log.Write("Test", "after");

            Assert.Contains("[after]", Assert.Single(File.ReadAllLines(log.MainLogPath)));
            List<string> names = Archives().Select(Path.GetFileName).OrderBy(n => n).ToList();
            Assert.Equal(WarConstants.MaxLogArchives, names.Count);
            Assert.Equal("WinAutoRepair-20261204-020000.log", names[0]);
        }
    }
}
