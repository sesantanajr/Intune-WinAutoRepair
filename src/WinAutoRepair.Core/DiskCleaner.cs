using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace WinAutoRepair.Core
{
    /// <summary>One folder (or file pattern) to clean, already resolved to an absolute path that may contain '*' segments.</summary>
    public sealed class CleanupTarget
    {
        public CleanupGroup Group { get; set; }
        public string PathPattern { get; set; }
        public string FilePattern { get; set; } = "*";
        public bool Recursive { get; set; } = true;
        public int MinAgeDays { get; set; }

        public override string ToString() => $"{Group}: {PathPattern}\\{FilePattern} (>{MinAgeDays}d)";
    }

    public sealed class CleanupStats
    {
        public int Files { get; set; }
        public long Bytes { get; set; }
        public int Skipped { get; set; }

        public void Add(CleanupStats other)
        {
            if (other == null) return;
            Files += other.Files;
            Bytes += other.Bytes;
            Skipped += other.Skipped;
        }
    }

    /// <summary>
    /// Native, multi-profile file cleanup. Rules: never follows symbolic links or junctions, only deletes files older
    /// than the target's age (by last write and creation time), skips files in use, removes emptied sub-folders (never
    /// the root of a target), and supports a dry run (Audit mode) that only measures.
    /// </summary>
    public sealed class DiskCleaner
    {
        private readonly bool _dryRun;
        private readonly Func<DateTime> _now;

        public DiskCleaner(bool dryRun = false, Func<DateTime> now = null)
        {
            _dryRun = dryRun;
            _now = now ?? (() => DateTime.Now);
        }

        /// <summary>Builds the native targets for the enabled groups. <paramref name="windowsDir"/> etc. are injectable for tests.</summary>
        public static IReadOnlyList<CleanupTarget> BuildTargets(
            CleanupPolicy policy,
            IEnumerable<string> userProfiles,
            string windowsDir,
            string programData,
            bool includeUpdateDownloadCache)
        {
            var list = new List<CleanupTarget>();
            int age = Math.Max(0, policy.MinFileAgeDays);
            string[] profiles = (userProfiles ?? Enumerable.Empty<string>()).ToArray();

            void Add(CleanupGroup g, string path, int minAge, string pattern = "*", bool recursive = true)
            {
                list.Add(new CleanupTarget { Group = g, PathPattern = path, FilePattern = pattern, Recursive = recursive, MinAgeDays = minAge });
            }

            void AddPerProfile(CleanupGroup g, string relative, int minAge, string pattern = "*", bool recursive = true)
            {
                foreach (string p in profiles)
                    Add(g, Path.Combine(p, relative), minAge, pattern, recursive);
            }

            if (policy.TempFiles)
            {
                Add(CleanupGroup.TempFiles, Path.Combine(windowsDir, "Temp"), age);
                Add(CleanupGroup.TempFiles, Path.Combine(windowsDir, "SystemTemp"), age);
                Add(CleanupGroup.TempFiles, Path.Combine(windowsDir, @"System32\config\systemprofile\AppData\Local\Temp"), age);
                Add(CleanupGroup.TempFiles, Path.Combine(windowsDir, @"ServiceProfiles\LocalService\AppData\Local\Temp"), age);
                Add(CleanupGroup.TempFiles, Path.Combine(windowsDir, @"ServiceProfiles\NetworkService\AppData\Local\Temp"), age);
                AddPerProfile(CleanupGroup.TempFiles, @"AppData\Local\Temp", age);
            }

            if (policy.BrowserCaches)
            {
                string[] chromiumRoots =
                {
                    @"AppData\Local\Microsoft\Edge\User Data",
                    @"AppData\Local\Google\Chrome\User Data",
                    @"AppData\Local\BraveSoftware\Brave-Browser\User Data",
                    @"AppData\Local\Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView"
                };
                string[] chromiumProfileCaches = { "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnWebGPUCache", "DawnGraphiteCache" };
                string[] chromiumRootCaches = { "ShaderCache", "GrShaderCache", "GraphiteDawnCache" };
                foreach (string root in chromiumRoots)
                {
                    foreach (string c in chromiumProfileCaches)
                        AddPerProfile(CleanupGroup.BrowserCaches, Path.Combine(root, "*", c), age);
                    foreach (string c in chromiumRootCaches)
                        AddPerProfile(CleanupGroup.BrowserCaches, Path.Combine(root, c), age);
                }
                AddPerProfile(CleanupGroup.BrowserCaches, @"AppData\Local\Mozilla\Firefox\Profiles\*\cache2", age);
                AddPerProfile(CleanupGroup.BrowserCaches, @"AppData\Local\Microsoft\Windows\INetCache", age);
            }

            if (policy.WindowsUpdateFiles && includeUpdateDownloadCache)
            {
                Add(CleanupGroup.WindowsUpdateFiles, Path.Combine(windowsDir, @"SoftwareDistribution\Download"), Math.Max(age, 3));
            }

            if (policy.ErrorReportsAndLogs)
            {
                foreach (string wer in new[] { "ReportArchive", "ReportQueue", "Temp" })
                    Add(CleanupGroup.ErrorReportsAndLogs, Path.Combine(programData, @"Microsoft\Windows\WER", wer), age);
                AddPerProfile(CleanupGroup.ErrorReportsAndLogs, @"AppData\Local\Microsoft\Windows\WER\ReportArchive", age);
                AddPerProfile(CleanupGroup.ErrorReportsAndLogs, @"AppData\Local\Microsoft\Windows\WER\ReportQueue", age);
                AddPerProfile(CleanupGroup.ErrorReportsAndLogs, @"AppData\Local\CrashDumps", age);
                Add(CleanupGroup.ErrorReportsAndLogs, Path.Combine(windowsDir, "Minidump"), age);
                Add(CleanupGroup.ErrorReportsAndLogs, Path.Combine(windowsDir, "LiveKernelReports"), age, "*.dmp");
                Add(CleanupGroup.ErrorReportsAndLogs, windowsDir, age, "MEMORY.DMP", recursive: false);
                Add(CleanupGroup.ErrorReportsAndLogs, Path.Combine(windowsDir, @"Logs\CBS"), Math.Max(age, 7), "CbsPersist_*", recursive: false);
            }

            if (policy.SystemCaches)
            {
                AddPerProfile(CleanupGroup.SystemCaches, @"AppData\Local\Microsoft\Windows\Explorer", 0, "thumbcache_*.db", recursive: false);
                AddPerProfile(CleanupGroup.SystemCaches, @"AppData\Local\Microsoft\Windows\Explorer", 0, "iconcache_*.db", recursive: false);
                AddPerProfile(CleanupGroup.SystemCaches, @"AppData\Local\D3DSCache", age);
                AddPerProfile(CleanupGroup.SystemCaches, @"AppData\Local\NVIDIA\DXCache", age);
                AddPerProfile(CleanupGroup.SystemCaches, @"AppData\Local\NVIDIA\GLCache", age);
                AddPerProfile(CleanupGroup.SystemCaches, @"AppData\Local\AMD\DxCache", age);
                AddPerProfile(CleanupGroup.SystemCaches, @"AppData\Local\AMD\DxcCache", age);
                AddPerProfile(CleanupGroup.SystemCaches, @"AppData\Local\AMD\VkCache", age);
                AddPerProfile(CleanupGroup.SystemCaches, @"AppData\Local\Intel\ShaderCache", age);
            }

            return list;
        }

        public CleanupStats Clean(CleanupTarget target, CancellationToken ct)
        {
            var stats = new CleanupStats();
            DateTime cutoff = target.MinAgeDays <= 0 ? DateTime.MaxValue : _now().AddDays(-target.MinAgeDays);
            foreach (string dir in ExpandDirectories(target.PathPattern))
            {
                if (ct.IsCancellationRequested) break;
                stats.Add(CleanDirectory(dir, target.FilePattern, cutoff, target.Recursive, ct));
            }
            return stats;
        }

        /// <summary>Resolves '*' segments of a path (no reparse points). Missing folders yield nothing.</summary>
        public static IEnumerable<string> ExpandDirectories(string pattern)
        {
            if (string.IsNullOrEmpty(pattern)) yield break;
            if (pattern.IndexOf('*') < 0)
            {
                if (IsPlainDirectory(pattern)) yield return pattern;
                yield break;
            }

            string root = Path.GetPathRoot(pattern) ?? string.Empty;
            string[] segments = pattern.Substring(root.Length).Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            var current = new List<string> { root.Length > 0 ? root : "." };
            foreach (string seg in segments)
            {
                var next = new List<string>();
                foreach (string basePath in current)
                {
                    if (seg.IndexOf('*') >= 0)
                    {
                        string[] subs;
                        try { subs = Directory.GetDirectories(basePath, seg); }
                        catch { continue; }
                        next.AddRange(subs.Where(IsPlainDirectory));
                    }
                    else
                    {
                        string candidate = Path.Combine(basePath, seg);
                        if (IsPlainDirectory(candidate)) next.Add(candidate);
                    }
                }
                current = next;
                if (current.Count == 0) yield break;
            }
            foreach (string d in current) yield return d;
        }

        private static bool IsPlainDirectory(string path)
        {
            try
            {
                var di = new DirectoryInfo(path);
                return di.Exists && (di.Attributes & FileAttributes.ReparsePoint) == 0;
            }
            catch
            {
                return false;
            }
        }

        public CleanupStats CleanDirectory(string rootPath, string filePattern, DateTime cutoffLocal, bool recursive, CancellationToken ct)
        {
            var stats = new CleanupStats();
            DirectoryInfo root;
            try { root = new DirectoryInfo(rootPath); }
            catch { return stats; }
            if (!root.Exists || (root.Attributes & FileAttributes.ReparsePoint) != 0) return stats;

            var stack = new Stack<DirectoryInfo>();
            var visited = new List<DirectoryInfo>();
            stack.Push(root);

            while (stack.Count > 0 && !ct.IsCancellationRequested)
            {
                DirectoryInfo current = stack.Pop();

                if (recursive)
                {
                    DirectoryInfo[] subDirs;
                    try { subDirs = current.GetDirectories(); }
                    catch { stats.Skipped++; subDirs = new DirectoryInfo[0]; }
                    foreach (DirectoryInfo sub in subDirs)
                    {
                        if ((sub.Attributes & FileAttributes.ReparsePoint) != 0)
                            continue; // never traverse links/junctions
                        stack.Push(sub);
                        visited.Add(sub);
                    }
                }

                FileInfo[] files;
                try { files = current.GetFiles(string.IsNullOrEmpty(filePattern) ? "*" : filePattern); }
                catch { stats.Skipped++; continue; }

                foreach (FileInfo fi in files)
                {
                    if (ct.IsCancellationRequested) break;
                    try
                    {
                        if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) { DeleteLinkOnly(fi); continue; }
                        DateTime stamp = fi.CreationTime > fi.LastWriteTime ? fi.CreationTime : fi.LastWriteTime;
                        if (stamp >= cutoffLocal) continue;
                        long len = fi.Length;
                        if (!_dryRun)
                        {
                            if ((fi.Attributes & (FileAttributes.ReadOnly | FileAttributes.System | FileAttributes.Hidden)) != 0)
                                fi.Attributes = FileAttributes.Normal;
                            fi.Delete();
                        }
                        stats.Files++;
                        stats.Bytes += len;
                    }
                    catch
                    {
                        stats.Skipped++; // in use or access denied
                    }
                }
            }

            if (!_dryRun && recursive)
            {
                for (int i = visited.Count - 1; i >= 0 && !ct.IsCancellationRequested; i--)
                {
                    try
                    {
                        DirectoryInfo d = visited[i];
                        d.Refresh();
                        if (d.Exists && !d.EnumerateFileSystemInfos().Any())
                            d.Delete();
                    }
                    catch { }
                }
            }
            return stats;
        }

        private void DeleteLinkOnly(FileInfo link)
        {
            // A file symlink inside a temp/cache folder: removing the link never touches its target.
            if (_dryRun) return;
            try { link.Delete(); } catch { }
        }

        /// <summary>
        /// Recycle Bin of every user on every fixed drive: removes items deleted more than <paramref name="minAgeDays"/>
        /// days ago ($I metadata + $R payload). 0 = everything.
        /// </summary>
        public CleanupStats CleanRecycleBins(int minAgeDays, CancellationToken ct, IEnumerable<string> driveRoots = null)
        {
            var stats = new CleanupStats();
            DateTime cutoff = minAgeDays <= 0 ? DateTime.MaxValue : _now().AddDays(-minAgeDays);
            IEnumerable<string> roots = driveRoots ?? DriveInfo.GetDrives()
                .Where(d => { try { return d.DriveType == DriveType.Fixed && d.IsReady; } catch { return false; } })
                .Select(d => d.RootDirectory.FullName);

            foreach (string driveRoot in roots)
            {
                if (ct.IsCancellationRequested) break;
                var binDir = new DirectoryInfo(Path.Combine(driveRoot, "$Recycle.Bin"));
                if (!binDir.Exists) continue;

                DirectoryInfo[] sidDirs;
                try { sidDirs = binDir.GetDirectories(); }
                catch { stats.Skipped++; continue; }

                foreach (DirectoryInfo sidDir in sidDirs)
                {
                    if (ct.IsCancellationRequested) break;
                    if ((sidDir.Attributes & FileAttributes.ReparsePoint) != 0) continue;

                    FileInfo[] metaFiles;
                    try { metaFiles = sidDir.GetFiles("$I*"); }
                    catch { stats.Skipped++; continue; }

                    foreach (FileInfo meta in metaFiles)
                    {
                        if (ct.IsCancellationRequested) break;
                        if (meta.LastWriteTime >= cutoff) continue;

                        string payloadPath = Path.Combine(sidDir.FullName, "$R" + meta.Name.Substring(2));
                        try
                        {
                            if (Directory.Exists(payloadPath))
                            {
                                stats.Add(CleanDirectory(payloadPath, "*", DateTime.MaxValue, recursive: true, ct));
                                if (!_dryRun)
                                {
                                    var pd = new DirectoryInfo(payloadPath);
                                    if (pd.Exists && !pd.EnumerateFileSystemInfos().Any()) pd.Delete();
                                }
                            }
                            else if (File.Exists(payloadPath))
                            {
                                var pfi = new FileInfo(payloadPath);
                                long len = pfi.Length;
                                if (!_dryRun)
                                {
                                    pfi.Attributes = FileAttributes.Normal;
                                    pfi.Delete();
                                }
                                stats.Files++;
                                stats.Bytes += len;
                            }
                            if (!_dryRun && !File.Exists(payloadPath) && !Directory.Exists(payloadPath))
                            {
                                meta.Attributes = FileAttributes.Normal;
                                meta.Delete();
                            }
                        }
                        catch
                        {
                            stats.Skipped++;
                        }
                    }
                }
            }
            return stats;
        }
    }
}
