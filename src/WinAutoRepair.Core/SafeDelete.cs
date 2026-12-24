using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WinAutoRepair.Core
{
    /// <summary>
    /// Handle-bound deletion for folders that standard users control (profile Temp, C:\Windows\Temp, $Recycle.Bin\SID).
    /// Each object is opened without following a final reparse point, checked through that handle (not a reparse point,
    /// a single link for files, final path equal to the expected path and inside the cleanup root) and deleted through the
    /// same handle, so a junction or object-manager link swapped in after a check can never redirect a delete as SYSTEM.
    /// The path comparison helpers are pure and run everywhere; the native part is Windows-only.
    /// </summary>
    public static class SafeDelete
    {
        // ------------------------------------------------------------------------------ Pure path comparison

        /// <summary>
        /// Normalizes a path returned by GetFinalPathNameByHandleW (or an expected location) for comparison: strips the
        /// \\?\, \\.\ and \??\ prefixes (\\?\UNC\ becomes \\), uses '\' as separator and drops trailing separators
        /// (a drive root stays "C:\"). Returns an empty string for null or empty input.
        /// </summary>
        public static string NormalizeFinalPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            string p = path.Replace('/', '\\');
            if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) || p.StartsWith(@"\??\UNC\", StringComparison.OrdinalIgnoreCase))
                p = @"\\" + p.Substring(8);
            else if (p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\\.\", StringComparison.Ordinal) || p.StartsWith(@"\??\", StringComparison.Ordinal))
                p = p.Substring(4);
            p = p.TrimEnd('\\');
            if (p.Length == 2 && p[1] == ':') p += "\\";
            return p;
        }

        /// <summary>
        /// True when <paramref name="candidate"/> lies strictly below <paramref name="root"/> (or is the root itself when
        /// <paramref name="allowRoot"/>). Case-insensitive, separator-exact (C:\Temp2 is not inside C:\Temp) and fail-closed:
        /// relative paths and '.'/'..' segments are never accepted.
        /// </summary>
        public static bool IsInsideRoot(string candidate, string root, bool allowRoot = false)
        {
            string c = NormalizeFinalPath(candidate);
            string r = NormalizeFinalPath(root);
            if (!IsComparable(c) || !IsComparable(r)) return false;
            if (string.Equals(c, r, StringComparison.OrdinalIgnoreCase)) return allowRoot;
            string prefix = r.EndsWith("\\", StringComparison.Ordinal) ? r : r + "\\";
            return c.Length > prefix.Length && c.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>True when both paths name the same location after normalization (case-insensitive, fail-closed).</summary>
        public static bool IsSamePath(string a, string b)
        {
            string x = NormalizeFinalPath(a);
            string y = NormalizeFinalPath(b);
            return IsComparable(x) && IsComparable(y) && string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Appends a name to a normalized folder path.</summary>
        internal static string Join(string folder, string name)
            => folder.EndsWith("\\", StringComparison.Ordinal) ? folder + name : folder + "\\" + name;

        private static bool IsComparable(string p)
        {
            bool drive = p.Length >= 3 && p[1] == ':' && p[2] == '\\' && ((p[0] >= 'A' && p[0] <= 'Z') || (p[0] >= 'a' && p[0] <= 'z'));
            bool unc = p.Length > 2 && p[0] == '\\' && p[1] == '\\' && p[2] != '\\';
            if (!drive && !unc) return false;
            foreach (string segment in p.Split('\\'))
            {
                if (segment.Length > 0 && segment.Trim('.').Length == 0) return false; // ".", "..", "..."
            }
            return true;
        }

        // ------------------------------------------------------------------------------------ Windows (native)

        internal enum EntryKind { File, Directory, Any }

        internal enum OpenResult { Opened, NotFound, Failed }

        /// <summary>One open file system object with the facts read from its handle.</summary>
        internal sealed class Entry : IDisposable
        {
            internal Entry(SafeFileHandle handle, EntryKind kind, string finalPath, ByHandleFileInformation info, uint reparseTag)
            {
                Handle = handle;
                Kind = kind;
                FinalPath = finalPath;
                Attributes = info.FileAttributes;
                ReparseTag = reparseTag;
                LinkCount = info.NumberOfLinks;
                Length = ((long)info.FileSizeHigh << 32) | info.FileSizeLow;
                NewestTimeLocal = FolderEntry.Newest(
                    ((long)info.CreationTimeHigh << 32) | info.CreationTimeLow,
                    ((long)info.LastWriteTimeHigh << 32) | info.LastWriteTimeLow);
                LastWriteTimeLocal = FolderEntry.Newest(0, ((long)info.LastWriteTimeHigh << 32) | info.LastWriteTimeLow);
            }

            internal SafeFileHandle Handle { get; }
            internal EntryKind Kind { get; }
            internal string FinalPath { get; }
            internal uint Attributes { get; }
            internal uint ReparseTag { get; }
            internal uint LinkCount { get; }
            internal long Length { get; }
            /// <summary>The newer of the creation and last write times: the age that the cleanup compares.</summary>
            internal DateTime NewestTimeLocal { get; }
            internal DateTime LastWriteTimeLocal { get; }
            internal bool IsDirectory => (Attributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
            internal bool IsReparsePoint => (Attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0;

            /// <summary>
            /// A plain object of the requested kind (no link or placeholder; files with a single link) whose final path is
            /// exactly <paramref name="expectedPath"/> and lies inside <paramref name="root"/>.
            /// </summary>
            internal bool IsPlainAt(string expectedPath, string root, bool allowRoot = false)
            {
                if (FolderEntry.HandlingOf(Attributes, ReparseTag) != FolderEntry.Handling.Plain) return false;
                if ((Kind == EntryKind.Directory && !IsDirectory) || (Kind == EntryKind.File && IsDirectory)) return false;
                if (!IsDirectory && LinkCount > 1) return false;
                return IsSamePath(FinalPath, expectedPath) && IsInsideRoot(FinalPath, root, allowRoot);
            }

            /// <summary>The reparse point itself (opened without following it) at <paramref name="expectedPath"/> inside <paramref name="root"/>.</summary>
            internal bool IsLinkAt(string expectedPath, string root)
            {
                if (!IsReparsePoint || (!IsDirectory && LinkCount > 1)) return false;
                return IsSamePath(FinalPath, expectedPath) && IsInsideRoot(FinalPath, root);
            }

            public void Dispose() => Handle.Dispose();
        }

        /// <summary>
        /// Opens <paramref name="path"/> (fully qualified) with FILE_FLAG_OPEN_REPARSE_POINT, FILE_READ_ATTRIBUTES and, when
        /// <paramref name="forDelete"/>, DELETE; share read/write/delete. Directories (and <see cref="EntryKind.Any"/>) also
        /// use FILE_FLAG_BACKUP_SEMANTICS, so a file path swapped for a folder fails to open. <paramref name="toList"/> adds
        /// the access that <see cref="FolderEntry.List"/> needs.
        /// </summary>
        internal static OpenResult Open(string path, EntryKind kind, bool forDelete, out Entry entry, bool toList = false)
        {
            entry = null;
            uint access = FILE_READ_ATTRIBUTES | (forDelete ? DELETE : 0u) | (toList ? FILE_LIST_DIRECTORY | SYNCHRONIZE : 0u);
            uint flags = FILE_FLAG_OPEN_REPARSE_POINT | (kind == EntryKind.File ? 0u : FILE_FLAG_BACKUP_SEMANTICS);
            SafeFileHandle handle = CreateFileW(ToExtendedPath(path), access, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, flags, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                return error == ERROR_FILE_NOT_FOUND || error == ERROR_PATH_NOT_FOUND ? OpenResult.NotFound : OpenResult.Failed;
            }

            string finalPath;
            var tag = new FileAttributeTagInfo();
            if (!GetFileInformationByHandle(handle, out ByHandleFileInformation info) || (finalPath = GetFinalPath(handle)) == null ||
                ((info.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0 &&
                 !GetFileInformationByHandleEx(handle, FileAttributeTagInfoClass, out tag, (uint)Marshal.SizeOf(typeof(FileAttributeTagInfo)))))
            {
                handle.Dispose();
                return OpenResult.Failed;
            }
            entry = new Entry(handle, kind, finalPath, info, tag.ReparseTag);
            return OpenResult.Opened;
        }

        /// <summary>The raw reparse data of an open link, or null.</summary>
        internal static byte[] ReadReparseData(Entry entry)
        {
            var buffer = new byte[16 * 1024];
            if (!DeviceIoControl(entry.Handle, FSCTL_GET_REPARSE_POINT, IntPtr.Zero, 0, buffer, (uint)buffer.Length, out uint read, IntPtr.Zero)) return null;
            Array.Resize(ref buffer, (int)read);
            return buffer;
        }

        /// <summary>
        /// Deletes the object behind the handle: POSIX semantics (gone from the folder at once) and the read-only attribute
        /// ignored. File systems without FileDispositionInfoEx fall back to the classic delete-on-close disposition.
        /// </summary>
        internal static bool Delete(Entry entry)
        {
            uint flags = FILE_DISPOSITION_FLAG_DELETE | FILE_DISPOSITION_FLAG_POSIX_SEMANTICS | FILE_DISPOSITION_FLAG_IGNORE_READONLY_ATTRIBUTE;
            if (SetFileInformationByHandle(entry.Handle, FileDispositionInfoEx, ref flags, sizeof(uint))) return true;
            int error = Marshal.GetLastWin32Error();
            // Unsupported information class (ERROR_INVALID_FUNCTION is how some file systems report it)
            if (error != ERROR_INVALID_PARAMETER && error != ERROR_NOT_SUPPORTED && error != ERROR_INVALID_FUNCTION) return false;
            return DeleteLegacy(entry);
        }

        private static bool DeleteLegacy(Entry entry)
        {
            byte deleteFile = 1;
            if ((entry.Attributes & FILE_ATTRIBUTE_READONLY) == 0)
                return SetFileInformationByHandle(entry.Handle, FileDispositionInfo, ref deleteFile, 1);

            // The classic disposition refuses read-only objects: clear the attribute through a second handle to the same
            // open object (ReOpenFile never parses a path), then delete through that handle.
            uint flags = FILE_FLAG_OPEN_REPARSE_POINT | (entry.IsDirectory ? FILE_FLAG_BACKUP_SEMANTICS : 0u);
            using (SafeFileHandle writable = ReOpenFile(entry.Handle, DELETE | FILE_READ_ATTRIBUTES | FILE_WRITE_ATTRIBUTES, FILE_SHARE_ALL, flags))
            {
                if (writable.IsInvalid) return false;
                uint keep = entry.Attributes & SETTABLE_ATTRIBUTES & ~FILE_ATTRIBUTE_READONLY;
                var basic = new FileBasicInfo { FileAttributes = keep == 0 ? FILE_ATTRIBUTE_NORMAL : keep };
                if (!SetFileInformationByHandle(writable, FileBasicInfoClass, ref basic, (uint)Marshal.SizeOf(typeof(FileBasicInfo)))) return false;
                return SetFileInformationByHandle(writable, FileDispositionInfo, ref deleteFile, 1);
            }
        }

        /// <summary>Final path of the open object (VOLUME_NAME_DOS, normalized), or null when it cannot be read.</summary>
        private static string GetFinalPath(SafeFileHandle handle)
        {
            var buffer = new char[512];
            for (int attempt = 0; attempt < 3; attempt++)
            {
                uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, FILE_NAME_NORMALIZED | VOLUME_NAME_DOS);
                if (length == 0) return null;
                if (length < buffer.Length) return NormalizeFinalPath(new string(buffer, 0, (int)length));
                buffer = new char[length + 1];
            }
            return null;
        }

        /// <summary>\\?\ form of a fully qualified, normalized path: exact names (trailing dots/spaces kept) and long paths.</summary>
        private static string ToExtendedPath(string path)
        {
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + path.Substring(2);
            return @"\\?\" + path;
        }

        private const uint DELETE = 0x00010000;
        private const uint SYNCHRONIZE = 0x00100000;
        private const uint FILE_LIST_DIRECTORY = 0x0001;
        private const uint FILE_READ_ATTRIBUTES = 0x0080;
        private const uint FILE_WRITE_ATTRIBUTES = 0x0100;
        private const uint FILE_SHARE_ALL = 0x1 | 0x2 | 0x4; // read | write | delete
        private const uint OPEN_EXISTING = 3;
        private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
        private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
        private const uint FILE_ATTRIBUTE_READONLY = 0x1;
        private const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
        private const uint FILE_ATTRIBUTE_NORMAL = 0x80;
        private const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x400;
        private const uint SETTABLE_ATTRIBUTES = 0x1 | 0x2 | 0x4 | 0x20 | 0x100 | 0x1000 | 0x2000; // RO, hidden, system, archive, temporary, offline, not indexed
        private const uint FILE_NAME_NORMALIZED = 0x0;
        private const uint VOLUME_NAME_DOS = 0x0;
        private const int FileBasicInfoClass = 0;
        private const int FileDispositionInfo = 4;
        private const int FileAttributeTagInfoClass = 9;
        private const int FileDispositionInfoEx = 21;
        private const uint FSCTL_GET_REPARSE_POINT = 0x000900A8;
        private const uint FILE_DISPOSITION_FLAG_DELETE = 0x1;
        private const uint FILE_DISPOSITION_FLAG_POSIX_SEMANTICS = 0x2;
        private const uint FILE_DISPOSITION_FLAG_IGNORE_READONLY_ATTRIBUTE = 0x10;
        private const int ERROR_INVALID_FUNCTION = 1;
        private const int ERROR_FILE_NOT_FOUND = 2;
        private const int ERROR_PATH_NOT_FOUND = 3;
        private const int ERROR_NOT_SUPPORTED = 50;
        private const int ERROR_INVALID_PARAMETER = 87;

        [StructLayout(LayoutKind.Sequential)]
        internal struct ByHandleFileInformation
        {
            public uint FileAttributes;
            public uint CreationTimeLow;
            public uint CreationTimeHigh;
            public uint LastAccessTimeLow;
            public uint LastAccessTimeHigh;
            public uint LastWriteTimeLow;
            public uint LastWriteTimeHigh;
            public uint VolumeSerialNumber;
            public uint FileSizeHigh;
            public uint FileSizeLow;
            public uint NumberOfLinks;
            public uint FileIndexHigh;
            public uint FileIndexLow;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileAttributeTagInfo
        {
            public uint FileAttributes;
            public uint ReparseTag;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileBasicInfo
        {
            public long CreationTime;   // 0 = unchanged
            public long LastAccessTime;
            public long LastWriteTime;
            public long ChangeTime;
            public uint FileAttributes;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes,
            uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeFileHandle ReOpenFile(SafeFileHandle hOriginalFile, uint dwDesiredAccess, uint dwShareMode, uint dwFlagsAndAttributes);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out ByHandleFileInformation lpFileInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle hFile, int fileInformationClass, out FileAttributeTagInfo lpFileInformation, uint dwBufferSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle hDevice, uint dwIoControlCode, IntPtr lpInBuffer, uint nInBufferSize,
            [Out] byte[] lpOutBuffer, uint nOutBufferSize, out uint lpBytesReturned, IntPtr lpOverlapped);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandleW(SafeFileHandle hFile, [Out] char[] lpszFilePath, uint cchFilePath, uint dwFlags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle hFile, int fileInformationClass, ref uint lpFileInformation, uint dwBufferSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle hFile, int fileInformationClass, ref byte lpFileInformation, uint dwBufferSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle hFile, int fileInformationClass, ref FileBasicInfo lpFileInformation, uint dwBufferSize);
    }
}
