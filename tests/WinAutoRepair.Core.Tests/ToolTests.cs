using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using WinAutoRepair.Core;
using Xunit;

namespace WinAutoRepair.Core.Tests
{
    /// <summary>Command lines, time limits and results of DISM, SFC and chkdsk.</summary>
    public class ToolTests
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CommandLineToArgvW(string lpCmdLine, out int pNumArgs);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);

        /// <summary>The arguments as Windows splits them for the program that receives the command line.</summary>
        private static string[] Split(string arguments)
        {
            IntPtr argv = CommandLineToArgvW("tool.exe " + arguments, out int count);
            Assert.NotEqual(IntPtr.Zero, argv);
            try
            {
                var result = new string[count - 1];
                for (int i = 1; i < count; i++) result[i - 1] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size));
                return result;
            }
            finally
            {
                LocalFree(argv);
            }
        }

        [WindowsTheory]
        [InlineData(@"\\server\share\win11\", new[] { @"/Source:\\server\share\win11\" })]
        [InlineData(@"D:\", new[] { @"/Source:D:\" })]
        [InlineData(@"WIM:D:\my images\install.wim:1; ""\\server\share\win11"" ;", new[] { @"/Source:WIM:D:\my images\install.wim:1", @"/Source:\\server\share\win11" })]
        public void Dism_Receives_The_Repair_Source_And_Every_Following_Option(string repairSource, string[] expectedSources)
        {
            var policy = new EffectivePolicy();
            policy.Repair.RepairSource = repairSource;
            policy.Repair.LimitAccess = true;

            var expected = new List<string> { "/Online", "/Cleanup-Image", "/RestoreHealth" };
            expected.AddRange(expectedSources);
            expected.AddRange(new[] { "/LimitAccess", "/NoRestart", "/English", @"/LogPath:C:\Program Data\dism.log", "/LogLevel:3" });
            Assert.Equal(expected, Split(ToolCommand.Dism(policy, "RestoreHealth", @"C:\Program Data\dism.log")));
        }

        private static ProcessRunResult Run(int exitCode, params string[] output) => new ProcessRunResult { ExitCode = exitCode, OutputLines = output };

        [Theory]
        [InlineData(0x800F0806, "restart")]
        [InlineData(0x800F082F, "restart")]
        [InlineData(0x800F0830, "Reinstall now")]
        [InlineData(0x800F0831, "Repair source")]
        [InlineData(0x800F0920, "run again")]
        [InlineData(0x800F0922, "free space")]
        [InlineData(0x800F0984, "Repair source")]
        [InlineData(0x80073712, "Reinstall now")]
        public void Dism_Failures_Say_What_To_Do(uint exitCode, string advice)
        {
            StepExecutionResult step = ToolOutcome.Dism("RestoreHealth", Run(unchecked((int)exitCode), "Error"), null, 0);
            Assert.Equal("Failed", step.Status);
            Assert.Contains($"0x{exitCode:X8}", step.Detail);
            Assert.Contains(advice, step.Detail);
        }

        [Fact]
        public void Dism_Success_That_Needs_A_Restart_Is_Not_A_Failure()
        {
            StepExecutionResult step = ToolOutcome.Dism("StartComponentCleanup", Run(3010), null, 5);
            Assert.Equal("Warning", step.Status);
            Assert.True(step.RebootRequired);
        }

        private static readonly SfcMessageCatalog English = SfcMessageCatalog.FromMessages(new Dictionary<uint, string>
        {
            [0x40001002] = "\r\nThe system file repair changes will take effect after the next reboot.\r\n",
            [0x40001008] = "\r\nWindows Resource Protection found corrupt files and successfully repaired them.\r\nFor online repairs, details are included in the CBS log file located at\r\n%windir%\\Logs\\CBS\\CBS.log.\r\n",
            [0x4000100A] = "\r\nWindows Resource Protection did not find any integrity violations.\r\n",
            [0x40001013] = "There is another servicing or repair operation currently running.  \r\nPlease wait for this to finish and run sfc again.\r\n",
            [0x40001015] = "Windows Resource Protection did not find any integrity violations but cannot\r\nguarantee the system integrity because component metadata is corrupted.\r\nRun \"dism [/Online | /Image] /cleanup-image /restorehealth\" and try again.\r\n"
        });

        [Theory]
        [InlineData("Success", "NoViolations", "Windows Resource Protection did not find any integrity violations.")]
        [InlineData("Warning", "Busy", "There is another servicing or repair operation currently running.")]
        [InlineData("Warning", "StoreCorrupt", "Windows Resource Protection did not find any integrity violations but cannot", "guarantee the system integrity because component metadata is corrupted.")]
        [InlineData("Warning", "Unknown", "Something that no version of sfc.exe is known to print.")]
        public void Sfc_Is_Successful_Only_When_It_Says_So(string status, string healthCode, params string[] output)
        {
            StepExecutionResult step = ToolOutcome.Sfc(false, Run(0, output), new string[0], English);
            Assert.Equal(status, step.Status);
            Assert.Equal(healthCode, step.HealthCode);
        }

        [Fact]
        public void Sfc_Repair_That_Waits_For_A_Restart_Asks_For_It()
        {
            const string repaired = "Windows Resource Protection found corrupt files and successfully repaired them.";
            const string details = "For online repairs, details are included in the CBS log file located at";
            StepExecutionResult now = ToolOutcome.Sfc(false, Run(0, repaired, details), new string[0], English);
            StepExecutionResult afterRestart = ToolOutcome.Sfc(false, Run(0, repaired, details, "The system file repair changes will take effect after the next reboot."), new string[0], English);
            Assert.Equal("Repaired", now.HealthCode);
            Assert.False(now.RebootRequired);
            Assert.Equal("Repaired", afterRestart.HealthCode);
            Assert.True(afterRestart.RebootRequired);
        }

        [Theory]
        [InlineData(0, "Success", "Healthy")]
        [InlineData(1, "Success", "Repaired")]
        [InlineData(2, "Success", "Healthy")]
        [InlineData(3, "Warning", "NeedsAttention")]
        [InlineData(11, "Warning", "NeedsAttention")]
        public void Check_Disk_Result_Follows_The_Documented_Exit_Codes(int exitCode, string status, string healthCode)
        {
            StepExecutionResult step = ToolOutcome.CheckDisk("C:", Run(exitCode));
            Assert.Equal(status, step.Status);
            Assert.Equal(healthCode, step.HealthCode);
            Assert.Equal(healthCode == "NeedsAttention", step.Detail.Contains("chkdsk C: /spotfix"));
        }

        [Fact]
        public void A_Tool_That_Did_Not_Finish_Never_Looks_Successful()
        {
            var timedOut = new ProcessRunResult { TimedOut = true };
            var notStarted = new ProcessRunResult { LaunchError = "File not found" };
            var cancelled = new ProcessRunResult { Cancelled = true };
            foreach (Func<ProcessRunResult, StepExecutionResult> outcome in new Func<ProcessRunResult, StepExecutionResult>[]
            {
                r => ToolOutcome.Dism("RestoreHealth", r, null, 0),
                r => ToolOutcome.Sfc(false, r, new string[0], English),
                r => ToolOutcome.CheckDisk("C:", r)
            })
            {
                Assert.Equal("Failed", outcome(timedOut).Status);
                Assert.Equal("Failed", outcome(notStarted).Status);
                Assert.Equal("Interrupted", outcome(cancelled).Status);
            }
        }

        [WindowsFact]
        public void Awake_Clock_Runs_With_Real_Time_While_The_Device_Is_Awake()
        {
            var sw = Stopwatch.StartNew();
            TimeSpan start = AwakeClock.Now;
            Thread.Sleep(300);
            double difference = Math.Abs((AwakeClock.Now - start - sw.Elapsed).TotalMilliseconds);
            Assert.True(difference < 60, $"{difference} ms apart");
        }

        [WindowsFact]
        public void Time_Limit_Follows_The_Awake_Clock()
        {
            // Every look at the clock finds another awake hour: the limit of one minute has passed
            int reads = 0;
            ProcessRunResult tooLong = ProcessRunner.Run(SystemPaths.Exe("ping.exe"), "-n 30 127.0.0.1", 1, CancellationToken.None, () => TimeSpan.FromHours(reads++));
            Assert.True(tooLong.TimedOut);
        }
    }
}
