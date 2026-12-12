using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace WinAutoRepair.Core
{
    public enum AgentOperationMode
    {
        Full = 1,
        RepairOnly = 2,
        CleanupOnly = 3,
        AuditOnly = 4
    }

    public enum ScheduleFrequency
    {
        Daily = 1,
        Weekly = 2,
        Biweekly = 3,
        MonthlyDay = 4,
        MonthlyNthWeekday = 5,
        Interval = 6
    }

    public enum SelfUpdateMode
    {
        DownloadAndInstall = 1,
        NotifyOnly = 2
    }

    public enum SelfUpdateSourceType
    {
        GitHubReleases = 1,
        HttpsUrl = 2,
        FileShare = 3
    }

    public enum SelfUpdateChannel
    {
        Stable = 1,
        Prerelease = 2
    }

    public enum RepairExecutionOrder
    {
        CleanupDismSfc = 1,
        DismSfcCleanup = 2,
        AdaptiveSmart = 3,
        SfcDismCleanup = 4
    }

    public enum DismOperationMode
    {
        CheckHealth = 1,
        ScanHealth = 2,
        RestoreHealth = 3,
        Smart = 4
    }

    public enum SfcOperationMode
    {
        ScanNow = 1,
        VerifyOnly = 2
    }

    public enum RebootBehaviorMode
    {
        Never = 0,
        OnlyIfNoUser = 1,
        CountdownWithWarning = 2
    }

    public enum CpuPriorityMode
    {
        BelowNormal = 1,
        Idle = 2,
        Normal = 3
    }

    public sealed class PolicySchemaField
    {
        public string SubKey { get; }
        public string ValueName { get; }
        public string FieldType { get; } // Bool, Int, String
        public object DefaultValue { get; }
        public int? MinValue { get; }
        public int? MaxValue { get; }

        public PolicySchemaField(string subKey, string valueName, string fieldType, object defaultValue, int? min = null, int? max = null)
        {
            SubKey = subKey ?? string.Empty;
            ValueName = valueName;
            FieldType = fieldType;
            DefaultValue = defaultValue;
            MinValue = min;
            MaxValue = max;
        }
    }

    public sealed class AgentPolicy
    {
        public bool Enabled { get; set; }
        public AgentOperationMode OperationMode { get; set; } = AgentOperationMode.Full;
    }

    public sealed class OnDemandPolicy
    {
        public bool Enabled { get; set; }
        public string RunToken { get; set; } = string.Empty;
        public AgentOperationMode Scope { get; set; } = AgentOperationMode.Full;
        public bool BypassSafeguards { get; set; }
    }

    public sealed class SchedulePolicy
    {
        public bool Configured { get; set; }
        public ScheduleFrequency Frequency { get; set; } = ScheduleFrequency.Weekly;
        public int Hour { get; set; } = 2;
        public int Minute { get; set; } = 0;
        public bool Sunday { get; set; }
        public bool Monday { get; set; }
        public bool Tuesday { get; set; }
        public bool Wednesday { get; set; } = true;
        public bool Thursday { get; set; }
        public bool Friday { get; set; }
        public bool Saturday { get; set; }
        public int DayOfMonth { get; set; } = 15;
        public int MonthlyWeekOrdinal { get; set; } = 3; // 1..4, 5=Last
        public int RandomJitterMinutes { get; set; } = 30;
        public int IntervalHours { get; set; } = 24; // somente Frequency = Interval (6)

        public SchedulePolicy Clone()
        {
            return (SchedulePolicy)MemberwiseClone();
        }

        public IReadOnlyList<DayOfWeek> GetActiveWeekdays()
        {
            var list = new List<DayOfWeek>(7);
            if (Sunday) list.Add(DayOfWeek.Sunday);
            if (Monday) list.Add(DayOfWeek.Monday);
            if (Tuesday) list.Add(DayOfWeek.Tuesday);
            if (Wednesday) list.Add(DayOfWeek.Wednesday);
            if (Thursday) list.Add(DayOfWeek.Thursday);
            if (Friday) list.Add(DayOfWeek.Friday);
            if (Saturday) list.Add(DayOfWeek.Saturday);
            if (list.Count == 0) list.Add(DayOfWeek.Wednesday);
            return list;
        }
    }

    public sealed class MaintenanceWindowPolicy
    {
        public bool Enabled { get; set; }
        public int StartHour { get; set; } = 18;
        public int EndHour { get; set; } = 7;
        public bool ApplyToCatchUpOnly { get; set; } = true;
    }

    public sealed class ResiliencePolicy
    {
        public bool Enabled { get; set; } = true;
        public bool CatchUpIfOff { get; set; } = true;
        public int CatchUpMaxAgeDays { get; set; } = 30;
        public bool ResumeOnInterruption { get; set; } = true;
        public bool UseStepCheckpoints { get; set; } = true;
        public int BootDelayMinutes { get; set; } = 5;
        public int MaxResumeAttempts { get; set; } = 3;
    }

    public sealed class SafeguardsPolicy
    {
        public bool Configured { get; set; }
        // v2.1: sem configuração o agente NÃO exige tomada; apenas protege a bateria abaixo de 20%.
        public bool RequireAcPower { get; set; }
        public int MinBatteryPercent { get; set; } = 20; // 0 = sem mínimo
        public bool PauseOnBatterySaver { get; set; }
        public bool SkipDismOnMeteredNetwork { get; set; } = true;
        public int MinFreeSpaceGB { get; set; } = 2;
        public bool DeferRepairIfRebootPending { get; set; } = true;
        public CpuPriorityMode ProcessPriority { get; set; } = CpuPriorityMode.BelowNormal;
        public int MaxCycleMinutes { get; set; } = 240;
    }

    public sealed class RepairStrategyPolicy
    {
        public bool Configured { get; set; }
        public RepairExecutionOrder ExecutionOrder { get; set; } = RepairExecutionOrder.CleanupDismSfc;
    }

    public sealed class DismPolicy
    {
        public bool Enabled { get; set; } = true;
        public DismOperationMode Mode { get; set; } = DismOperationMode.RestoreHealth;
        public string RepairSource { get; set; } = string.Empty;
        public bool LimitAccess { get; set; }
        public int TimeoutMinutes { get; set; } = 120;
    }

    public sealed class WinSxSPolicy
    {
        public bool Enabled { get; set; }
        public bool ResetBase { get; set; }
        public int MinIntervalDays { get; set; } = 30;
        public int TimeoutMinutes { get; set; } = 90;
    }

    public sealed class SfcPolicy
    {
        public bool Enabled { get; set; } = true;
        public SfcOperationMode Mode { get; set; } = SfcOperationMode.ScanNow;
        public bool RetryAfterDism { get; set; } = true;
        public int TimeoutMinutes { get; set; } = 90;
    }

    public sealed class CleanmgrPolicy
    {
        public bool Enabled { get; set; }
        public Dictionary<string, bool> Categories { get; set; } = new Dictionary<string, bool>(StringComparer.Ordinal);
        public int TimeoutMinutes { get; set; } = 60;

        public IReadOnlyList<string> GetSelectedCategoryIds()
        {
            return WarConstants.CleanmgrCatalog
                .Where(c => Categories.TryGetValue(c.Id, out bool on) && on)
                .Select(c => c.Id)
                .ToList();
        }
    }

    public sealed class ProfileCleanupPolicy
    {
        public bool Enabled { get; set; }
        public bool RecycleBinAllUsers { get; set; }
        public int RecycleBinMinAgeDays { get; set; } = 30;
        public bool UserTempAllProfiles { get; set; } = true;
        public bool WindowsTemp { get; set; } = true;
        public int TempMinAgeDays { get; set; } = 7;
        public bool SoftwareDistributionCache { get; set; }
        public int SoftwareDistributionAgeDays { get; set; } = 30;
    }

    public sealed class LoggingPolicy
    {
        public bool Configured { get; set; }
        public int Level { get; set; } = 1; // 1=Normal, 2=Verbose
        public int MaxLogSizeMB { get; set; } = 5;
        public int MaxLogArchives { get; set; } = 4;
        public bool WriteEventLog { get; set; } = true;
        public bool ExportSfcCbsLog { get; set; } = true;
        public bool ExportDismLog { get; set; } = true;
        public bool ExportJsonSummary { get; set; } = true;
        public string CustomLogDirectory { get; set; } = string.Empty;

        public string ResolveLogDirectory()
        {
            if (!string.IsNullOrWhiteSpace(CustomLogDirectory))
                return Environment.ExpandEnvironmentVariables(CustomLogDirectory.Trim());
            return WarConstants.DefaultImeLogsDir;
        }
    }

    public sealed class RebootPolicy
    {
        public bool Configured { get; set; }
        public RebootBehaviorMode Behavior { get; set; } = RebootBehaviorMode.Never;
        public int CountdownMinutes { get; set; } = 30;
        public string CustomMessage { get; set; } = string.Empty;
    }

    public sealed class SelfUpdatePolicy
    {
        public bool Enabled { get; set; }
        public SelfUpdateMode Mode { get; set; } = SelfUpdateMode.DownloadAndInstall;
        public SelfUpdateSourceType SourceType { get; set; } = SelfUpdateSourceType.GitHubReleases;
        public string Source { get; set; } = string.Empty;
        public SelfUpdateChannel Channel { get; set; } = SelfUpdateChannel.Stable;
        public string TargetVersion { get; set; } = string.Empty;
        public string ExpectedSha256 { get; set; } = string.Empty;
        public bool RequireSignature { get; set; }
        public string SignerThumbprint { get; set; } = string.Empty;
        public string ProxyUrl { get; set; } = string.Empty;
        public bool RespectSafeguards { get; set; } = true;
        public bool DeferOnMeteredNetwork { get; set; }
        public bool CatchUpIfMissed { get; set; } = true;
        public SchedulePolicy Schedule { get; set; } = SelfUpdateDefaults.CreateSchedule();
    }

    public static class SelfUpdateDefaults
    {
        public static SchedulePolicy CreateSchedule()
        {
            return new SchedulePolicy
            {
                Frequency = ScheduleFrequency.Weekly,
                Hour = 12,
                Minute = 0,
                Wednesday = false,
                Tuesday = true,
                DayOfMonth = 1,
                MonthlyWeekOrdinal = 2,
                RandomJitterMinutes = 120,
                IntervalHours = 24
            };
        }
    }

    public sealed class EffectivePolicy
    {
        public AgentPolicy Agent { get; set; } = new AgentPolicy();
        public OnDemandPolicy OnDemand { get; set; } = new OnDemandPolicy();
        public SchedulePolicy Schedule { get; set; } = new SchedulePolicy();
        public MaintenanceWindowPolicy MaintenanceWindow { get; set; } = new MaintenanceWindowPolicy();
        public ResiliencePolicy Resilience { get; set; } = new ResiliencePolicy();
        public SafeguardsPolicy Safeguards { get; set; } = new SafeguardsPolicy();
        public RepairStrategyPolicy Repair { get; set; } = new RepairStrategyPolicy();
        public DismPolicy Dism { get; set; } = new DismPolicy();
        public WinSxSPolicy WinSxS { get; set; } = new WinSxSPolicy();
        public SfcPolicy Sfc { get; set; } = new SfcPolicy();
        public CleanmgrPolicy Cleanmgr { get; set; } = new CleanmgrPolicy();
        public ProfileCleanupPolicy ProfileCleanup { get; set; } = new ProfileCleanupPolicy();
        public LoggingPolicy Logging { get; set; } = new LoggingPolicy();
        public RebootPolicy Reboot { get; set; } = new RebootPolicy();
        public SelfUpdatePolicy SelfUpdate { get; set; } = new SelfUpdatePolicy();

        public string GetScheduleFingerprint()
        {
            return ComputeScheduleFingerprint(Schedule);
        }

        public static string ComputeScheduleFingerprint(SchedulePolicy Schedule)
        {
            string days = string.Join(",", Schedule.GetActiveWeekdays().Select(d => ((int)d).ToString(CultureInfo.InvariantCulture)));
            string raw = string.Format(
                CultureInfo.InvariantCulture,
                "{0}|{1}|{2}|{3}|{4}|{5}|{6}",
                (int)Schedule.Frequency,
                Schedule.Hour,
                Schedule.Minute,
                days,
                Schedule.DayOfMonth,
                Schedule.MonthlyWeekOrdinal,
                Schedule.RandomJitterMinutes);
            // Mantém a impressão digital idêntica à v2.0 para frequências antigas (evita perder catch-up no upgrade)
            if (Schedule.Frequency == ScheduleFrequency.Interval)
                raw += "|" + Schedule.IntervalHours.ToString(CultureInfo.InvariantCulture);
            return ComputeSha256Hex(raw);
        }

        public string GetPolicyFingerprint()
        {
            return ComputeSha256Hex(SimpleJson.Serialize(this, indented: false));
        }

        public static string ComputeSha256Hex(string text)
        {
            using (var sha = SHA256.Create())
            {
                byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? string.Empty));
                var sb = new StringBuilder(bytes.Length * 2);
                foreach (byte b in bytes)
                    sb.Append(b.ToString("X2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }
    }

    public interface IPolicyValueProvider
    {
        object GetValue(string relativeSubKey, string valueName);
    }

    public sealed class DictionaryPolicyValueProvider : IPolicyValueProvider
    {
        private readonly Dictionary<string, object> _values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        public void Set(string relativeSubKey, string valueName, object value)
        {
            string k = NormalizeKey(relativeSubKey, valueName);
            if (value == null) _values.Remove(k);
            else _values[k] = value;
        }

        public object GetValue(string relativeSubKey, string valueName)
        {
            return _values.TryGetValue(NormalizeKey(relativeSubKey, valueName), out object val) ? val : null;
        }

        private static string NormalizeKey(string sub, string name)
        {
            return (sub ?? string.Empty).Trim('\\') + "|" + name;
        }
    }

    public sealed class WindowsRegistryPolicyValueProvider : IPolicyValueProvider
    {
        public object GetValue(string relativeSubKey, string valueName)
        {
            try
            {
                string fullPath = string.IsNullOrEmpty(relativeSubKey)
                    ? WarConstants.PolicyRootKey
                    : WarConstants.PolicyRootKey + "\\" + relativeSubKey.Trim('\\');

                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey key = hklm.OpenSubKey(fullPath, writable: false))
                {
                    return key?.GetValue(valueName, null);
                }
            }
            catch
            {
                return null;
            }
        }
    }

    public static class PolicyLoader
    {
        public const string SelfUpdateScheduleKey = @"SelfUpdate\Schedule";

        public static readonly IReadOnlyList<PolicySchemaField> Schema = BuildSchema();

        private static IReadOnlyList<PolicySchemaField> BuildSchema()
        {
            var list = new List<PolicySchemaField>
            {
                // 01 - Agent & OnDemand
                new PolicySchemaField("", "Enabled", "Bool", false),
                new PolicySchemaField("", "OperationMode", "Int", 1, 1, 4),
                new PolicySchemaField("OnDemand", "Enabled", "Bool", false),
                new PolicySchemaField("OnDemand", "RunToken", "String", ""),
                new PolicySchemaField("OnDemand", "Scope", "Int", 1, 1, 4),
                new PolicySchemaField("OnDemand", "BypassSafeguards", "Bool", false),

                // 02 - Schedule & MaintenanceWindow
                new PolicySchemaField("Schedule", "Configured", "Bool", false),
                new PolicySchemaField("Schedule", "Frequency", "Int", 2, 1, 6),
                new PolicySchemaField("Schedule", "Hour", "Int", 2, 0, 23),
                new PolicySchemaField("Schedule", "Minute", "Int", 0, 0, 59),
                new PolicySchemaField("Schedule", "Sunday", "Bool", false),
                new PolicySchemaField("Schedule", "Monday", "Bool", false),
                new PolicySchemaField("Schedule", "Tuesday", "Bool", false),
                new PolicySchemaField("Schedule", "Wednesday", "Bool", true),
                new PolicySchemaField("Schedule", "Thursday", "Bool", false),
                new PolicySchemaField("Schedule", "Friday", "Bool", false),
                new PolicySchemaField("Schedule", "Saturday", "Bool", false),
                new PolicySchemaField("Schedule", "DayOfMonth", "Int", 15, 1, 31),
                new PolicySchemaField("Schedule", "MonthlyWeekOrdinal", "Int", 3, 1, 5),
                new PolicySchemaField("Schedule", "RandomJitterMinutes", "Int", 30, 0, 240),
                new PolicySchemaField("Schedule", "IntervalHours", "Int", 24, 1, 168),

                new PolicySchemaField("MaintenanceWindow", "Enabled", "Bool", false),
                new PolicySchemaField("MaintenanceWindow", "StartHour", "Int", 18, 0, 23),
                new PolicySchemaField("MaintenanceWindow", "EndHour", "Int", 7, 0, 23),
                new PolicySchemaField("MaintenanceWindow", "ApplyToCatchUpOnly", "Bool", true),

                // 03 - Resilience
                new PolicySchemaField("Resilience", "Enabled", "Bool", true),
                new PolicySchemaField("Resilience", "CatchUpIfOff", "Bool", true),
                new PolicySchemaField("Resilience", "CatchUpMaxAgeDays", "Int", 30, 0, 90),
                new PolicySchemaField("Resilience", "ResumeOnInterruption", "Bool", true),
                new PolicySchemaField("Resilience", "UseStepCheckpoints", "Bool", true),
                new PolicySchemaField("Resilience", "BootDelayMinutes", "Int", 5, 1, 120),
                new PolicySchemaField("Resilience", "MaxResumeAttempts", "Int", 3, 1, 10),

                // 04 - Safeguards
                new PolicySchemaField("Safeguards", "Configured", "Bool", false),
                new PolicySchemaField("Safeguards", "RequireAcPower", "Bool", false),
                new PolicySchemaField("Safeguards", "MinBatteryPercent", "Int", 20, 0, 100),
                new PolicySchemaField("Safeguards", "PauseOnBatterySaver", "Bool", false),
                new PolicySchemaField("Safeguards", "SkipDismOnMeteredNetwork", "Bool", true),
                new PolicySchemaField("Safeguards", "MinFreeSpaceGB", "Int", 2, 0, 200),
                new PolicySchemaField("Safeguards", "DeferRepairIfRebootPending", "Bool", true),
                new PolicySchemaField("Safeguards", "ProcessPriority", "Int", 1, 1, 3),
                new PolicySchemaField("Safeguards", "MaxCycleMinutes", "Int", 240, 30, 720),

                // 05 - Repair
                new PolicySchemaField("Repair", "Configured", "Bool", false),
                new PolicySchemaField("Repair", "ExecutionOrder", "Int", 1, 1, 4),

                new PolicySchemaField("DISM", "Enabled", "Bool", true),
                new PolicySchemaField("DISM", "Mode", "Int", 3, 1, 4),
                new PolicySchemaField("DISM", "RepairSource", "String", ""),
                new PolicySchemaField("DISM", "LimitAccess", "Bool", false),
                new PolicySchemaField("DISM", "TimeoutMinutes", "Int", 120, 10, 360),

                new PolicySchemaField("WinSxSCleanup", "Enabled", "Bool", false),
                new PolicySchemaField("WinSxSCleanup", "ResetBase", "Bool", false),
                new PolicySchemaField("WinSxSCleanup", "MinIntervalDays", "Int", 30, 0, 180),
                new PolicySchemaField("WinSxSCleanup", "TimeoutMinutes", "Int", 90, 10, 360),

                new PolicySchemaField("SFC", "Enabled", "Bool", true),
                new PolicySchemaField("SFC", "Mode", "Int", 1, 1, 2),
                new PolicySchemaField("SFC", "RetryAfterDism", "Bool", true),
                new PolicySchemaField("SFC", "TimeoutMinutes", "Int", 90, 10, 240),

                // 06 - Cleanmgr & ProfileCleanup
                new PolicySchemaField("Cleanmgr", "Enabled", "Bool", false),
                new PolicySchemaField("Cleanmgr", "TimeoutMinutes", "Int", 60, 5, 240),

                new PolicySchemaField("ProfileCleanup", "Enabled", "Bool", false),
                new PolicySchemaField("ProfileCleanup", "RecycleBinAllUsers", "Bool", false),
                new PolicySchemaField("ProfileCleanup", "RecycleBinMinAgeDays", "Int", 30, 0, 365),
                new PolicySchemaField("ProfileCleanup", "UserTempAllProfiles", "Bool", true),
                new PolicySchemaField("ProfileCleanup", "WindowsTemp", "Bool", true),
                new PolicySchemaField("ProfileCleanup", "TempMinAgeDays", "Int", 7, 1, 365),
                new PolicySchemaField("ProfileCleanup", "SoftwareDistributionCache", "Bool", false),
                new PolicySchemaField("ProfileCleanup", "SoftwareDistributionAgeDays", "Int", 30, 7, 365),

                // 07 - Logging & Reboot
                new PolicySchemaField("Logging", "Configured", "Bool", false),
                new PolicySchemaField("Logging", "Level", "Int", 1, 1, 2),
                new PolicySchemaField("Logging", "MaxLogSizeMB", "Int", 5, 1, 50),
                new PolicySchemaField("Logging", "MaxLogArchives", "Int", 4, 1, 10),
                new PolicySchemaField("Logging", "WriteEventLog", "Bool", true),
                new PolicySchemaField("Logging", "ExportSfcCbsLog", "Bool", true),
                new PolicySchemaField("Logging", "ExportDismLog", "Bool", true),
                new PolicySchemaField("Logging", "ExportJsonSummary", "Bool", true),
                new PolicySchemaField("Logging", "CustomLogDirectory", "String", ""),

                new PolicySchemaField("Reboot", "Configured", "Bool", false),
                new PolicySchemaField("Reboot", "Behavior", "Int", 0, 0, 2),
                new PolicySchemaField("Reboot", "CountdownMinutes", "Int", 30, 5, 1440),
                new PolicySchemaField("Reboot", "CustomMessage", "String", ""),

                // 08 - Agent self-update (MSI)
                new PolicySchemaField("SelfUpdate", "Enabled", "Bool", false),
                new PolicySchemaField("SelfUpdate", "Mode", "Int", 1, 1, 2),
                new PolicySchemaField("SelfUpdate", "SourceType", "Int", 1, 1, 3),
                new PolicySchemaField("SelfUpdate", "Source", "String", ""),
                new PolicySchemaField("SelfUpdate", "Channel", "Int", 1, 1, 2),
                new PolicySchemaField("SelfUpdate", "TargetVersion", "String", ""),
                new PolicySchemaField("SelfUpdate", "ExpectedSha256", "String", ""),
                new PolicySchemaField("SelfUpdate", "RequireSignature", "Bool", false),
                new PolicySchemaField("SelfUpdate", "SignerThumbprint", "String", ""),
                new PolicySchemaField("SelfUpdate", "ProxyUrl", "String", ""),
                new PolicySchemaField("SelfUpdate", "RespectSafeguards", "Bool", true),
                new PolicySchemaField("SelfUpdate", "DeferOnMeteredNetwork", "Bool", false),
                new PolicySchemaField("SelfUpdate", "CatchUpIfMissed", "Bool", true),

                new PolicySchemaField(SelfUpdateScheduleKey, "Configured", "Bool", false),
                new PolicySchemaField(SelfUpdateScheduleKey, "Frequency", "Int", 2, 1, 6),
                new PolicySchemaField(SelfUpdateScheduleKey, "Hour", "Int", 12, 0, 23),
                new PolicySchemaField(SelfUpdateScheduleKey, "Minute", "Int", 0, 0, 59),
                new PolicySchemaField(SelfUpdateScheduleKey, "Sunday", "Bool", false),
                new PolicySchemaField(SelfUpdateScheduleKey, "Monday", "Bool", false),
                new PolicySchemaField(SelfUpdateScheduleKey, "Tuesday", "Bool", true),
                new PolicySchemaField(SelfUpdateScheduleKey, "Wednesday", "Bool", false),
                new PolicySchemaField(SelfUpdateScheduleKey, "Thursday", "Bool", false),
                new PolicySchemaField(SelfUpdateScheduleKey, "Friday", "Bool", false),
                new PolicySchemaField(SelfUpdateScheduleKey, "Saturday", "Bool", false),
                new PolicySchemaField(SelfUpdateScheduleKey, "DayOfMonth", "Int", 1, 1, 31),
                new PolicySchemaField(SelfUpdateScheduleKey, "MonthlyWeekOrdinal", "Int", 2, 1, 5),
                new PolicySchemaField(SelfUpdateScheduleKey, "RandomJitterMinutes", "Int", 120, 0, 240),
                new PolicySchemaField(SelfUpdateScheduleKey, "IntervalHours", "Int", 24, 1, 168)
            };

            foreach (CleanmgrCategoryDef cat in WarConstants.CleanmgrCatalog)
            {
                list.Add(new PolicySchemaField("Cleanmgr", cat.Id, "Bool", cat.DefaultEnabled));
            }

            return list;
        }

        public static EffectivePolicy Load(IPolicyValueProvider provider = null)
        {
            provider ??= new WindowsRegistryPolicyValueProvider();
            var p = new EffectivePolicy();

            // 01 - Agent
            p.Agent.Enabled = ReadBool(provider, "", "Enabled", false);
            p.Agent.OperationMode = (AgentOperationMode)ReadInt(provider, "", "OperationMode", 1, 1, 4);

            p.OnDemand.Enabled = ReadBool(provider, "OnDemand", "Enabled", false);
            if (p.OnDemand.Enabled)
            {
                p.OnDemand.RunToken = ReadString(provider, "OnDemand", "RunToken", "");
                p.OnDemand.Scope = (AgentOperationMode)ReadInt(provider, "OnDemand", "Scope", 1, 1, 4);
                p.OnDemand.BypassSafeguards = ReadBool(provider, "OnDemand", "BypassSafeguards", false);
            }

            // 02 - Schedule (if Configured == 0 explicitly Disabled, fall back to defaults; otherwise read any set values)
            bool? schedConfigured = ReadNullableBool(provider, "Schedule", "Configured");
            p.Schedule.Configured = schedConfigured == true;
            if (schedConfigured != false)
            {
                ReadScheduleInto(provider, "Schedule", p.Schedule);
            }

            p.MaintenanceWindow.Enabled = ReadBool(provider, "MaintenanceWindow", "Enabled", false);
            if (p.MaintenanceWindow.Enabled)
            {
                p.MaintenanceWindow.StartHour = ReadInt(provider, "MaintenanceWindow", "StartHour", 18, 0, 23);
                p.MaintenanceWindow.EndHour = ReadInt(provider, "MaintenanceWindow", "EndHour", 7, 0, 23);
                p.MaintenanceWindow.ApplyToCatchUpOnly = ReadBool(provider, "MaintenanceWindow", "ApplyToCatchUpOnly", true);
            }

            // 03 - Resilience (Not Configured = true; explicitly Disabled = false!)
            bool? resEnabled = ReadNullableBool(provider, "Resilience", "Enabled");
            p.Resilience.Enabled = resEnabled ?? true;
            if (p.Resilience.Enabled)
            {
                p.Resilience.CatchUpIfOff = ReadBool(provider, "Resilience", "CatchUpIfOff", true);
                p.Resilience.CatchUpMaxAgeDays = ReadInt(provider, "Resilience", "CatchUpMaxAgeDays", 30, 0, 90);
                p.Resilience.ResumeOnInterruption = ReadBool(provider, "Resilience", "ResumeOnInterruption", true);
                p.Resilience.UseStepCheckpoints = ReadBool(provider, "Resilience", "UseStepCheckpoints", true);
                p.Resilience.BootDelayMinutes = ReadInt(provider, "Resilience", "BootDelayMinutes", 5, 1, 120);
                p.Resilience.MaxResumeAttempts = ReadInt(provider, "Resilience", "MaxResumeAttempts", 3, 1, 10);
            }
            else
            {
                p.Resilience.CatchUpIfOff = false;
                p.Resilience.ResumeOnInterruption = false;
            }

            // 04 - Safeguards
            bool? safeConfigured = ReadNullableBool(provider, "Safeguards", "Configured");
            p.Safeguards.Configured = safeConfigured == true;
            if (safeConfigured != false)
            {
                p.Safeguards.RequireAcPower = ReadBool(provider, "Safeguards", "RequireAcPower", false);
                p.Safeguards.MinBatteryPercent = ReadInt(provider, "Safeguards", "MinBatteryPercent", 20, 0, 100);
                p.Safeguards.PauseOnBatterySaver = ReadBool(provider, "Safeguards", "PauseOnBatterySaver", false);
                p.Safeguards.SkipDismOnMeteredNetwork = ReadBool(provider, "Safeguards", "SkipDismOnMeteredNetwork", true);
                p.Safeguards.MinFreeSpaceGB = ReadInt(provider, "Safeguards", "MinFreeSpaceGB", 2, 0, 200);
                p.Safeguards.DeferRepairIfRebootPending = ReadBool(provider, "Safeguards", "DeferRepairIfRebootPending", true);
                p.Safeguards.ProcessPriority = (CpuPriorityMode)ReadInt(provider, "Safeguards", "ProcessPriority", 1, 1, 3);
                p.Safeguards.MaxCycleMinutes = ReadInt(provider, "Safeguards", "MaxCycleMinutes", 240, 30, 720);
            }

            // 05 - Repair
            bool? repConfigured = ReadNullableBool(provider, "Repair", "Configured");
            p.Repair.Configured = repConfigured == true;
            if (repConfigured != false)
            {
                p.Repair.ExecutionOrder = (RepairExecutionOrder)ReadInt(provider, "Repair", "ExecutionOrder", 1, 1, 4);
            }

            p.Dism.Enabled = ReadNullableBool(provider, "DISM", "Enabled") ?? true;
            p.Dism.Mode = (DismOperationMode)ReadInt(provider, "DISM", "Mode", 3, 1, 4);
            p.Dism.RepairSource = ReadString(provider, "DISM", "RepairSource", "");
            p.Dism.LimitAccess = ReadBool(provider, "DISM", "LimitAccess", false);
            p.Dism.TimeoutMinutes = ReadInt(provider, "DISM", "TimeoutMinutes", 120, 10, 360);

            p.WinSxS.Enabled = ReadBool(provider, "WinSxSCleanup", "Enabled", false);
            p.WinSxS.ResetBase = ReadBool(provider, "WinSxSCleanup", "ResetBase", false);
            p.WinSxS.MinIntervalDays = ReadInt(provider, "WinSxSCleanup", "MinIntervalDays", 30, 0, 180);
            p.WinSxS.TimeoutMinutes = ReadInt(provider, "WinSxSCleanup", "TimeoutMinutes", 90, 10, 360);

            p.Sfc.Enabled = ReadNullableBool(provider, "SFC", "Enabled") ?? true;
            p.Sfc.Mode = (SfcOperationMode)ReadInt(provider, "SFC", "Mode", 1, 1, 2);
            p.Sfc.RetryAfterDism = ReadBool(provider, "SFC", "RetryAfterDism", true);
            p.Sfc.TimeoutMinutes = ReadInt(provider, "SFC", "TimeoutMinutes", 90, 10, 240);

            // 06 - Cleanmgr & ProfileCleanup
            p.Cleanmgr.Enabled = ReadBool(provider, "Cleanmgr", "Enabled", false);
            p.Cleanmgr.TimeoutMinutes = ReadInt(provider, "Cleanmgr", "TimeoutMinutes", 60, 5, 240);
            foreach (CleanmgrCategoryDef cat in WarConstants.CleanmgrCatalog)
            {
                p.Cleanmgr.Categories[cat.Id] = ReadBool(provider, "Cleanmgr", cat.Id, cat.DefaultEnabled);
            }

            p.ProfileCleanup.Enabled = ReadBool(provider, "ProfileCleanup", "Enabled", false);
            p.ProfileCleanup.RecycleBinAllUsers = ReadBool(provider, "ProfileCleanup", "RecycleBinAllUsers", false);
            p.ProfileCleanup.RecycleBinMinAgeDays = ReadInt(provider, "ProfileCleanup", "RecycleBinMinAgeDays", 30, 0, 365);
            p.ProfileCleanup.UserTempAllProfiles = ReadBool(provider, "ProfileCleanup", "UserTempAllProfiles", true);
            p.ProfileCleanup.WindowsTemp = ReadBool(provider, "ProfileCleanup", "WindowsTemp", true);
            p.ProfileCleanup.TempMinAgeDays = ReadInt(provider, "ProfileCleanup", "TempMinAgeDays", 7, 1, 365);
            p.ProfileCleanup.SoftwareDistributionCache = ReadBool(provider, "ProfileCleanup", "SoftwareDistributionCache", false);
            p.ProfileCleanup.SoftwareDistributionAgeDays = ReadInt(provider, "ProfileCleanup", "SoftwareDistributionAgeDays", 30, 7, 365);

            // 07 - Logging & Reboot
            bool? logConfigured = ReadNullableBool(provider, "Logging", "Configured");
            p.Logging.Configured = logConfigured == true;
            if (logConfigured != false)
            {
                p.Logging.Level = ReadInt(provider, "Logging", "Level", 1, 1, 2);
                p.Logging.MaxLogSizeMB = ReadInt(provider, "Logging", "MaxLogSizeMB", 5, 1, 50);
                p.Logging.MaxLogArchives = ReadInt(provider, "Logging", "MaxLogArchives", 4, 1, 10);
                p.Logging.WriteEventLog = ReadBool(provider, "Logging", "WriteEventLog", true);
                p.Logging.ExportSfcCbsLog = ReadBool(provider, "Logging", "ExportSfcCbsLog", true);
                p.Logging.ExportDismLog = ReadBool(provider, "Logging", "ExportDismLog", true);
                p.Logging.ExportJsonSummary = ReadBool(provider, "Logging", "ExportJsonSummary", true);
                p.Logging.CustomLogDirectory = ReadString(provider, "Logging", "CustomLogDirectory", "");
            }

            bool? rebConfigured = ReadNullableBool(provider, "Reboot", "Configured");
            p.Reboot.Configured = rebConfigured == true;
            if (rebConfigured != false)
            {
                p.Reboot.Behavior = (RebootBehaviorMode)ReadInt(provider, "Reboot", "Behavior", 0, 0, 2);
                p.Reboot.CountdownMinutes = ReadInt(provider, "Reboot", "CountdownMinutes", 30, 5, 1440);
                p.Reboot.CustomMessage = ReadString(provider, "Reboot", "CustomMessage", "");
            }

            // 08 - Agent self-update (MSI)
            p.SelfUpdate.Enabled = ReadBool(provider, "SelfUpdate", "Enabled", false);
            if (p.SelfUpdate.Enabled)
            {
                p.SelfUpdate.Mode = (SelfUpdateMode)ReadInt(provider, "SelfUpdate", "Mode", 1, 1, 2);
                p.SelfUpdate.SourceType = (SelfUpdateSourceType)ReadInt(provider, "SelfUpdate", "SourceType", 1, 1, 3);
                p.SelfUpdate.Source = ReadString(provider, "SelfUpdate", "Source", "");
                p.SelfUpdate.Channel = (SelfUpdateChannel)ReadInt(provider, "SelfUpdate", "Channel", 1, 1, 2);
                p.SelfUpdate.TargetVersion = ReadString(provider, "SelfUpdate", "TargetVersion", "");
                p.SelfUpdate.ExpectedSha256 = ReadString(provider, "SelfUpdate", "ExpectedSha256", "").Replace(" ", "").ToUpperInvariant();
                p.SelfUpdate.RequireSignature = ReadBool(provider, "SelfUpdate", "RequireSignature", false);
                p.SelfUpdate.SignerThumbprint = ReadString(provider, "SelfUpdate", "SignerThumbprint", "").Replace(" ", "").ToUpperInvariant();
                p.SelfUpdate.ProxyUrl = ReadString(provider, "SelfUpdate", "ProxyUrl", "");
                p.SelfUpdate.RespectSafeguards = ReadBool(provider, "SelfUpdate", "RespectSafeguards", true);
                p.SelfUpdate.DeferOnMeteredNetwork = ReadBool(provider, "SelfUpdate", "DeferOnMeteredNetwork", false);
                p.SelfUpdate.CatchUpIfMissed = ReadBool(provider, "SelfUpdate", "CatchUpIfMissed", true);

                // Agenda própria da autoatualização; Desabilitada ou Não configurada = padrão (Terça 12:00, dispersão 120 min)
                if (ReadNullableBool(provider, SelfUpdateScheduleKey, "Configured") == true)
                    ReadScheduleInto(provider, SelfUpdateScheduleKey, p.SelfUpdate.Schedule);
            }

            return p;
        }

        /// <summary>
        /// Lê um bloco de agendamento (mesma estrutura de valores para manutenção e autoatualização),
        /// usando os valores atuais de <paramref name="target"/> como padrão de cada campo ausente.
        /// </summary>
        public static void ReadScheduleInto(IPolicyValueProvider provider, string subKey, SchedulePolicy target)
        {
            target.Frequency = (ScheduleFrequency)ReadInt(provider, subKey, "Frequency", (int)target.Frequency, 1, 6);
            target.Hour = ReadInt(provider, subKey, "Hour", target.Hour, 0, 23);
            target.Minute = ReadInt(provider, subKey, "Minute", target.Minute, 0, 59);
            target.Sunday = ReadBool(provider, subKey, "Sunday", target.Sunday);
            target.Monday = ReadBool(provider, subKey, "Monday", target.Monday);
            target.Tuesday = ReadBool(provider, subKey, "Tuesday", target.Tuesday);
            target.Wednesday = ReadBool(provider, subKey, "Wednesday", target.Wednesday);
            target.Thursday = ReadBool(provider, subKey, "Thursday", target.Thursday);
            target.Friday = ReadBool(provider, subKey, "Friday", target.Friday);
            target.Saturday = ReadBool(provider, subKey, "Saturday", target.Saturday);
            target.DayOfMonth = ReadInt(provider, subKey, "DayOfMonth", target.DayOfMonth, 1, 31);
            target.MonthlyWeekOrdinal = ReadInt(provider, subKey, "MonthlyWeekOrdinal", target.MonthlyWeekOrdinal, 1, 5);
            target.RandomJitterMinutes = ReadInt(provider, subKey, "RandomJitterMinutes", target.RandomJitterMinutes, 0, 240);
            target.IntervalHours = ReadInt(provider, subKey, "IntervalHours", target.IntervalHours, 1, 168);
        }

        public static bool? ReadNullableBool(IPolicyValueProvider provider, string subKey, string name)
        {
            object raw = provider.GetValue(subKey, name);
            if (raw == null) return null;
            if (raw is bool b) return b;
            if (long.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out long n))
                return n != 0;
            return null;
        }

        public static bool ReadBool(IPolicyValueProvider provider, string subKey, string name, bool defaultValue)
        {
            return ReadNullableBool(provider, subKey, name) ?? defaultValue;
        }

        public static int ReadInt(IPolicyValueProvider provider, string subKey, string name, int defaultValue, int min, int max)
        {
            object raw = provider.GetValue(subKey, name);
            if (raw == null) return defaultValue;
            if (!long.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out long n))
                return defaultValue;
            if (n < min) return min;
            if (n > max) return max;
            return (int)n;
        }

        public static string ReadString(IPolicyValueProvider provider, string subKey, string name, string defaultValue)
        {
            object raw = provider.GetValue(subKey, name);
            if (raw == null) return defaultValue;
            return (Convert.ToString(raw, CultureInfo.InvariantCulture) ?? string.Empty).Trim();
        }
    }
}
