using System;
using System.Collections.Generic;
using System.Linq;

namespace WinAutoRepair.Core
{
    /// <summary>Chooses the parts (handlers) of Windows Disk Cleanup that a cleanup policy may run.</summary>
    internal static class CleanmgrHandlers
    {
        private static readonly string[] SetupFolders =
        {
            @"%SystemDrive%\Windows.old", @"%SystemDrive%\$Windows.~BT", @"%SystemDrive%\$Windows.~WS", @"%SystemDrive%\$Windows.~LS",
            @"%SystemDrive%\$Windows.~Q", @"%SystemDrive%\$INPLACE.~TR", @"%SystemDrive%\$UPGRADE.~OS", @"%SystemDrive%\ESD", @"%SystemRoot%\Panther"
        };

        private const string SystemProfile = @"%SystemRoot%\System32\config\systemprofile\AppData\Local";
        private const string NetworkServiceProfile = @"%SystemRoot%\ServiceProfiles\NetworkService\AppData\Local";

        /// <summary>
        /// Where each handler deletes files. A handler cannot be told to spare a folder, so it is skipped when one of its
        /// folders contains an excluded path. Windows registers the folders of some handlers; those are added at run time.
        /// </summary>
        internal static readonly IReadOnlyDictionary<string, string[]> KnownFolders = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["Temporary Files"] = new[] { @"%SystemRoot%\Temp", @"%SystemRoot%\SystemTemp" },
            ["Temporary Setup Files"] = SetupFolders,
            ["Active Setup Temp Folders"] = new[] { @"%SystemRoot%\msdownld.tmp", @"%SystemDrive%\msdownld.tmp" },
            ["Old ChkDsk Files"] = new[] { @"%SystemDrive%\FOUND.000" },
            ["Temporary Sync Files"] = new[] { @"%SystemRoot%\CSC" },
            ["Downloaded Program Files"] = new[] { @"%SystemRoot%\Downloaded Program Files" },
            ["Internet Cache Files"] = new[] { SystemProfile + @"\Microsoft\Windows\INetCache" },
            ["Offline Pages Files"] = new[] { @"%SystemRoot%\Offline Web Pages" },
            ["Delivery Optimization Files"] = new[] { NetworkServiceProfile + @"\Microsoft\Windows\DeliveryOptimization", @"%SystemRoot%\SoftwareDistribution\DeliveryOptimization" },
            ["BranchCache"] = new[] { NetworkServiceProfile + @"\PeerDistRepub" },
            ["Windows Error Reporting Files"] = new[] { @"%ProgramData%\Microsoft\Windows\WER" },
            ["System error memory dump files"] = new[] { @"%SystemRoot%\MEMORY.DMP" },
            ["System error minidump files"] = new[] { @"%SystemRoot%\Minidump" },
            ["Setup Log Files"] = new[] { @"%SystemRoot%\setupact.log", @"%SystemRoot%\setuperr.log" },
            ["Windows Upgrade Log Files"] = SetupFolders,
            ["Feedback Hub Archive log files"] = new[] { @"%ProgramData%\Microsoft\Diagnosis\FeedbackArchive" },
            ["Diagnostic Data Viewer database files"] = new[] { @"%ProgramData%\Microsoft\Diagnosis\EventTranscript" },
            ["D3D Shader Cache"] = new[] { SystemProfile + @"\D3DSCache" },
            ["Windows Defender"] = new[] { @"%ProgramData%\Microsoft\Windows Defender" },
            ["RetailDemo Offline Content"] = new[] { @"%ProgramData%\Microsoft\Windows\RetailDemo" },
            ["Previous Installations"] = SetupFolders,
            ["Upgrade Discarded Files"] = SetupFolders,
            ["Windows ESD installation files"] = SetupFolders,
            ["Device Driver Packages"] = new[] { @"%SystemRoot%\System32\DriverStore" }
        };

        /// <param name="registeredFolders">The "Folder" value of a handler in the registry ("a|b|c"), or null.</param>
        internal static IEnumerable<string> Select(CleanupPolicy cleanup, PathExclusions exclusions, Func<string, string> registeredFolders)
        {
            return cleanup.EnabledGroups()
                .SelectMany(group => WarConstants.CleanmgrHandlers[group])
                .Where(handler => !FoldersOf(handler, registeredFolders).Any(exclusions.Touches));
        }

        private static IEnumerable<string> FoldersOf(string handler, Func<string, string> registeredFolders)
        {
            string windows = SystemPaths.WindowsDir;
            string drive = SystemPaths.SystemDrive.TrimEnd('\\');
            IEnumerable<string> registered = (registeredFolders(handler) ?? string.Empty)
                .Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(folder => folder.Trim().TrimEnd('\\'))
                // "?:" stands for any drive. The two handlers registered on the Windows folder take only a few files right in it.
                .Select(folder => folder.StartsWith("?:", StringComparison.Ordinal) ? drive + folder.Substring(2) : folder)
                .Where(folder => !string.Equals(folder, windows, StringComparison.OrdinalIgnoreCase));
            IEnumerable<string> known = KnownFolders.TryGetValue(handler, out string[] list) ? list : Enumerable.Empty<string>();
            return known.Select(Environment.ExpandEnvironmentVariables).Concat(registered);
        }
    }
}
