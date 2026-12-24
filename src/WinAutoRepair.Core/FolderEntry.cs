using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WinAutoRepair.Core
{
    /// <summary>
    /// One entry of a folder, listed through an open handle: no MAX_PATH limit (File.Delete and Directory.GetFiles stop at
    /// 260 characters in a .NET Framework service), no second look-up by name, and the reparse tag comes with the entry.
    /// </summary>
    public sealed class FolderEntry
    {
        /// <summary>What the cleanup does with an entry.</summary>
        public enum Handling
        {
            /// <summary>An ordinary file or folder.</summary>
            Plain,
            /// <summary>A junction or symbolic link: the link itself may be removed, its target never.</summary>
            Link,
            /// <summary>Data that lives elsewhere or belongs to a running program: OneDrive placeholders, Unix sockets, container layers.</summary>
            LeaveAlone
        }

        internal string Name { get; private set; }
        internal uint Attributes { get; private set; }
        internal uint ReparseTag { get; private set; }
        internal DateTime NewestTimeLocal { get; private set; }
        internal bool IsDirectory => (Attributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
        internal Handling Treatment => HandlingOf(Attributes, ReparseTag);

        public static Handling HandlingOf(uint attributes, uint reparseTag)
        {
            if ((attributes & FILE_ATTRIBUTE_REPARSE_POINT) == 0) return Handling.Plain;
            if ((reparseTag & REPARSE_TAG_NAME_SURROGATE) != 0) return Handling.Link;
            bool dataIsLocal = reparseTag == IO_REPARSE_TAG_DEDUP || reparseTag == IO_REPARSE_TAG_WOF;
            return dataIsLocal && (attributes & FILE_ATTRIBUTE_DIRECTORY) == 0 ? Handling.Plain : Handling.LeaveAlone;
        }

        /// <summary>A mount point whose target is a volume (a disk mounted in a folder), not a junction to another folder.</summary>
        public static bool IsVolumeMountPoint(byte[] reparseData)
        {
            const int names = 16; // tag (4), data length (2), reserved (2), offset and length of both names (8)
            if (reparseData == null || reparseData.Length < names || BitConverter.ToUInt32(reparseData, 0) != IO_REPARSE_TAG_MOUNT_POINT) return false;
            int offset = names + BitConverter.ToUInt16(reparseData, 8);
            int length = BitConverter.ToUInt16(reparseData, 10);
            if (offset + length > reparseData.Length) return false;
            return Encoding.Unicode.GetString(reparseData, offset, length).StartsWith(@"\??\Volume{", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Lists a folder opened with <see cref="SafeDelete.Open"/> (list access), or null when it cannot be read.</summary>
        internal static List<FolderEntry> List(SafeFileHandle folder, byte[] buffer)
        {
            var entries = new List<FolderEntry>();
            int infoClass = FileFullDirectoryRestartInfo;
            while (GetFileInformationByHandleEx(folder, infoClass, buffer, (uint)buffer.Length))
            {
                infoClass = FileFullDirectoryInfo;
                int at = 0;
                while (true)
                {
                    int next = BitConverter.ToInt32(buffer, at);
                    string name = Encoding.Unicode.GetString(buffer, at + 68, BitConverter.ToInt32(buffer, at + 60));
                    if (name != "." && name != "..")
                    {
                        entries.Add(new FolderEntry
                        {
                            Name = name,
                            Attributes = BitConverter.ToUInt32(buffer, at + 56),
                            ReparseTag = BitConverter.ToUInt32(buffer, at + 64), // the EaSize field holds the tag of a reparse point
                            NewestTimeLocal = Newest(BitConverter.ToInt64(buffer, at + 8), BitConverter.ToInt64(buffer, at + 24))
                        });
                    }
                    if (next == 0) break;
                    at += next;
                }
            }
            return Marshal.GetLastWin32Error() == ERROR_NO_MORE_FILES ? entries : null;
        }

        /// <summary>The newer of the creation and last write times (FILETIME), in local time.</summary>
        internal static DateTime Newest(long creationTime, long lastWriteTime)
        {
            try { return DateTime.FromFileTimeUtc(Math.Max(creationTime, lastWriteTime)).ToLocalTime(); }
            catch (ArgumentOutOfRangeException) { return DateTime.MaxValue; } // unreadable stamp: treated as new, never deleted
        }

        private const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
        private const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x400;
        private const uint REPARSE_TAG_NAME_SURROGATE = 0x20000000;
        private const uint IO_REPARSE_TAG_MOUNT_POINT = 0xA0000003;
        private const uint IO_REPARSE_TAG_DEDUP = 0x80000013;
        private const uint IO_REPARSE_TAG_WOF = 0x80000017;
        private const int FileFullDirectoryInfo = 14;
        private const int FileFullDirectoryRestartInfo = 15;
        private const int ERROR_NO_MORE_FILES = 18;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle hFile, int fileInformationClass, [Out] byte[] lpFileInformation, uint dwBufferSize);
    }
}
