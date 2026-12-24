using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace WinAutoRepair.Core
{
    public sealed class ProcessRunResult
    {
        public int ExitCode { get; set; } = -1;
        public bool TimedOut { get; set; }
        public bool Cancelled { get; set; }
        public IReadOnlyList<string> OutputLines { get; set; } = Array.Empty<string>();
        public TimeSpan Duration { get; set; }
        public string LaunchError { get; set; }
    }

    /// <summary>
    /// Runs a console tool hidden (no window, Session 0), captures stdout/stderr and places the whole process tree in
    /// a Job Object: Below Normal priority for every descendant (DismHost.exe included), and the tree is killed on
    /// timeout, cancellation or if the agent itself dies (KILL_ON_JOB_CLOSE).
    /// </summary>
    public static class ProcessRunner
    {
        /// <param name="clock">Measures the time limit and the duration; the time that the device is awake when omitted.</param>
        public static ProcessRunResult Run(string filePath, string arguments, int timeoutMinutes, CancellationToken ct, Func<TimeSpan> clock = null)
        {
            clock = clock ?? (() => AwakeClock.Now);
            TimeSpan start = clock();
            var res = new ProcessRunResult();
            JobObject job = null;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = filePath,
                    Arguments = arguments ?? string.Empty,
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    RedirectStandardInput = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? SystemPaths.System32 : Environment.CurrentDirectory
                };

                using (var proc = new Process { StartInfo = psi })
                using (var outMs = new MemoryStream())
                using (var errMs = new MemoryStream())
                {
                    proc.Start();
                    try { proc.StandardInput.Close(); } catch { } // tools never wait for console input

                    job = JobObject.TryCreateFor(proc);
                    if (job == null)
                    {
                        try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                    }

                    var outReader = new Thread(() => CopyStreamSafe(proc.StandardOutput.BaseStream, outMs)) { IsBackground = true };
                    var errReader = new Thread(() => CopyStreamSafe(proc.StandardError.BaseStream, errMs)) { IsBackground = true };
                    outReader.Start();
                    errReader.Start();

                    TimeSpan limit = TimeSpan.FromMinutes(Math.Max(1, timeoutMinutes));
                    while (!proc.WaitForExit(250))
                    {
                        if (ct.IsCancellationRequested)
                        {
                            res.Cancelled = true;
                            KillTree(proc, job);
                            break;
                        }
                        if (clock() - start >= limit)
                        {
                            res.TimedOut = true;
                            KillTree(proc, job);
                            break;
                        }
                    }

                    if (!res.Cancelled && !res.TimedOut)
                    {
                        proc.WaitForExit();
                        res.ExitCode = proc.ExitCode;
                    }

                    outReader.Join(5000);
                    errReader.Join(5000);

                    var combined = new List<string>();
                    combined.AddRange(ProcessOutputDecoder.DecodeToolOutput(outMs.ToArray()));
                    combined.AddRange(ProcessOutputDecoder.DecodeToolOutput(errMs.ToArray()));
                    res.OutputLines = combined;
                }
            }
            catch (Exception ex)
            {
                res.LaunchError = ex.Message;
            }
            finally
            {
                job?.Dispose();
                res.Duration = clock() - start;
            }
            return res;
        }

        private static void CopyStreamSafe(Stream src, MemoryStream dst)
        {
            try { src.CopyTo(dst); } catch { }
        }

        private static void KillTree(Process proc, JobObject job)
        {
            if (job != null && job.Terminate()) return;
            try
            {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = SystemPaths.Exe("taskkill.exe"),
                        Arguments = "/T /F /PID " + proc.Id.ToString(CultureInfo.InvariantCulture),
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    using (Process p = Process.Start(psi)) p?.WaitForExit(5000);
                }
            }
            catch { }
            try { if (!proc.HasExited) proc.Kill(); } catch { }
        }

        private sealed class JobObject : IDisposable
        {
            private const int JobObjectExtendedLimitInformation = 9;
            private const uint JOB_OBJECT_LIMIT_PRIORITY_CLASS = 0x00000020;
            private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;
            private const uint BELOW_NORMAL_PRIORITY_CLASS = 0x00004000;

            [StructLayout(LayoutKind.Sequential)]
            private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
            {
                public long PerProcessUserTimeLimit;
                public long PerJobUserTimeLimit;
                public uint LimitFlags;
                public UIntPtr MinimumWorkingSetSize;
                public UIntPtr MaximumWorkingSetSize;
                public uint ActiveProcessLimit;
                public UIntPtr Affinity;
                public uint PriorityClass;
                public uint SchedulingClass;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct IO_COUNTERS
            {
                public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
                public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
            {
                public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
                public IO_COUNTERS IoInfo;
                public UIntPtr ProcessMemoryLimit;
                public UIntPtr JobMemoryLimit;
                public UIntPtr PeakProcessMemoryUsed;
                public UIntPtr PeakJobMemoryUsed;
            }

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);

            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool SetInformationJobObject(IntPtr hJob, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, int cbInfo);

            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool TerminateJobObject(IntPtr hJob, uint exitCode);

            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool CloseHandle(IntPtr h);

            private IntPtr _handle;

            public static JobObject TryCreateFor(Process proc)
            {
                if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return null;
                IntPtr h = IntPtr.Zero;
                try
                {
                    h = CreateJobObject(IntPtr.Zero, null);
                    if (h == IntPtr.Zero) return null;
                    var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                    info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE | JOB_OBJECT_LIMIT_PRIORITY_CLASS;
                    info.BasicLimitInformation.PriorityClass = BELOW_NORMAL_PRIORITY_CLASS;
                    if (!SetInformationJobObject(h, JobObjectExtendedLimitInformation, ref info, Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION))))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    if (!AssignProcessToJobObject(h, proc.Handle))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    return new JobObject { _handle = h };
                }
                catch
                {
                    if (h != IntPtr.Zero) CloseHandle(h);
                    return null;
                }
            }

            public bool Terminate()
            {
                return _handle != IntPtr.Zero && TerminateJobObject(_handle, 1);
            }

            public void Dispose()
            {
                if (_handle != IntPtr.Zero)
                {
                    CloseHandle(_handle); // KILL_ON_JOB_CLOSE: any survivor of a finished tool is ended here
                    _handle = IntPtr.Zero;
                }
            }
        }
    }

    public static class ProcessOutputDecoder
    {
        private static readonly Regex DismProgressBar = new Regex(@"^\s*\[[=\s\d\.,%]*\]\s*", RegexOptions.Compiled);
        private static readonly Regex PercentLine = new Regex(@"\d{1,3}(?:[\.,]\d+)?\s?%", RegexOptions.Compiled);

        /// <summary>Decodes UTF-16 (sfc.exe) or OEM code page output, dropping progress bars and duplicates.</summary>
        public static IReadOnlyList<string> DecodeToolOutput(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
                return Array.Empty<string>();

            bool isUtf16Le = bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE;
            if (!isUtf16Le)
            {
                int sample = Math.Min(bytes.Length, 2000);
                int zeros = 0;
                for (int i = 1; i < sample; i += 2)
                    if (bytes[i] == 0) zeros++;
                isUtf16Le = sample > 4 && zeros > (sample / 2) * 0.30;
            }

            string text;
            if (isUtf16Le)
            {
                text = Encoding.Unicode.GetString(bytes);
            }
            else
            {
                Encoding enc = Encoding.UTF8;
                try
                {
                    if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                        enc = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
                }
                catch { enc = Encoding.UTF8; }
                text = enc.GetString(bytes);
            }

            text = text.Replace("﻿", string.Empty).Replace("\0", string.Empty);
            var lines = new List<string>();
            string prev = null;
            foreach (string rawLine in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string cleaned = DismProgressBar.Replace(rawLine, string.Empty).Trim();
                if (string.IsNullOrEmpty(cleaned)) continue;
                if (cleaned.Length < 85 && PercentLine.IsMatch(cleaned)) continue;
                if (string.Equals(cleaned, prev, StringComparison.Ordinal)) continue;
                lines.Add(cleaned);
                prev = cleaned;
            }
            return lines;
        }
    }
}
