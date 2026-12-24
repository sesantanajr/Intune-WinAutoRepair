using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace WinAutoRepair.Core.Tests
{
    /// <summary>A test that needs Windows (junctions, reparse tags, \\?\ paths, console tools).</summary>
    public sealed class WindowsFactAttribute : FactAttribute
    {
        public WindowsFactAttribute()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) Skip = "Windows only";
        }
    }

    /// <summary>The same for a test with several cases.</summary>
    public sealed class WindowsTheoryAttribute : TheoryAttribute
    {
        public WindowsTheoryAttribute()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) Skip = "Windows only";
        }
    }

    /// <summary>File system helpers that work the same on .NET Framework and modern .NET, also beyond 260 characters.</summary>
    internal static class TestFs
    {
        /// <summary>Creates a directory junction (on Windows it needs no privilege) or a directory symlink elsewhere.</summary>
        public static void CreateDirectoryLink(string link, string target)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                RunCmd($"mklink /J \"{link}\" \"{target}\"");
                Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0, "the junction was not created: " + link);
                return;
            }
#if !NETFRAMEWORK
            Directory.CreateSymbolicLink(link, target);
#endif
        }

        private static void RunCmd(string command)
        {
            using (Process p = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c " + command) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }))
            {
                string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                p.WaitForExit();
                Assert.True(p.ExitCode == 0, command + ": " + output);
            }
        }

        /// <summary>Creates every folder of a path that may be longer than 260 characters.</summary>
        public static void CreateLongDirectory(string root, string relative)
        {
            string current = root;
            foreach (string segment in relative.Split('\\'))
            {
                current += "\\" + segment;
                if (!CreateDirectoryW(@"\\?\" + current, IntPtr.Zero) && Marshal.GetLastWin32Error() != 183)
                    throw new IOException("CreateDirectoryW failed: " + Marshal.GetLastWin32Error());
            }
        }

        public static void WriteLongFile(string path, int bytes)
        {
            using (SafeFileHandle h = CreateFileW(@"\\?\" + path, 0x40000000, 0, IntPtr.Zero, 1, 0x80, IntPtr.Zero))
            {
                if (h.IsInvalid) throw new IOException("CreateFileW failed: " + Marshal.GetLastWin32Error());
                using (var fs = new FileStream(h, FileAccess.Write)) fs.Write(new byte[bytes], 0, bytes);
            }
        }

        public static bool LongPathExists(string path) => GetFileAttributesW(@"\\?\" + path) != 0xFFFFFFFF;

        /// <summary>Sets both times of a file, a folder or a link itself (links are never followed).</summary>
        public static void SetTimes(string path, DateTime local)
        {
            using (SafeFileHandle h = CreateFileW(@"\\?\" + path, 0x0100, 7, IntPtr.Zero, 3, 0x02000000 | 0x00200000, IntPtr.Zero))
            {
                if (h.IsInvalid) throw new IOException("CreateFileW failed: " + Marshal.GetLastWin32Error());
                long t = local.ToFileTimeUtc();
                if (!SetFileTime(h, ref t, IntPtr.Zero, ref t)) throw new IOException("SetFileTime failed: " + Marshal.GetLastWin32Error());
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateDirectoryW(string path, IntPtr security);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFileAttributesW(string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileTime(SafeFileHandle file, ref long creation, IntPtr access, ref long lastWrite);
    }
}
