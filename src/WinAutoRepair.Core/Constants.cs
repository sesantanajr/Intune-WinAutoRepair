using System;
using System.Collections.Generic;

namespace WinAutoRepair.Core
{
    public sealed class CleanmgrCategoryDef
    {
        public string Id { get; }
        public bool DefaultEnabled { get; }
        public string[] RegistryHandlers { get; }

        public CleanmgrCategoryDef(string id, bool defaultEnabled, params string[] registryHandlers)
        {
            Id = id;
            DefaultEnabled = defaultEnabled;
            RegistryHandlers = registryHandlers;
        }
    }

    public static class WarConstants
    {
        public const string Version = "2.1.0";
        public const string ServiceName = "WinAutoRepair";
        public const string ServiceDisplayName = "WinAutoRepair Maintenance Agent";
        public const string ServiceDescription = "Executa reparo automático de integridade do Windows (DISM e SFC) e Limpeza de Disco silenciosa (cleanmgr) no contexto SYSTEM conforme políticas ADMX/ADML (Microsoft Intune e GPO).";

        public const string PolicyRootKey = @"SOFTWARE\Policies\WinAutoRepair";
        public const string StateRootKey = @"SOFTWARE\WinAutoRepair";
        public const string VolumeCachesKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches";

        public const string DefaultImeLogsDir = @"C:\ProgramData\Microsoft\IntuneManagementExtension\Logs";
        public const string MainLogFileName = "WinAutoRepair.log";
        public const string DismLogFileName = "WinAutoRepair-DISM.log";
        public const string SfcLogFileName = "WinAutoRepair-SFC.log";
        public const string SummaryJsonFileName = "WinAutoRepair-Summary.json";

        public const int SageSetNumber = 4242;
        public const string SageSetFlagName = "StateFlags4242";

        public const string EventSource = "WinAutoRepair";
        public const string EventLogName = "Application";

        public const string ExecutionMutexName = @"Global\WinAutoRepair.Execution";
        public const int ServiceControlTriggerNow = 128;
        public const int ServiceControlReloadPolicy = 129;
        public const int ServiceControlCheckUpdate = 130;

        // Autoatualização do agente (MSI)
        public const string DefaultGitHubRepository = "sesantanajr/Intune-WinAutoRepair";
        public const string MsiAssetName = "WinAutoRepair.msi";
        public const string ChecksumAssetName = "SHA256SUMS.txt";
        public const string UpdateManifestAssetName = "WinAutoRepair-update.json";
        public const string SelfUpdateMsiLogFileName = "WinAutoRepair-SelfUpdate-msiexec.log";
        public const long MaxUpdatePackageBytes = 100L * 1024L * 1024L;
        public const string ProductDataDir = @"%ProgramData%\WinAutoRepair";

        // UpgradeCode fixo do MSI para suportar MajorUpgrade transacional no Intune e GPO
        public const string MsiUpgradeCode = "7E6A94D8-4C3B-49A2-9E15-8D2B1F54C201";

        public static readonly IReadOnlyList<CleanmgrCategoryDef> CleanmgrCatalog = new List<CleanmgrCategoryDef>
        {
            new CleanmgrCategoryDef("TemporarySetupFiles", true, "Temporary Setup Files"),
            new CleanmgrCategoryDef("DownloadedProgramFiles", true, "Downloaded Program Files"),
            new CleanmgrCategoryDef("InternetCacheFiles", true, "Internet Cache Files"),
            new CleanmgrCategoryDef("WindowsErrorReporting", true,
                "Windows Error Reporting Files",
                "Windows Error Reporting Archive Files",
                "Windows Error Reporting Queue Files",
                "Windows Error Reporting System Archive Files",
                "Windows Error Reporting System Queue Files",
                "Windows Error Reporting Temp Files"),
            new CleanmgrCategoryDef("DeliveryOptimization", true, "Delivery Optimization Files"),
            new CleanmgrCategoryDef("TemporaryFiles", true, "Temporary Files"),
            new CleanmgrCategoryDef("ThumbnailCache", true, "Thumbnail Cache"),
            new CleanmgrCategoryDef("DirectXShaderCache", true, "D3D Shader Cache"),
            new CleanmgrCategoryDef("WindowsDefender", true, "Windows Defender"),
            new CleanmgrCategoryDef("SetupLogFiles", true, "Setup Log Files", "Windows Upgrade Log Files"),
            new CleanmgrCategoryDef("MemoryDumps", true, "System error memory dump files", "System error minidump files"),
            new CleanmgrCategoryDef("OldChkDskFiles", true, "Old ChkDsk Files"),
            new CleanmgrCategoryDef("RetailDemo", true, "RetailDemo Offline Content"),
            new CleanmgrCategoryDef("ActiveSetupTemp", true, "Active Setup Temp Folders"),
            new CleanmgrCategoryDef("BranchCache", true, "BranchCache"),
            new CleanmgrCategoryDef("FeedbackHub", true, "Feedback Hub Archive log files"),
            new CleanmgrCategoryDef("DiagnosticDataViewer", true, "Diagnostic Data Viewer database files"),
            new CleanmgrCategoryDef("OfflinePages", true, "Offline Pages Files"),
            new CleanmgrCategoryDef("TemporarySyncFiles", true, "Temporary Sync Files"),
            new CleanmgrCategoryDef("ContentIndexer", false, "Content Indexer Cleaner"),
            new CleanmgrCategoryDef("UpdateCleanup", true, "Update Cleanup"),
            new CleanmgrCategoryDef("RecycleBin", false, "Recycle Bin"),
            new CleanmgrCategoryDef("DeviceDriverPackages", false, "Device Driver Packages"),
            new CleanmgrCategoryDef("LanguagePacks", false, "Language Pack"),
            new CleanmgrCategoryDef("UserFileVersions", false, "User file versions"),
            new CleanmgrCategoryDef("UpgradeDiscardedFiles", false, "Upgrade Discarded Files"),
            new CleanmgrCategoryDef("WindowsESDFiles", false, "Windows ESD installation files"),
            new CleanmgrCategoryDef("PreviousInstallations", false, "Previous Installations")
        };

        public static readonly IReadOnlyDictionary<string, string> DismErrorHints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["0x800F081F"] = "Arquivos de origem não encontrados. Configure /Source na política do DISM ou libere acesso ao Windows Update.",
            ["0x800F0906"] = "Falha ao baixar arquivos de origem. Verifique conectividade com Windows Update/WSUS ou configure /Source.",
            ["0x800F0907"] = "Download bloqueado por política de grupo. Configure /Source na política do DISM.",
            ["0x800F0950"] = "Falha ao obter arquivos de reparo sob demanda.",
            ["0x800F0954"] = "Falha ao contatar WSUS/Windows Update para reparo de componentes.",
            ["0x800F082F"] = "Operação de manutenção pendente de reinicialização (CBS).",
            ["0x800F0831"] = "Pacote referenciado ausente no repositório CBS; utilize fonte WIM da mesma build.",
            ["0x80070005"] = "Acesso negado (requer execução como SYSTEM/Administrador).",
            ["0x80070057"] = "Parâmetro inválido informado ao DISM.",
            ["0x00000BC2"] = "Operação concluída com necessidade de reinicialização (3010)."
        };
    }
}
