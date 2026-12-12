using System;
using System.Collections.Generic;

namespace WinAutoRepair.Core
{
    /// <summary>Cleanup groups exposed by the "Disk cleanup" policy (one checkbox each).</summary>
    public enum CleanupGroup
    {
        TempFiles,
        BrowserCaches,
        WindowsUpdateFiles,
        ErrorReportsAndLogs,
        SystemCaches,
        RecycleBin,
        PreviousWindowsInstallation,
        DriverPackages
    }

    public static class WarConstants
    {
        /// <summary>Product version (Major.Minor.Patch), from the assembly file version set by Directory.Build.props.</summary>
        public static readonly string Version = ReadProductVersion();
        public const string ServiceName = "WinAutoRepair";
        public const string ProductName = "WinAutoRepair"; // MSI ProductName, checked by the self-update
        public const string ServiceDisplayName = "WinAutoRepair Maintenance Agent";
        public const string ProductUrl = "https://github.com/sesantanajr/Intune-WinAutoRepair";

        /// <summary>Windows 11 24H2 / Windows Server 2025.</summary>
        public const int MinimumWindowsBuild = 26100;

        public const string PolicyRootKey = @"SOFTWARE\Policies\WinAutoRepair";
        public const string StateRootKey = @"SOFTWARE\WinAutoRepair";
        public const string VolumeCachesKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches";

        public const string DefaultImeLogsDir = @"C:\ProgramData\Microsoft\IntuneManagementExtension\Logs";
        public const string MainLogFileName = "WinAutoRepair.log";
        public const string DismLogFileName = "WinAutoRepair-DISM.log";
        public const string SfcLogFileName = "WinAutoRepair-SFC.log";
        public const string SummaryJsonFileName = "WinAutoRepair-Summary.json";
        public const int MaxLogSizeMB = 5;
        public const int MaxLogArchives = 4;

        public const int SageSetNumber = 4242;
        public const string SageSetFlagName = "StateFlags4242";

        public const string EventSource = "WinAutoRepair";
        public const string EventLogName = "Application";

        public const string ExecutionMutexName = @"Global\WinAutoRepair.Execution";
        public const int ServiceControlTriggerNow = 128;
        public const int ServiceControlReloadPolicy = 129;
        public const int ServiceControlCheckUpdate = 130;

        // Self-update
        public const string DefaultGitHubRepository = "sesantanajr/Intune-WinAutoRepair";
        public const string MsiAssetName = "WinAutoRepair.msi";
        public const string ChecksumAssetName = "SHA256SUMS.txt";
        public const string UpdateManifestAssetName = "WinAutoRepair-update.json";
        public const string SelfUpdateMsiLogFileName = "WinAutoRepair-SelfUpdate-msiexec.log";
        public const long MaxUpdatePackageBytes = 100L * 1024L * 1024L;
        public const string ProductDataDir = @"%ProgramData%\WinAutoRepair";

        // Windows Installer (fixed for every version: MajorUpgrade)
        public const string MsiUpgradeCode = "7E6A94D8-4C3B-49A2-9E15-8D2B1F54C201";

        // Uninstall protection
        public const string UninstallProtectionKey = "UninstallProtection";
        public const string PasswordHashPrefix = "sha256:";

        /// <summary>
        /// Disk Cleanup (cleanmgr) handlers driven by each cleanup group. Handlers that do not exist on a
        /// given build are ignored. Per-user caches, the Recycle Bin and thumbnails are cleaned natively for
        /// every profile (cleanmgr running as SYSTEM only sees the SYSTEM profile).
        /// </summary>
        public static readonly IReadOnlyDictionary<CleanupGroup, string[]> CleanmgrHandlers = new Dictionary<CleanupGroup, string[]>
        {
            [CleanupGroup.TempFiles] = new[]
            {
                "Temporary Files", "Temporary Setup Files", "Active Setup Temp Folders", "Old ChkDsk Files",
                "Temporary Sync Files", "Downloaded Program Files"
            },
            [CleanupGroup.BrowserCaches] = new[] { "Internet Cache Files", "Offline Pages Files" },
            [CleanupGroup.WindowsUpdateFiles] = new[] { "Delivery Optimization Files", "BranchCache" },
            [CleanupGroup.ErrorReportsAndLogs] = new[]
            {
                "Windows Error Reporting Files", "System error memory dump files", "System error minidump files",
                "Setup Log Files", "Windows Upgrade Log Files", "Feedback Hub Archive log files",
                "Diagnostic Data Viewer database files"
            },
            [CleanupGroup.SystemCaches] = new[] { "D3D Shader Cache", "Windows Defender", "RetailDemo Offline Content" },
            [CleanupGroup.RecycleBin] = new string[0],
            [CleanupGroup.PreviousWindowsInstallation] = new[]
            {
                "Previous Installations", "Upgrade Discarded Files", "Windows ESD installation files"
            },
            [CleanupGroup.DriverPackages] = new[] { "Device Driver Packages" }
        };

        private static string ReadProductVersion()
        {
            try
            {
                var attr = (System.Reflection.AssemblyFileVersionAttribute)Attribute.GetCustomAttribute(
                    typeof(WarConstants).Assembly, typeof(System.Reflection.AssemblyFileVersionAttribute));
                if (attr != null && System.Version.TryParse(attr.Version, out System.Version v))
                    return $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
            }
            catch { }
            return "0.0.0";
        }

        public static readonly IReadOnlyDictionary<string, string> DismErrorHints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["0x800F081F"] = "Repair source files not found: configure 'Repair source' (WIM/ESD of the same build) or allow Windows Update.",
            ["0x800F0906"] = "Repair content could not be downloaded: check access to Windows Update or configure a local repair source.",
            ["0x800F0907"] = "Download blocked by Group Policy/WSUS: enable 'Specify settings for optional component installation and component repair' or use a local repair source.",
            ["0x800F0950"] = "Repair source unavailable for this feature/build.",
            ["0x800F0954"] = "WSUS blocked the download: allow repair content from Windows Update or use a local repair source.",
            ["0x800F082F"] = "A restart is pending (CBS_E_SOURCE_MISSING_FROM_PSF). Restart and run again.",
            ["0x800F0831"] = "A required package is missing from the store: use a repair source of the exact build.",
            ["0x80070005"] = "Access denied: the tool must run as SYSTEM or an elevated administrator.",
            ["0x80070057"] = "Invalid parameter: check the repair source format (WIM:path:index or ESD:path:index).",
            ["0x00000BC2"] = "Success, a restart is required to complete the operation (ERROR_SUCCESS_REBOOT_REQUIRED)."
        };
    }

    /// <summary>
    /// Fixed engine settings. They used to be policies in 2.x; in 3.0 they are tuned defaults so administrators only
    /// configure what matters day to day.
    /// </summary>
    public static class EngineDefaults
    {
        public const int CatchUpMaxAgeDays = 30;
        public const int BootDelayMinutes = 5;
        public const int MaxResumeAttempts = 3;
        public const int MaxCycleMinutes = 480;
        public const int DismTimeoutMinutes = 150;
        public const int SfcTimeoutMinutes = 120;
        public const int CleanmgrTimeoutMinutes = 60;
        public const int ComponentCleanupTimeoutMinutes = 120;
        public const int ComponentCleanupMinIntervalDays = 7;
        public const int MinFreeSpaceForRepairMB = 1024;
        public const int OnTimeToleranceMinutes = 20;
    }
}
