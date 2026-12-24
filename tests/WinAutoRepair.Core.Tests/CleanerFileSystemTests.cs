using System;
using System.IO;
using System.Linq;
using System.Threading;
using WinAutoRepair.Core;
using Xunit;

namespace WinAutoRepair.Core.Tests
{
    /// <summary>The file system cases that a clean test folder never shows: long paths, links, young folders and exclusions.</summary>
    public sealed class CleanerFileSystemTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "war-fs-" + Guid.NewGuid().ToString("N").Substring(0, 8));

        public CleanerFileSystemTests() => Directory.CreateDirectory(_root);

        public void Dispose()
        {
            try { Directory.Delete(@"\\?\" + _root, recursive: true); } catch { }
            try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { }
        }

        private string Dir(string relative)
        {
            string path = Path.Combine(_root, relative);
            Directory.CreateDirectory(path);
            return path;
        }

        private string MakeFile(string relative, int bytes = 1000)
        {
            string path = Path.Combine(_root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, new byte[bytes]);
            return path;
        }

        /// <summary>A cleaner whose clock is ten days ahead: everything created by the test is ten days old.</summary>
        private static DiskCleaner TenDaysLater(bool dryRun = false, PathExclusions exclusions = null)
            => new DiskCleaner(dryRun, () => DateTime.Now.AddDays(10), exclusions: exclusions);

        private static readonly DateTime Recent = DateTime.Now.AddDays(9);

        private CleanupStats Clean(string folder, DiskCleaner cleaner = null, int minAgeDays = 2)
            => (cleaner ?? TenDaysLater()).Clean(new CleanupTarget { PathPattern = Path.Combine(_root, folder), MinAgeDays = minAgeDays }, CancellationToken.None);

        // ------------------------------------------------------------------------------------------- Long paths

        [WindowsFact]
        public void Old_Files_In_Paths_Longer_Than_260_Characters_Are_Deleted()
        {
            string temp = Dir("Temp");
            string deep = string.Join("\\", Enumerable.Repeat("a-folder-name-with-forty-characters-12345", 7));
            TestFs.CreateLongDirectory(temp, deep);
            string file = temp + "\\" + deep + "\\old.tmp";
            Assert.True(file.Length > 300);
            TestFs.WriteLongFile(file, 1234);

            CleanupStats s = Clean("Temp");

            Assert.Equal(1, s.Files);
            Assert.Equal(1234, s.Bytes);
            Assert.False(TestFs.LongPathExists(temp + "\\a-folder-name-with-forty-characters-12345"));
            Assert.True(Directory.Exists(temp));
        }

        // ------------------------------------------------------------------------------------------------ Links

        [WindowsFact]
        public void An_Old_Junction_Is_Removed_With_Its_Folder_And_Its_Target_Is_Kept()
        {
            string outside = MakeFile(@"Precious\keep.docx");
            Dir(@"Temp\setup\extracted");
            TestFs.CreateDirectoryLink(Path.Combine(_root, @"Temp\setup\extracted\current"), Path.Combine(_root, "Precious"));

            Clean("Temp");

            Assert.True(File.Exists(outside), "the target of a junction must never be touched");
            Assert.False(Directory.Exists(Path.Combine(_root, @"Temp\setup")), "the old junction and its parents should be gone");
        }

        [WindowsFact]
        public void A_Junction_Younger_Than_The_Minimum_Age_Is_Kept()
        {
            Dir("Target");
            string link = Path.Combine(Dir("Temp"), "live-link");
            TestFs.CreateDirectoryLink(link, Path.Combine(_root, "Target"));
            TestFs.SetTimes(link, Recent);

            Clean("Temp");

            Assert.True(Directory.Exists(link));
        }

        [WindowsFact]
        public void Audit_Mode_Keeps_Old_Junctions()
        {
            Dir("Target");
            string link = Path.Combine(Dir("Temp"), "old-link");
            TestFs.CreateDirectoryLink(link, Path.Combine(_root, "Target"));

            Clean("Temp", TenDaysLater(dryRun: true));

            Assert.True(Directory.Exists(link));
        }

        [Fact]
        public void A_Volume_Mounted_In_A_Folder_Is_Recognized_And_A_Junction_Is_Not()
        {
            Assert.True(FolderEntry.IsVolumeMountPoint(MountPointBuffer(@"\??\Volume{4c1b02c1-d990-11dc-99ae-806e6f6e6963}\")));
            Assert.False(FolderEntry.IsVolumeMountPoint(MountPointBuffer(@"\??\C:\Users\Public")));
            Assert.False(FolderEntry.IsVolumeMountPoint(new byte[6]));
        }

        /// <summary>REPARSE_DATA_BUFFER of a mount point: tag, length, reserved, four name offsets/lengths, then the names.</summary>
        private static byte[] MountPointBuffer(string substituteName)
        {
            byte[] name = System.Text.Encoding.Unicode.GetBytes(substituteName);
            return BitConverter.GetBytes(0xA0000003u)
                .Concat(BitConverter.GetBytes((ushort)(8 + name.Length + 4)))
                .Concat(new byte[2])
                .Concat(BitConverter.GetBytes((ushort)0)).Concat(BitConverter.GetBytes((ushort)name.Length))
                .Concat(BitConverter.GetBytes((ushort)(name.Length + 2))).Concat(BitConverter.GetBytes((ushort)0))
                .Concat(name).Concat(new byte[4]).ToArray();
        }

        [Theory]
        [InlineData(0xA000000Cu, FolderEntry.Handling.Link)]      // symbolic link
        [InlineData(0xA0000003u, FolderEntry.Handling.Link)]      // junction
        [InlineData(0x80000013u, FolderEntry.Handling.Plain)]     // deduplicated file: its data is local
        [InlineData(0x80000017u, FolderEntry.Handling.Plain)]     // CompactOS compressed file
        [InlineData(0x9000001Au, FolderEntry.Handling.LeaveAlone)] // OneDrive placeholder
        [InlineData(0x9000601Au, FolderEntry.Handling.LeaveAlone)] // OneDrive placeholder, another provider state
        [InlineData(0x80000023u, FolderEntry.Handling.LeaveAlone)] // Unix socket
        [InlineData(0x8000001Bu, FolderEntry.Handling.LeaveAlone)] // app execution alias
        public void Reparse_Tags_Decide_What_Happens_To_An_Entry(uint tag, FolderEntry.Handling expected)
            => Assert.Equal(expected, FolderEntry.HandlingOf(0x400, tag));

#if !NETFRAMEWORK
        [WindowsFact]
        public void A_Unix_Socket_In_Use_Is_Left_Alone()
        {
            string path = Path.Combine(Dir("Temp"), "app.sock");
            using (var socket = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified))
            {
                socket.Bind(new System.Net.Sockets.UnixDomainSocketEndPoint(path));
                Clean("Temp");
                Assert.Contains("app.sock", Directory.GetFileSystemEntries(Path.Combine(_root, "Temp")).Select(Path.GetFileName));
            }
        }
#endif

        [WindowsFact]
        public void A_Recycled_Folder_With_A_Junction_Inside_Is_Purged_And_The_Target_Is_Kept()
        {
            string outside = MakeFile(@"Precious\keep.docx");
            string bin = Path.Combine("$Recycle.Bin", "S-1-5-21-1-2-3-1001");
            MakeFile(Path.Combine(bin, "$IAB12CD"), 544);
            MakeFile(Path.Combine(bin, @"$RAB12CD\project\readme.txt"), 100);
            TestFs.CreateDirectoryLink(Path.Combine(_root, bin, @"$RAB12CD\project\data"), Path.Combine(_root, "Precious"));

            new DiskCleaner(false, () => DateTime.Now.AddDays(40)).CleanRecycleBins(30, CancellationToken.None, new[] { _root });

            Assert.True(File.Exists(outside));
            Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(_root, bin)));
        }

        // ---------------------------------------------------------------------------------------- Young folders

        [Fact]
        public void An_Empty_Folder_Younger_Than_The_Minimum_Age_Is_Kept()
        {
            string young = Dir(@"Temp\is-SETUP.tmp");
            Directory.SetCreationTime(young, Recent);
            Directory.SetLastWriteTime(young, Recent);
            string old = Dir(@"Temp\old-empty");

            Clean("Temp");

            Assert.True(Directory.Exists(young), "a running installer may have just created this folder");
            Assert.False(Directory.Exists(old));
        }

        [Fact]
        public void An_Old_Folder_That_Changed_Recently_Is_Kept_Even_When_Cleanup_Empties_It()
        {
            string inUse = Path.GetDirectoryName(MakeFile(@"Temp\app\old.tmp"));
            Directory.SetLastWriteTime(inUse, Recent);

            CleanupStats s = Clean("Temp");

            Assert.Equal(1, s.Files);
            Assert.True(Directory.Exists(inUse));
        }

        // ------------------------------------------------------------------------------------------- Exclusions

        [Fact]
        public void Excluded_Folders_Are_Not_Entered_And_Not_Removed()
        {
            string kept = MakeFile(@"Temp\Contoso\Cache\data.bin");
            string removed = MakeFile(@"Temp\Other\data.bin");
            PathExclusions exclusions = PathExclusions.Parse(Path.Combine(_root, @"Temp\Contoso"), null);

            CleanupStats s = Clean("Temp", TenDaysLater(exclusions: exclusions));

            Assert.True(File.Exists(kept));
            Assert.False(File.Exists(removed));
            Assert.Equal(1, s.Files);
        }

        [Fact]
        public void An_Exclusion_Above_A_Cleanup_Folder_Protects_The_Whole_Folder()
        {
            string kept = MakeFile(@"Users\alice\AppData\Local\Temp\a.tmp");
            PathExclusions exclusions = PathExclusions.Parse(Path.Combine(_root, @"Users\alice"), null);

            Assert.Equal(0, Clean(@"Users\alice\AppData\Local\Temp", TenDaysLater(exclusions: exclusions)).Files);
            Assert.True(File.Exists(kept));
        }

        [Fact]
        public void An_Exclusion_May_Name_A_File_Or_Use_Wildcards_In_A_Segment()
        {
            string log = MakeFile(@"Temp\keep.log");
            string versioned = MakeFile(@"Temp\Vendor-4.2\x.bin");
            string other = MakeFile(@"Temp\Vendors.tmp");
            PathExclusions exclusions = PathExclusions.Parse(
                Path.Combine(_root, @"Temp\keep.log") + "; " + Path.Combine(_root, @"Temp\Vendor-*") + " ;", null);

            Clean("Temp", TenDaysLater(exclusions: exclusions));

            Assert.True(File.Exists(log));
            Assert.True(File.Exists(versioned));
            Assert.False(File.Exists(other));
        }

        [Fact]
        public void The_Recycle_Bin_Honors_Exclusions()
        {
            string bin = Path.Combine("$Recycle.Bin", "S-1-5-21-1-2-3-1001");
            string kept = MakeFile(Path.Combine(bin, "$RAB12CD.txt"));
            MakeFile(Path.Combine(bin, "$IAB12CD.txt"));
            PathExclusions exclusions = PathExclusions.Parse(Path.Combine(_root, "$Recycle.Bin"), null);

            new DiskCleaner(false, () => DateTime.Now.AddDays(40), exclusions: exclusions).CleanRecycleBins(30, CancellationToken.None, new[] { _root });

            Assert.True(File.Exists(kept));
        }

        [Fact]
        public void User_Variables_In_An_Exclusion_Apply_To_Every_Profile()
        {
            PathExclusions e = PathExclusions.Parse(@"%LOCALAPPDATA%\Contoso;%USERPROFILE%\AppData\Local\Temp\Keep;%TEMP%\lab", new[] { @"C:\Users\alice", @"D:\Profiles\bob" });

            Assert.True(e.Covers(@"C:\Users\alice\AppData\Local\Contoso\a.bin"));
            Assert.True(e.Covers(@"d:\profiles\BOB\appdata\local\contoso"));
            Assert.True(e.Covers(@"D:\Profiles\bob\AppData\Local\Temp\Keep\x"));
            Assert.True(e.Covers(@"C:\Users\alice\AppData\Local\Temp\lab"));
            Assert.False(e.Covers(@"C:\Users\alice\AppData\Local\Contoso2\a.bin"));
            Assert.False(e.Covers(@"C:\Users\carol\AppData\Local\Contoso"));
        }

        [Fact]
        public void Machine_Variables_In_An_Exclusion_Are_Expanded()
        {
            string windows = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
            PathExclusions e = PathExclusions.Parse(@"%SystemRoot%\Temp\lab", null);
            Assert.True(e.Covers(windows + @"\Temp\lab\a.tmp"));
        }

        [Fact]
        public void Entries_That_Are_Not_Full_Paths_Are_Reported_And_Ignored()
        {
            PathExclusions e = PathExclusions.Parse(@"Temp\keep; C:\Ok ;%NO_SUCH_VARIABLE%\x;C:\a\..\b;\\server\share\x;C:\", null);
            Assert.True(e.Covers(@"C:\Ok\file"));
            Assert.False(e.Covers(@"C:\Windows\Temp\file"));
            Assert.Equal(new[] { @"Temp\keep", @"%NO_SUCH_VARIABLE%\x", @"C:\a\..\b", @"\\server\share\x", @"C:\" }, e.Rejected);
        }

        [Fact]
        public void Touches_Finds_Folders_That_Contain_Or_Sit_Inside_An_Exclusion()
        {
            PathExclusions e = PathExclusions.Parse(@"C:\Windows.old\Users", null);
            Assert.True(e.Touches(@"C:\Windows.old"));
            Assert.True(e.Touches(@"C:\Windows.old\Users\alice"));
            Assert.False(e.Touches(@"C:\Windows.old2"));
            Assert.False(e.Touches(@"C:\Windows\Temp"));
            Assert.False(PathExclusions.None.Touches(@"C:\Windows.old"));
        }

        // ---------------------------------------------------------------------------------------------- Targets

        [Fact]
        public void The_Web_Cache_Of_New_Outlook_Is_A_Browser_Cache_Target()
        {
            var targets = DiskCleaner.BuildTargets(new CleanupPolicy(), new[] { @"C:\Users\alice" }, @"C:\Windows", @"C:\ProgramData", true)
                .Where(t => t.Group == CleanupGroup.BrowserCaches).Select(t => t.PathPattern.Replace('/', '\\')).ToList();
            Assert.Contains(@"C:\Users\alice\AppData\Local\Microsoft\Olk\EBWebView\*\Cache", targets);
        }
    }
}
