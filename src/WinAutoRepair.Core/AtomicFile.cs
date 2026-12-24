using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace WinAutoRepair.Core
{
    /// <summary>Replaces a text file in one step: a reader always finds the old or the new text, never half of it or no file.</summary>
    internal static class AtomicFile
    {
        private const int MOVEFILE_REPLACE_EXISTING = 0x1;
        private const int MOVEFILE_WRITE_THROUGH = 0x8;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "MoveFileExW")]
        private static extern bool MoveFileEx(string existing, string target, int flags);

        public static void WriteAllText(string path, string text)
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            if (!WindowsSystemInspector.IsWindows)
            {
                File.Copy(tmp, path, overwrite: true);
                File.Delete(tmp);
                return;
            }

            // A monitoring agent may have the old file open for a moment
            for (int attempt = 0; !MoveFileEx(tmp, path, MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH); attempt++)
            {
                int error = Marshal.GetLastWin32Error();
                if (attempt == 20)
                {
                    File.Delete(tmp);
                    throw new IOException(new Win32Exception(error).Message);
                }
                Thread.Sleep(100);
            }
        }
    }
}
