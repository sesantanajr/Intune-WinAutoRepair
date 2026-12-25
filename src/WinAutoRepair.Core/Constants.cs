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
        public const string BootSessionKey = StateRootKey + @"\Session";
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
        public const int EventServiceCrashed = 1024;

        public const string ExecutionMutexName = @"Global\WinAutoRepair.Execution";
        public const int ServiceControlTriggerNow = 128;
        public const int ServiceControlCheckUpdate = 130;

        // Self-update
        public const string DefaultGitHubRepository = "sesantanajr/Intune-WinAutoRepair";
        public const string MsiAssetName = "WinAutoRepair.msi";
        public const string ChecksumAssetName = "SHA256SUMS.txt";
        public const string UpdateManifestAssetName = "WinAutoRepair-update.json";
        public const string SelfUpdateMsiLogFileName = "WinAutoRepair-SelfUpdate-msiexec.log";
        public const long MaxUpdatePackageBytes = 100L * 1024L * 1024L;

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

        /// <summary>The way out when DISM cannot repair the component store (Windows 11 keeps files, apps and settings).</summary>
        public const string ReinstallAdvice =
            "Reinstall this version of Windows in place: Settings > System > Recovery > Fix problems using Windows Update > Reinstall now.";

        private const string ExactBuildAdvice = "Configure 'Repair source' with an image of the exact build and run again.";

        /// <summary>What to do for the servicing errors that DISM returns.</summary>
        public static readonly IReadOnlyDictionary<string, string> DismErrorHints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["0x800F0806"] = "Servicing operations are pending (CBS_E_PENDING): restart and run again.",
            ["0x800F081F"] = "Repair source files not found: configure 'Repair source' (WIM/ESD of the same build) or allow Windows Update.",
            ["0x800F082F"] = "An exclusive servicing operation is pending (CBS_E_EXCLUSIVE_WOULD_MERGE): restart and run again.",
            ["0x800F0830"] = "The image can no longer be serviced (CBS_E_IMAGE_UNSERVICEABLE). " + ReinstallAdvice,
            ["0x800F0831"] = "A package is missing from the component store (CBS_E_STORE_CORRUPTION). " + ExactBuildAdvice,
            ["0x800F0906"] = "Repair content could not be downloaded: check access to Windows Update or configure a local repair source.",
            ["0x800F0907"] = "Download blocked by Group Policy/WSUS: enable 'Specify settings for optional component installation and component repair' or use a local repair source.",
            ["0x800F0920"] = "Servicing stopped responding (CBS_E_HANG_DETECTED), usually on a slow or busy device: run again later.",
            ["0x800F0922"] = "An installer failed during servicing (CBS_E_INSTALLERS_FAILED): check the free space of the system (EFI) partition and CBS.log.",
            ["0x800F0950"] = "Repair source unavailable for this feature/build.",
            ["0x800F0954"] = "WSUS blocked the download: allow repair content from Windows Update or use a local repair source.",
            ["0x800F0982"] = "A component of an update is missing (PSFX_E_MATCHING_COMPONENT_NOT_FOUND). " + ExactBuildAdvice,
            ["0x800F0984"] = "A file of an update is missing (PSFX_E_MATCHING_BINARY_MISSING). " + ExactBuildAdvice,
            ["0x800F0986"] = "A file of an update is damaged (PSFX_E_APPLY_FORWARD_DELTA_FAILED). " + ExactBuildAdvice,
            ["0x800F0988"] = "The files of an update do not match (PSFX_E_INVALID_DELTA_COMBINATION). " + ExactBuildAdvice,
            ["0x800F0991"] = "The content of an update is missing (PSFX_E_MISSING_PAYLOAD_FILE). " + ExactBuildAdvice,
            ["0x80070005"] = "Access denied: the tool must run as SYSTEM or an elevated administrator.",
            ["0x80070057"] = "Invalid parameter: check the repair source format (WIM:path:index or ESD:path:index).",
            ["0x80070070"] = "The system drive is full: free some space and run again.",
            ["0x80073712"] = "The component store is corrupt (ERROR_SXS_COMPONENT_STORE_CORRUPT). " + ReinstallAdvice,
            ["0x800736CC"] = "A component file does not match its hash (ERROR_SXS_FILE_HASH_MISMATCH). " + ExactBuildAdvice
        };
    }

    /// <summary>
    /// Fixed engine settings: tuned and tested defaults, so administrators only configure what matters day to day.
    /// </summary>
    public static class EngineDefaults
    {
        public const int CatchUpMaxAgeDays = 30;
        public const int BootDelayMinutes = 5;
        public const int MaxResumeAttempts = 3;
        public const int MaxCycleMinutes = 480;
        public const int DismTimeoutMinutes = 150;
        public const int SfcTimeoutMinutes = 120;
        public const int CheckDiskTimeoutMinutes = 60;
        public const int CleanmgrTimeoutMinutes = 60;
        public const int ComponentCleanupTimeoutMinutes = 120;
        public const int ComponentCleanupMinIntervalDays = 7;
        public const int MinFreeSpaceForRepairMB = 1024;
        public const int OnTimeToleranceMinutes = 20;
        public const int UserAwayMinutes = 5;
    }
}
