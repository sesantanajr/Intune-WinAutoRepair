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
    /// On Windows these folders are user-controlled while the agent runs as SYSTEM, so every object is opened, checked and
    /// deleted through one handle (<see cref="SafeDelete"/>); cleanup roots redirected by a link are skipped with a warning.
    /// </summary>
    public sealed class DiskCleaner
    {
        private readonly bool _dryRun;
        private readonly Func<DateTime> _now;
        private readonly IWarLogger _log;

        public DiskCleaner(bool dryRun = false, Func<DateTime> now = null, IWarLogger log = null)
        {
            _dryRun = dryRun;
            _now = now ?? (() => DateTime.Now);
            _log = log;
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
            Action<string> onLink = null;
            if (WindowsSystemInspector.IsWindows)
                onLink = link => { stats.Skipped++; WarnSkippedRoot(link, null); };
            foreach (string dir in ExpandDirectoriesCore(target.PathPattern, onLink))
            {
                if (ct.IsCancellationRequested) break;
                stats.Add(CleanDirectory(dir, target.FilePattern, cutoff, target.Recursive, ct));
            }
            return stats;
        }

        /// <summary>Resolves '*' segments of a path (no reparse points). Missing folders yield nothing.</summary>
        public static IEnumerable<string> ExpandDirectories(string pattern) => ExpandDirectoriesCore(pattern, null);

        /// <summary>As <see cref="ExpandDirectories"/>; <paramref name="onLink"/> hears about each junction/symlink it refuses.</summary>
        private static IEnumerable<string> ExpandDirectoriesCore(string pattern, Action<string> onLink)
        {
            if (string.IsNullOrEmpty(pattern)) yield break;

            void Consider(string candidate, List<string> into)
            {
                DirProbe probe = ProbeDirectory(candidate);
                if (probe == DirProbe.Plain) into.Add(candidate);
                else if (probe == DirProbe.Link) onLink?.Invoke(candidate);
            }

            if (pattern.IndexOf('*') < 0)
            {
                var single = new List<string>(1);
                Consider(pattern, single);
                foreach (string d in single) yield return d;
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
                        foreach (string sub in subs) Consider(sub, next);
                    }
                    else
                    {
                        Consider(Path.Combine(basePath, seg), next);
                    }
                }
                current = next;
                if (current.Count == 0) yield break;
            }
            foreach (string d in current) yield return d;
        }

        private enum DirProbe { Missing, Plain, Link }

        private static DirProbe ProbeDirectory(string path)
        {
            try
            {
                var di = new DirectoryInfo(path);
                if (!di.Exists) return DirProbe.Missing;
                return (di.Attributes & FileAttributes.ReparsePoint) == 0 ? DirProbe.Plain : DirProbe.Link;
            }
            catch
            {
                return DirProbe.Missing;
            }
        }

        private void WarnSkippedRoot(string path, string resolvedTo)
        {
            string why = resolvedTo == null ? "it is a junction or symbolic link" : $"it resolves to {resolvedTo} through a junction or link";
            _log?.Write("Cleanup", $"Cleanup folder skipped: {path} ({why}); links are never followed.", WarLogSeverity.Warning);
        }

        public CleanupStats CleanDirectory(string rootPath, string filePattern, DateTime cutoffLocal, bool recursive, CancellationToken ct)
        {
            if (WindowsSystemInspector.IsWindows) return CleanDirectoryBound(rootPath, filePattern, cutoffLocal, recursive, ct);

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

        // ------------------------------------------------------------------------------ Windows: handle-bound

        private enum BoundOutcome { Deleted, NotOld, Gone, Skipped }

        /// <summary>
        /// Windows counterpart of <see cref="CleanDirectory"/>: same rules and counts, but every folder is re-validated by
        /// handle before it is listed and every file/folder is checked and deleted through its own handle, so a junction or
        /// object-manager link swapped in after a check can never redirect a delete or attribute change.
        /// </summary>
        private CleanupStats CleanDirectoryBound(string rootPath, string filePattern, DateTime cutoffLocal, bool recursive, CancellationToken ct)
        {
            var stats = new CleanupStats();
            string root = OpenCleanupRoot(rootPath, stats);
            if (root == null) return stats;

            string pattern = string.IsNullOrEmpty(filePattern) ? "*" : filePattern;
            var stack = new Stack<string>();
            var visited = new List<string>();
            stack.Push(root);

            while (stack.Count > 0 && !ct.IsCancellationRequested)
            {
                string current = stack.Pop();
                FileInfo[] files;

                // The folder is listed only while a handle proves it is still the plain folder inside the root
                if (SafeDelete.Open(current, SafeDelete.EntryKind.Directory, forDelete: false, out SafeDelete.Entry parent) != SafeDelete.OpenResult.Opened)
                {
                    stats.Skipped++;
                    continue;
                }
                using (parent)
                {
                    if (!parent.IsPlainAt(current, root, allowRoot: true))
                    {
                        stats.Skipped++;
                        continue;
                    }

                    var currentDir = new DirectoryInfo(current);
                    if (recursive)
                    {
                        DirectoryInfo[] subDirs;
                        try { subDirs = currentDir.GetDirectories(); }
                        catch { stats.Skipped++; subDirs = new DirectoryInfo[0]; }
                        foreach (DirectoryInfo sub in subDirs)
                        {
                            if ((sub.Attributes & FileAttributes.ReparsePoint) != 0)
                                continue; // never traverse links/junctions
                            string child = SafeDelete.Join(current, sub.Name);
                            stack.Push(child);
                            visited.Add(child);
                        }
                    }

                    try { files = currentDir.GetFiles(pattern); }
                    catch { stats.Skipped++; continue; }
                }

                foreach (FileInfo fi in files)
                {
                    if (ct.IsCancellationRequested) break;
                    string path = SafeDelete.Join(current, fi.Name);
                    try
                    {
                        if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) { DeleteLinkOnlyBound(path, root); continue; }
                        DateTime stamp = fi.CreationTime > fi.LastWriteTime ? fi.CreationTime : fi.LastWriteTime;
                        if (stamp >= cutoffLocal) continue;
                        BoundOutcome outcome = DeleteOldFileBound(path, root, cutoffLocal, out long len);
                        if (outcome == BoundOutcome.Skipped) { stats.Skipped++; continue; }
                        if (outcome != BoundOutcome.Deleted) continue;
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
                        if (SafeDelete.Open(visited[i], SafeDelete.EntryKind.Directory, forDelete: true, out SafeDelete.Entry d) != SafeDelete.OpenResult.Opened)
                            continue;
                        using (d)
                        {
                            // Never the root; the delete itself fails while the folder still has entries
                            if (d.IsPlainAt(visited[i], root)) SafeDelete.Delete(d);
                        }
                    }
                    catch { }
                }
            }
            return stats;
        }

        /// <summary>
        /// Windows: opens a cleanup root without following a final link and returns its final path, or null when it is
        /// missing, unreadable or redirected (a junction/symlink itself, or a junction on a parent such as AppData or Local).
        /// </summary>
        private string OpenCleanupRoot(string rootPath, CleanupStats stats)
        {
            string expected;
            try { expected = Path.GetFullPath(rootPath); }
            catch { return null; }

            SafeDelete.OpenResult result = SafeDelete.Open(expected, SafeDelete.EntryKind.Directory, forDelete: false, out SafeDelete.Entry entry);
            if (result == SafeDelete.OpenResult.NotFound) return null;
            if (result != SafeDelete.OpenResult.Opened) { stats.Skipped++; return null; }
            using (entry)
            {
                if (entry.IsReparsePoint) { stats.Skipped++; WarnSkippedRoot(expected, null); return null; }
                if (!entry.IsDirectory) return null; // a file where the folder should be: nothing to clean
                if (!SafeDelete.IsSamePath(entry.FinalPath, expected)) { stats.Skipped++; WarnSkippedRoot(expected, entry.FinalPath); return null; }
                return entry.FinalPath;
            }
        }

        /// <summary>Deletes one file older than the cutoff (re-checked from its handle) through that handle.</summary>
        private BoundOutcome DeleteOldFileBound(string path, string root, DateTime cutoffLocal, out long length)
        {
            length = 0;
            SafeDelete.OpenResult result = SafeDelete.Open(path, SafeDelete.EntryKind.File, forDelete: !_dryRun, out SafeDelete.Entry entry);
            if (result == SafeDelete.OpenResult.NotFound) return BoundOutcome.Gone;
            if (result != SafeDelete.OpenResult.Opened) return BoundOutcome.Skipped;
            using (entry)
            {
                if (!entry.IsPlainAt(path, root)) return BoundOutcome.Skipped;
                DateTime stamp = entry.CreationTimeLocal > entry.LastWriteTimeLocal ? entry.CreationTimeLocal : entry.LastWriteTimeLocal;
                if (stamp >= cutoffLocal) return BoundOutcome.NotOld;
                length = entry.Length;
                if (!_dryRun && !SafeDelete.Delete(entry)) return BoundOutcome.Skipped;
                return BoundOutcome.Deleted;
            }
        }

        /// <summary>A file symlink inside a temp/cache folder: the link itself is removed through its own handle, never its target.</summary>
        private void DeleteLinkOnlyBound(string path, string root)
        {
            if (_dryRun) return;
            try
            {
                if (SafeDelete.Open(path, SafeDelete.EntryKind.File, forDelete: true, out SafeDelete.Entry entry) != SafeDelete.OpenResult.Opened) return;
                using (entry)
                {
                    if (entry.IsLinkAt(path, root)) SafeDelete.Delete(entry);
                }
            }
            catch { }
        }

        /// <summary>Windows counterpart of the per-drive part of <see cref="CleanRecycleBins"/>: the bin and each SID folder are validated roots.</summary>
        private CleanupStats CleanRecycleBinBound(string driveRoot, DateTime cutoff, CancellationToken ct)
        {
            var stats = new CleanupStats();
            string bin = OpenCleanupRoot(Path.Combine(driveRoot, "$Recycle.Bin"), stats);
            if (bin == null) return stats;

            DirectoryInfo[] sidDirs;
            try { sidDirs = new DirectoryInfo(bin).GetDirectories(); }
            catch { stats.Skipped++; return stats; }

            foreach (DirectoryInfo sidDir in sidDirs)
            {
                if (ct.IsCancellationRequested) break;
                if ((sidDir.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                string sid = OpenCleanupRoot(SafeDelete.Join(bin, sidDir.Name), stats);
                if (sid == null) continue;

                FileInfo[] metaFiles;
                try { metaFiles = new DirectoryInfo(sid).GetFiles("$I*"); }
                catch { stats.Skipped++; continue; }

                foreach (FileInfo meta in metaFiles)
                {
                    if (ct.IsCancellationRequested) break;
                    if (meta.LastWriteTime >= cutoff) continue;
                    try { PurgeRecycledItemBound(sid, meta.Name, cutoff, stats, ct); }
                    catch { stats.Skipped++; }
                }
            }
            return stats;
        }

        /// <summary>One recycled item: the $R payload (file, folder or a deleted link itself), then its $I metadata once the payload is gone.</summary>
        private void PurgeRecycledItemBound(string sidRoot, string metaName, DateTime cutoff, CleanupStats stats, CancellationToken ct)
        {
            string metaPath = SafeDelete.Join(sidRoot, metaName);
            string payloadPath = SafeDelete.Join(sidRoot, "$R" + metaName.Substring(2));

            SafeDelete.OpenResult result = SafeDelete.Open(metaPath, SafeDelete.EntryKind.File, forDelete: !_dryRun, out SafeDelete.Entry meta);
            if (result == SafeDelete.OpenResult.NotFound) return;
            if (result != SafeDelete.OpenResult.Opened) { stats.Skipped++; return; }
            using (meta)
            {
                if (!meta.IsPlainAt(metaPath, sidRoot)) { stats.Skipped++; return; }
                if (meta.LastWriteTimeLocal >= cutoff) return;

                bool payloadGone;
                result = SafeDelete.Open(payloadPath, SafeDelete.EntryKind.Any, forDelete: !_dryRun, out SafeDelete.Entry payload);
                if (result == SafeDelete.OpenResult.NotFound)
                {
                    payloadGone = true;
                }
                else if (result != SafeDelete.OpenResult.Opened)
                {
                    stats.Skipped++;
                    return;
                }
                else
                {
                    using (payload)
                    {
                        bool isLink = payload.IsReparsePoint;
                        if (!(isLink ? payload.IsLinkAt(payloadPath, sidRoot) : payload.IsPlainAt(payloadPath, sidRoot))) { stats.Skipped++; return; }

                        if (payload.IsDirectory && !isLink)
                        {
                            stats.Add(CleanDirectoryBound(payloadPath, "*", DateTime.MaxValue, recursive: true, ct));
                            payloadGone = !_dryRun && SafeDelete.Delete(payload); // fails while anything is left inside
                        }
                        else
                        {
                            // A file, or a deleted junction/symlink: the object itself is removed, never a link target
                            long len = payload.IsDirectory ? 0 : payload.Length;
                            if (!_dryRun && !SafeDelete.Delete(payload)) { stats.Skipped++; return; }
                            if (!payload.IsDirectory)
                            {
                                stats.Files++;
                                stats.Bytes += len;
                            }
                            payloadGone = !_dryRun;
                        }
                    }
                }

                if (!_dryRun && payloadGone && !SafeDelete.Delete(meta)) stats.Skipped++;
            }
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
                if (WindowsSystemInspector.IsWindows)
                {
                    stats.Add(CleanRecycleBinBound(driveRoot, cutoff, ct));
                    continue;
                }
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
