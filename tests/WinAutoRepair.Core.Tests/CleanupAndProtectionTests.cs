using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using WinAutoRepair.Core;
using Xunit;

namespace WinAutoRepair.Core.Tests
{
    public sealed class CleanupAndProtectionTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "war-clean-" + Guid.NewGuid().ToString("N"));

        public CleanupAndProtectionTests()
        {
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { }
        }

        private string MakeFile(string relative, int bytes = 1000)
        {
            string path = Path.Combine(_root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, new byte[bytes]);
            return path;
        }

        private static DiskCleaner CleanerAt(int daysFromNow, bool dryRun = false)
            => new DiskCleaner(dryRun, () => DateTime.Now.AddDays(daysFromNow));

        // -------------------------------------------------------------------------------------- DiskCleaner

        [Fact]
        public void Cleaner_Respects_Age_Removes_Empty_Subfolders_And_Keeps_The_Target_Root()
        {
            MakeFile(Path.Combine("Temp", "a.tmp"), 4000);
            MakeFile(Path.Combine("Temp", "sub", "deep", "b.log"), 6000);
            var target = new CleanupTarget { Group = CleanupGroup.TempFiles, PathPattern = Path.Combine(_root, "Temp"), MinAgeDays = 2 };

            // Files created now are younger than 2 days: nothing is removed
            CleanupStats fresh = CleanerAt(0).Clean(target, CancellationToken.None);
            Assert.Equal(0, fresh.Files);
            Assert.True(File.Exists(Path.Combine(_root, "Temp", "a.tmp")));

            // Dry run (Audit mode) measures but deletes nothing
            CleanupStats estimate = CleanerAt(10, dryRun: true).Clean(target, CancellationToken.None);
            Assert.Equal(2, estimate.Files);
            Assert.Equal(10000, estimate.Bytes);
            Assert.True(File.Exists(Path.Combine(_root, "Temp", "sub", "deep", "b.log")));

            // Ten days later both files are old: removed, empty sub-folders removed, root kept
            CleanupStats real = CleanerAt(10).Clean(target, CancellationToken.None);
            Assert.Equal(2, real.Files);
            Assert.Equal(10000, real.Bytes);
            Assert.True(Directory.Exists(Path.Combine(_root, "Temp")));
            Assert.False(Directory.Exists(Path.Combine(_root, "Temp", "sub")));
        }

        [Fact]
        public void Cleaner_Never_Follows_Directory_Links()
        {
            string outside = MakeFile(Path.Combine("Precious", "keep.docx"));
            MakeFile(Path.Combine("Cache", "x.bin"));
            string link = Path.Combine(_root, "Cache", "link-to-precious");
            try { Directory.CreateSymbolicLink(link, Path.Combine(_root, "Precious")); }
            catch (Exception) { return; } // no symlink privilege on this host: covered by the Windows integration tests

            var target = new CleanupTarget { PathPattern = Path.Combine(_root, "Cache"), MinAgeDays = 0 };
            CleanupStats s = CleanerAt(0).Clean(target, CancellationToken.None);
            Assert.Equal(1, s.Files);
            Assert.True(File.Exists(outside), "a file behind a directory link must never be deleted");
        }

        [Fact]
        public void Cleaner_Expands_Wildcard_Segments_For_Browser_Profiles()
        {
            MakeFile(Path.Combine("User Data", "Default", "Cache", "Cache_Data", "f_000001"));
            MakeFile(Path.Combine("User Data", "Profile 1", "Cache", "Cache_Data", "f_000002"));
            MakeFile(Path.Combine("User Data", "Profile 1", "Bookmarks"));
            Directory.CreateDirectory(Path.Combine(_root, "User Data", "Profile 2"));

            string[] dirs = DiskCleaner.ExpandDirectories(Path.Combine(_root, "User Data", "*", "Cache")).OrderBy(d => d).ToArray();
            Assert.Equal(2, dirs.Length);
            Assert.EndsWith(Path.Combine("Default", "Cache"), dirs[0]);

            var target = new CleanupTarget { PathPattern = Path.Combine(_root, "User Data", "*", "Cache"), MinAgeDays = 2 };
            Assert.Equal(2, CleanerAt(5).Clean(target, CancellationToken.None).Files);
            Assert.True(File.Exists(Path.Combine(_root, "User Data", "Profile 1", "Bookmarks")), "browser data outside the cache is never touched");
            Assert.Empty(DiskCleaner.ExpandDirectories(Path.Combine(_root, "Missing", "*", "Cache")));
        }

        [Fact]
        public void Cleaner_Empties_Recycle_Bins_By_Deletion_Age()
        {
            string bin = Path.Combine("$Recycle.Bin", "S-1-5-21-1-2-3-1001");
            MakeFile(Path.Combine(bin, "$IAB12CD.txt"), 544);
            MakeFile(Path.Combine(bin, "$RAB12CD.txt"), 5000);
            MakeFile(Path.Combine(bin, "$IEF34GH"), 544);
            MakeFile(Path.Combine(bin, "$REF34GH", "folder", "photo.jpg"), 7000);
            MakeFile(Path.Combine(bin, "desktop.ini"), 100);

            var roots = new[] { _root };
            Assert.Equal(0, CleanerAt(0).CleanRecycleBins(30, CancellationToken.None, roots).Files);

            CleanupStats s = CleanerAt(40).CleanRecycleBins(30, CancellationToken.None, roots);
            Assert.Equal(2, s.Files);
            Assert.Equal(12000, s.Bytes);
            string[] left = Directory.GetFileSystemEntries(Path.Combine(_root, bin)).Select(Path.GetFileName).ToArray();
            Assert.Equal(new[] { "desktop.ini" }, left);
        }

        [Fact]
        public void BuildTargets_Covers_Every_Profile_And_Honors_Groups()
        {
            var all = new CleanupPolicy { PreviousWindowsInstallation = true, DriverPackages = true };
            string[] profiles = { @"C:\Users\alice", @"C:\Users\bob" };
            // Windows paths: normalize separators so the test also runs on Linux
            var targets = DiskCleaner.BuildTargets(all, profiles, @"C:\Windows", @"C:\ProgramData", includeUpdateDownloadCache: true)
                .Select(t => { t.PathPattern = t.PathPattern.Replace('/', '\\'); return t; }).ToList();

            foreach (string p in profiles)
            {
                Assert.Contains(targets, t => t.Group == CleanupGroup.TempFiles && t.PathPattern.StartsWith(p) && t.PathPattern.EndsWith(@"AppData\Local\Temp"));
                Assert.Contains(targets, t => t.Group == CleanupGroup.BrowserCaches && t.PathPattern.StartsWith(p) && t.PathPattern.Contains(@"Microsoft\Edge\User Data\*\Cache"));
                Assert.Contains(targets, t => t.Group == CleanupGroup.BrowserCaches && t.PathPattern.StartsWith(p) && t.PathPattern.Contains(@"Firefox\Profiles\*\cache2"));
                Assert.Contains(targets, t => t.Group == CleanupGroup.ErrorReportsAndLogs && t.PathPattern.StartsWith(p) && t.PathPattern.EndsWith("CrashDumps"));
                Assert.Contains(targets, t => t.Group == CleanupGroup.SystemCaches && t.PathPattern.StartsWith(p) && t.FilePattern == "thumbcache_*.db" && t.MinAgeDays == 0);
            }
            Assert.Contains(targets, t => t.PathPattern == @"C:\Windows\SoftwareDistribution\Download");
            Assert.Contains(targets, t => t.FilePattern == "MEMORY.DMP" && !t.Recursive);
            Assert.All(targets.Where(t => t.Group != CleanupGroup.SystemCaches || t.FilePattern == "*"), t => Assert.True(t.MinAgeDays >= 2));
            Assert.DoesNotContain(targets, t => t.PathPattern.IndexOf("Cookies", StringComparison.OrdinalIgnoreCase) >= 0);

            // Windows Update busy or restart pending: the download cache is left alone
            Assert.DoesNotContain(DiskCleaner.BuildTargets(all, profiles, @"C:\Windows", @"C:\ProgramData", false),
                t => t.PathPattern.Contains("SoftwareDistribution"));

            // Groups switched off produce no targets
            var onlyTemp = new CleanupPolicy { BrowserCaches = false, WindowsUpdateFiles = false, ErrorReportsAndLogs = false, SystemCaches = false, RecycleBin = false };
            Assert.All(DiskCleaner.BuildTargets(onlyTemp, profiles, @"C:\Windows", @"C:\ProgramData", true), t => Assert.Equal(CleanupGroup.TempFiles, t.Group));

            // Every group except the recycle bin maps to Disk Cleanup handlers
            foreach (CleanupGroup g in Enum.GetValues(typeof(CleanupGroup)))
                Assert.True(g == CleanupGroup.RecycleBin || WarConstants.CleanmgrHandlers[g].Length > 0, g.ToString());
        }

        // ------------------------------------------------------------------------------ Uninstall protection

        [Fact]
        public void Uninstall_Protection_Accepts_Plain_And_Hashed_Passwords_And_Never_Leaks_Them()
        {
            var store = new DictionaryPolicyValueProvider();
            EffectivePolicy off = PolicyLoader.Load(store);
            var log = new FakeLogger();
            Assert.Equal(UninstallGuard.Allowed, UninstallGuard.Check(off, "", log));

            // Enabled without a password: not active (never locks the device out)
            store.Set("UninstallProtection", "Enabled", 1);
            Assert.False(PolicyLoader.Load(store).UninstallProtection.IsActive);

            store.Set("UninstallProtection", "Password", "  S3cret-Pass!  ");
            EffectivePolicy plain = PolicyLoader.Load(store);
            Assert.True(plain.UninstallProtection.IsActive);
            Assert.Equal(UninstallGuard.Denied, UninstallGuard.Check(plain, "", log));
            Assert.Equal(UninstallGuard.Denied, UninstallGuard.Check(plain, "s3cret-pass!", log));
            Assert.Equal(UninstallGuard.Denied, UninstallGuard.Check(plain, "S3cret-Pass!x", log));
            Assert.Equal(UninstallGuard.Allowed, UninstallGuard.Check(plain, "S3cret-Pass!", log));
            Assert.Equal(3, log.Events.Count(e => e == 1022));
            Assert.Contains(1023, log.Events);

            string hash = "sha256:" + EffectivePolicy.ComputeSha256Hex("Correct Horse 9").ToLowerInvariant();
            store.Set("UninstallProtection", "Password", hash);
            EffectivePolicy hashed = PolicyLoader.Load(store);
            Assert.True(hashed.UninstallProtection.PasswordIsHash);
            Assert.Equal(UninstallGuard.Allowed, UninstallGuard.Check(hashed, "Correct Horse 9", log));
            Assert.Equal(UninstallGuard.Denied, UninstallGuard.Check(hashed, hash, log));

            // Disabled policy: removal allowed again even with a stored password
            store.Set("UninstallProtection", "Enabled", 0);
            Assert.Equal(UninstallGuard.Allowed, UninstallGuard.Check(PolicyLoader.Load(store), "", log));

            // 'policy --json', the status JSON and the fingerprint never contain the password
            string json = SimpleJson.Serialize(plain, indented: true);
            Assert.DoesNotContain("S3cret", json);
            Assert.Contains("\"isActive\": true", json);
            string hashedJson = SimpleJson.Serialize(hashed, indented: false);
            Assert.DoesNotContain(hash.Substring(10, 20), hashedJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(log.Lines, l => l.Contains("S3cret") || l.Contains("Correct Horse"));
        }

        [Fact]
        public void Admx_Help_Text_Is_English_And_Documents_Every_Group()
        {
            string root = new DirectoryInfo(AppContext.BaseDirectory).FullName;
            while (!File.Exists(Path.Combine(root, "WinAutoRepair.sln"))) root = Path.GetDirectoryName(root);
            string adml = File.ReadAllText(Path.Combine(root, "ADMX", "en-US", "WinAutoRepair.adml"), Encoding.UTF8);
            Assert.DoesNotMatch("[áéíóúãõç]", adml);
            foreach (string needle in new[] { "UNINSTALL_PASSWORD", "Uninstall-WinAutoRepair.ps1 -Password", "/LimitAccess", "WIM:", "Windows.old", "/ResetBase", "every user profile", "Windows 11, version 24H2" })
                Assert.Contains(needle, adml);
        }
    }
}
