using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security;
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

    public enum SelfUpdateSourceType
    {
        GitHubReleases = 1,
        HttpsUrl = 2,
        FileShare = 3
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

    // ---------------------------------------------------------------------------------------------------------
    // Enable automatic maintenance
    // ---------------------------------------------------------------------------------------------------------
    public sealed class AgentPolicy
    {
        public bool Enabled { get; set; }
        public AgentOperationMode OperationMode { get; set; } = AgentOperationMode.Full;
        public bool VerboseLogging { get; set; }
    }

    // Run maintenance now
    public sealed class OnDemandPolicy
    {
        public bool Enabled { get; set; }
        public string RunToken { get; set; } = string.Empty;
        public AgentOperationMode Scope { get; set; } = AgentOperationMode.Full;
        public bool BypassSafeguards { get; set; }
    }

    // Maintenance schedule (self-update has one of its own)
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
        public int MonthlyWeekOrdinal { get; set; } = 3; // 1..4, 5 = last
        public int RandomJitterMinutes { get; set; } = 30;
        public int IntervalHours { get; set; } = 24;    // Frequency = Interval only
        public bool CatchUpIfMissed { get; set; } = true;
        /// <summary>Day used when a weekly or monthly schedule has no day checked (not a policy value).</summary>
        public DayOfWeek FallbackWeekday { get; set; } = DayOfWeek.Wednesday;

        /// <summary>
        /// The random delay actually applied. With "Every N hours" it is capped at half the interval, so each occurrence
        /// still starts before the next one begins.
        /// </summary>
        public int EffectiveJitterMinutes =>
            Frequency == ScheduleFrequency.Interval
                ? Math.Min(RandomJitterMinutes, Math.Max(1, Math.Min(168, IntervalHours)) * 30)
                : RandomJitterMinutes;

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
            if (list.Count == 0) list.Add(FallbackWeekday);
            return list;
        }
    }

    // Power and network conditions
    public sealed class SafeguardsPolicy
    {
        public bool Configured { get; set; }
        public bool RequireAcPower { get; set; }
        public int MinBatteryPercent { get; set; } = 20; // 0 = no minimum
        public bool PauseOnBatterySaver { get; set; }
        public bool SkipDismOnMeteredNetwork { get; set; } = true;
        public bool KeepAwake { get; set; } = true;
    }

    // Wait until nobody is using the device
    public sealed class UserActivityPolicy
    {
        public bool Enabled { get; set; }
        public int MaxWaitHours { get; set; } = 24; // 0 = no limit
    }

    // System repair (DISM and SFC)
    public sealed class RepairPolicy
    {
        public bool Configured { get; set; }
        public string RepairSource { get; set; } = string.Empty;
        public bool LimitAccess { get; set; }
        public bool CheckFileSystem { get; set; }
    }

    // Disk cleanup
    public sealed class CleanupPolicy
    {
        public bool Configured { get; set; }
        public bool TempFiles { get; set; } = true;
        public bool BrowserCaches { get; set; } = true;
        public bool WindowsUpdateFiles { get; set; } = true;
        public bool ErrorReportsAndLogs { get; set; } = true;
        public bool SystemCaches { get; set; } = true;
        public bool RecycleBin { get; set; } = true;
        public int RecycleBinMinAgeDays { get; set; } = 30;
        public bool PreviousWindowsInstallation { get; set; }
        public bool DriverPackages { get; set; }
        public bool ResetBase { get; set; }
        public int MinFileAgeDays { get; set; } = 2;
        /// <summary>Full local paths that cleanup never touches, separated by ';'. See <see cref="PathExclusions"/>.</summary>
        public string ExcludedPaths { get; set; } = string.Empty;

        public bool IsEnabled(CleanupGroup group)
        {
            switch (group)
            {
                case CleanupGroup.TempFiles: return TempFiles;
                case CleanupGroup.BrowserCaches: return BrowserCaches;
                case CleanupGroup.WindowsUpdateFiles: return WindowsUpdateFiles;
                case CleanupGroup.ErrorReportsAndLogs: return ErrorReportsAndLogs;
                case CleanupGroup.SystemCaches: return SystemCaches;
                case CleanupGroup.RecycleBin: return RecycleBin;
                case CleanupGroup.PreviousWindowsInstallation: return PreviousWindowsInstallation;
                case CleanupGroup.DriverPackages: return DriverPackages;
                default: return false;
            }
        }

        public IReadOnlyList<CleanupGroup> EnabledGroups()
        {
            return Enum.GetValues(typeof(CleanupGroup)).Cast<CleanupGroup>().Where(IsEnabled).ToList();
        }
    }

    // Clean up when disk space is low
    public sealed class LowDiskSpacePolicy
    {
        public bool Enabled { get; set; }
        public int FreeSpaceThresholdGB { get; set; } = 10;
        public int MinIntervalHours { get; set; } = 24;

        internal bool IsBelowThreshold(long freeBytes) => freeBytes < FreeSpaceThresholdGB * 1024L * 1024L * 1024L;
    }

    // Agent self-update
    public sealed class SelfUpdatePolicy
    {
        public bool Enabled { get; set; }
        /// <summary>Blank = official GitHub repository; owner/repo or github.com URL; https:// URL (.msi or .json); UNC or local folder.</summary>
        public string Source { get; set; } = string.Empty;
        public string TargetVersion { get; set; } = string.Empty;
        public string SignerThumbprint { get; set; } = string.Empty;
        /// <summary>The policy sets a thumbprint that cannot be one: no update is accepted until it is corrected.</summary>
        public bool SignerThumbprintInvalid { get; set; }
        public SchedulePolicy Schedule { get; set; } = SelfUpdateDefaults.CreateSchedule();

        /// <summary>
        /// Reads the thumbprint as Windows shows it: 40 hexadecimal digits, with or without spaces, colons and the invisible
        /// mark that the certificate dialog puts in front. Any other text blocks the updates: whoever sets this value wants
        /// the signer checked.
        /// </summary>
        public void SetSignerThumbprint(string text)
        {
            string value = new string((text ?? string.Empty).Where(c => !char.IsWhiteSpace(c) && c != ':' && c != '\u200e' && c != '\u200f' && c != '\ufeff').ToArray());
            SignerThumbprintInvalid = value.Length > 0 && !(value.Length == 40 && value.All(Uri.IsHexDigit));
            SignerThumbprint = SignerThumbprintInvalid ? string.Empty : value.ToUpperInvariant();
        }

        // Derived / fixed behavior (not policy settings).
        public SelfUpdateSourceType SourceType => SelfUpdateDefaults.DetectSourceType(Source);
        /// <summary>False for a text that names no source at all. It never stands for the official repository: only an empty one does.</summary>
        public bool SourceIsValid => UpdateFeedResolver.IsValidSource(this);
        public bool RequireSignature => SignerThumbprintInvalid || !string.IsNullOrEmpty(SignerThumbprint);
        public bool CatchUpIfMissed => Schedule.CatchUpIfMissed;
    }

    public static class SelfUpdateDefaults
    {
        public static SchedulePolicy CreateSchedule()
        {
            return new SchedulePolicy
            {
                Configured = true,
                Frequency = ScheduleFrequency.Weekly,
                Hour = 12,
                Minute = 0,
                Wednesday = false,
                Tuesday = true,
                FallbackWeekday = DayOfWeek.Tuesday,
                DayOfMonth = 1,
                MonthlyWeekOrdinal = 2,
                RandomJitterMinutes = 120,
                IntervalHours = 24,
                CatchUpIfMissed = true
            };
        }

        public static SelfUpdateSourceType DetectSourceType(string source)
        {
            string s = (source ?? string.Empty).Trim();
            if (s.Length == 0) return SelfUpdateSourceType.GitHubReleases;
            if (s.StartsWith(@"\\", StringComparison.Ordinal) || (s.Length >= 3 && char.IsLetter(s[0]) && s[1] == ':' && (s[2] == '\\' || s[2] == '/')))
                return SelfUpdateSourceType.FileShare;
            if (s.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase) &&
                !s.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) &&
                !s.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                return SelfUpdateSourceType.GitHubReleases;
            if (s.IndexOf("://", StringComparison.Ordinal) >= 0)
                return SelfUpdateSourceType.HttpsUrl;
            return SelfUpdateSourceType.GitHubReleases; // owner/repo
        }
    }

    // Uninstall protection
    public sealed class UninstallProtectionPolicy
    {
        private string _secret = string.Empty;

        public bool Enabled { get; set; }
        /// <summary>False when the caller may not read this policy. Its values are then unknown, not off.</summary>
        public bool Readable { get; set; } = true;
        public bool PasswordConfigured => _secret.Length > 0;
        public bool PasswordIsHash => _secret.StartsWith(WarConstants.PasswordHashPrefix, StringComparison.OrdinalIgnoreCase);
        /// <summary>"sha256:" without a SHA-256 hash behind it: the protection stays on and no password opens it.</summary>
        public bool PasswordHashInvalid => IsActive && PasswordIsHash && !ChecksumFile.IsValidSha256(PasswordHash);
        /// <summary>True when uninstalling requires a password (policy enabled with a non-empty password).</summary>
        public bool IsActive => Enabled && PasswordConfigured;

        /// <summary>Stores the policy value. Never exposed as a property so it is not serialized or printed.</summary>
        public void SetSecret(string value)
        {
            _secret = (value ?? string.Empty).Trim();
        }

        /// <summary>Constant-time check of a supplied password against the policy (plain text or "sha256:&lt;hex&gt;").</summary>
        public bool Verify(string supplied)
        {
            if (!IsActive) return true;
            if (string.IsNullOrEmpty(supplied)) return false;

            if (PasswordIsHash)
            {
                string actualHex = EffectivePolicy.ComputeSha256Hex(supplied);
                return FixedTimeEquals(actualHex.ToUpperInvariant(), PasswordHash.ToUpperInvariant());
            }
            return FixedTimeEquals(supplied, _secret);
        }

        private string PasswordHash => _secret.Substring(WarConstants.PasswordHashPrefix.Length).Trim();

        private static bool FixedTimeEquals(string a, string b)
        {
            byte[] x = Encoding.UTF8.GetBytes(a ?? string.Empty);
            byte[] y = Encoding.UTF8.GetBytes(b ?? string.Empty);
            int diff = x.Length ^ y.Length;
            int n = Math.Max(x.Length, y.Length);
            for (int i = 0; i < n; i++)
            {
                byte bx = i < x.Length ? x[i] : (byte)0;
                byte by = i < y.Length ? y[i] : (byte)0;
                diff |= bx ^ by;
            }
            return diff == 0;
        }
    }

    public sealed class EffectivePolicy
    {
        /// <summary>Settings that do not do what they seem to. Written to the log when the policy applies and shown by 'policy'.</summary>
        public IReadOnlyList<string> Warnings => PolicyWarnings.Find(this);

        public AgentPolicy Agent { get; set; } = new AgentPolicy();
        public SchedulePolicy Schedule { get; set; } = new SchedulePolicy();
        public OnDemandPolicy OnDemand { get; set; } = new OnDemandPolicy();
        public SafeguardsPolicy Safeguards { get; set; } = new SafeguardsPolicy();
        public UserActivityPolicy UserActivity { get; set; } = new UserActivityPolicy();
        public RepairPolicy Repair { get; set; } = new RepairPolicy();
        public CleanupPolicy Cleanup { get; set; } = new CleanupPolicy();
        public LowDiskSpacePolicy LowDiskSpace { get; set; } = new LowDiskSpacePolicy();
        public SelfUpdatePolicy SelfUpdate { get; set; } = new SelfUpdatePolicy();
        public UninstallProtectionPolicy UninstallProtection { get; set; } = new UninstallProtectionPolicy();

        public string GetScheduleFingerprint()
        {
            return ComputeScheduleFingerprint(Schedule);
        }

        /// <summary>
        /// Hash of the fields that define the occurrence grid. CatchUpIfMissed is not part of it. The layout must stay stable across
        /// releases, otherwise an upgrade would re-baseline every existing schedule.
        /// </summary>
        public static string ComputeScheduleFingerprint(SchedulePolicy schedule)
        {
            string days = string.Join(",", schedule.GetActiveWeekdays().Select(d => ((int)d).ToString(CultureInfo.InvariantCulture)));
            string raw = string.Format(
                CultureInfo.InvariantCulture,
                "{0}|{1}|{2}|{3}|{4}|{5}|{6}",
                (int)schedule.Frequency,
                schedule.Hour,
                schedule.Minute,
                days,
                schedule.DayOfMonth,
                schedule.MonthlyWeekOrdinal,
                schedule.RandomJitterMinutes);
            if (schedule.Frequency == ScheduleFrequency.Interval)
                raw += "|" + schedule.IntervalHours.ToString(CultureInfo.InvariantCulture);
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

        /// <summary>True when the caller may not read the key, so its values are unknown rather than not configured.</summary>
        bool IsDenied(string relativeSubKey);
    }

    public sealed class DictionaryPolicyValueProvider : IPolicyValueProvider
    {
        private readonly Dictionary<string, object> _values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _denied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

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

        public void Deny(string relativeSubKey) => _denied.Add(relativeSubKey);

        public bool IsDenied(string relativeSubKey) => _denied.Contains(relativeSubKey);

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

        public bool IsDenied(string relativeSubKey)
        {
            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (hklm.OpenSubKey(WarConstants.PolicyRootKey + "\\" + relativeSubKey, writable: false))
                    return false;
            }
            catch (Exception ex)
            {
                return ex is SecurityException || ex is UnauthorizedAccessException;
            }
        }
    }

    public static class PolicyLoader
    {
        /// <summary>
        /// Single source of truth for every registry value the ADMX can write. Unit tests compare it with
        /// ADMX/WinAutoRepair.admx and ADMX/en-US/WinAutoRepair.adml (names, keys, types, ranges and defaults).
        /// </summary>
        public static readonly IReadOnlyList<PolicySchemaField> Schema = BuildSchema();

        private static void AddSchedule(List<PolicySchemaField> list, string key, SchedulePolicy d)
        {
            list.Add(new PolicySchemaField(key, "Frequency", "Int", (int)d.Frequency, 1, 6));
            list.Add(new PolicySchemaField(key, "Hour", "Int", d.Hour, 0, 23));
            list.Add(new PolicySchemaField(key, "Minute", "Int", d.Minute, 0, 59));
            list.Add(new PolicySchemaField(key, "Sunday", "Bool", d.Sunday));
            list.Add(new PolicySchemaField(key, "Monday", "Bool", d.Monday));
            list.Add(new PolicySchemaField(key, "Tuesday", "Bool", d.Tuesday));
            list.Add(new PolicySchemaField(key, "Wednesday", "Bool", d.Wednesday));
            list.Add(new PolicySchemaField(key, "Thursday", "Bool", d.Thursday));
            list.Add(new PolicySchemaField(key, "Friday", "Bool", d.Friday));
            list.Add(new PolicySchemaField(key, "Saturday", "Bool", d.Saturday));
            list.Add(new PolicySchemaField(key, "DayOfMonth", "Int", d.DayOfMonth, 1, 31));
            list.Add(new PolicySchemaField(key, "MonthlyWeekOrdinal", "Int", d.MonthlyWeekOrdinal, 1, 5));
            list.Add(new PolicySchemaField(key, "IntervalHours", "Int", d.IntervalHours, 1, 168));
            list.Add(new PolicySchemaField(key, "RandomJitterMinutes", "Int", d.RandomJitterMinutes, 0, 240));
            list.Add(new PolicySchemaField(key, "CatchUpIfMissed", "Bool", d.CatchUpIfMissed));
        }

        private static IReadOnlyList<PolicySchemaField> BuildSchema()
        {
            var list = new List<PolicySchemaField>
            {
                // Enable automatic maintenance
                new PolicySchemaField("", "Enabled", "Bool", false),
                new PolicySchemaField("", "OperationMode", "Int", 1, 1, 4),
                new PolicySchemaField("", "VerboseLogging", "Bool", false),

                // Maintenance schedule
                new PolicySchemaField("Schedule", "Configured", "Bool", false),
            };
            AddSchedule(list, "Schedule", new SchedulePolicy());

            list.AddRange(new[]
            {
                // Run maintenance now
                new PolicySchemaField("OnDemand", "Enabled", "Bool", false),
                new PolicySchemaField("OnDemand", "RunToken", "String", ""),
                new PolicySchemaField("OnDemand", "Scope", "Int", 1, 1, 4),
                new PolicySchemaField("OnDemand", "BypassSafeguards", "Bool", false),

                // Power and network conditions
                new PolicySchemaField("Safeguards", "Configured", "Bool", false),
                new PolicySchemaField("Safeguards", "RequireAcPower", "Bool", false),
                new PolicySchemaField("Safeguards", "MinBatteryPercent", "Int", 20, 0, 100),
                new PolicySchemaField("Safeguards", "PauseOnBatterySaver", "Bool", false),
                new PolicySchemaField("Safeguards", "SkipDismOnMeteredNetwork", "Bool", true),
                new PolicySchemaField("Safeguards", "KeepAwake", "Bool", true),

                // Wait until nobody is using the device
                new PolicySchemaField("UserActivity", "Enabled", "Bool", false),
                new PolicySchemaField("UserActivity", "MaxWaitHours", "Int", 24, 0, 168),

                // System repair
                new PolicySchemaField("Repair", "Configured", "Bool", false),
                new PolicySchemaField("Repair", "RepairSource", "String", ""),
                new PolicySchemaField("Repair", "LimitAccess", "Bool", false),
                new PolicySchemaField("Repair", "CheckFileSystem", "Bool", false),

                // Disk cleanup
                new PolicySchemaField("Cleanup", "Configured", "Bool", false),
                new PolicySchemaField("Cleanup", "TempFiles", "Bool", true),
                new PolicySchemaField("Cleanup", "BrowserCaches", "Bool", true),
                new PolicySchemaField("Cleanup", "WindowsUpdateFiles", "Bool", true),
                new PolicySchemaField("Cleanup", "ErrorReportsAndLogs", "Bool", true),
                new PolicySchemaField("Cleanup", "SystemCaches", "Bool", true),
                new PolicySchemaField("Cleanup", "RecycleBin", "Bool", true),
                new PolicySchemaField("Cleanup", "RecycleBinMinAgeDays", "Int", 30, 0, 365),
                new PolicySchemaField("Cleanup", "PreviousWindowsInstallation", "Bool", false),
                new PolicySchemaField("Cleanup", "DriverPackages", "Bool", false),
                new PolicySchemaField("Cleanup", "ResetBase", "Bool", false),
                new PolicySchemaField("Cleanup", "MinFileAgeDays", "Int", 2, 0, 30),
                new PolicySchemaField("Cleanup", "ExcludedPaths", "String", ""),

                // Clean up when disk space is low
                new PolicySchemaField("LowDiskSpace", "Enabled", "Bool", false),
                new PolicySchemaField("LowDiskSpace", "FreeSpaceThresholdGB", "Int", 10, 1, 500),
                new PolicySchemaField("LowDiskSpace", "MinIntervalHours", "Int", 24, 1, 720),

                // Agent self-update
                new PolicySchemaField("SelfUpdate", "Enabled", "Bool", false),
                new PolicySchemaField("SelfUpdate", "Source", "String", ""),
                new PolicySchemaField("SelfUpdate", "TargetVersion", "String", ""),
                new PolicySchemaField("SelfUpdate", "SignerThumbprint", "String", ""),
            });
            AddSchedule(list, "SelfUpdate", SelfUpdateDefaults.CreateSchedule());

            list.AddRange(new[]
            {
                // Uninstall protection
                new PolicySchemaField(WarConstants.UninstallProtectionKey, "Enabled", "Bool", false),
                new PolicySchemaField(WarConstants.UninstallProtectionKey, "Password", "String", ""),
            });
            return list;
        }

        public static EffectivePolicy Load(IPolicyValueProvider provider = null)
        {
            provider = provider ?? new WindowsRegistryPolicyValueProvider();
            var p = new EffectivePolicy();

            // Automatic maintenance
            p.Agent.Enabled = ReadBool(provider, "", "Enabled", false);
            p.Agent.OperationMode = (AgentOperationMode)ReadInt(provider, "", "OperationMode", 1, 1, 4);
            p.Agent.VerboseLogging = ReadBool(provider, "", "VerboseLogging", false);

            // Schedule (Not configured / Disabled = defaults)
            if (ReadNullableBool(provider, "Schedule", "Configured") == true)
            {
                p.Schedule.Configured = true;
                ReadScheduleInto(provider, "Schedule", p.Schedule);
            }

            // Run maintenance now
            p.OnDemand.Enabled = ReadBool(provider, "OnDemand", "Enabled", false);
            if (p.OnDemand.Enabled)
            {
                p.OnDemand.RunToken = ReadString(provider, "OnDemand", "RunToken", "");
                p.OnDemand.Scope = (AgentOperationMode)ReadInt(provider, "OnDemand", "Scope", 1, 1, 4);
                p.OnDemand.BypassSafeguards = ReadBool(provider, "OnDemand", "BypassSafeguards", false);
            }

            // Power and network conditions
            if (ReadNullableBool(provider, "Safeguards", "Configured") == true)
            {
                p.Safeguards.Configured = true;
                p.Safeguards.RequireAcPower = ReadBool(provider, "Safeguards", "RequireAcPower", false);
                p.Safeguards.MinBatteryPercent = ReadInt(provider, "Safeguards", "MinBatteryPercent", 20, 0, 100);
                p.Safeguards.PauseOnBatterySaver = ReadBool(provider, "Safeguards", "PauseOnBatterySaver", false);
                p.Safeguards.SkipDismOnMeteredNetwork = ReadBool(provider, "Safeguards", "SkipDismOnMeteredNetwork", true);
                p.Safeguards.KeepAwake = ReadBool(provider, "Safeguards", "KeepAwake", true);
            }

            // Wait until nobody is using the device
            p.UserActivity.Enabled = ReadBool(provider, "UserActivity", "Enabled", false);
            if (p.UserActivity.Enabled)
                p.UserActivity.MaxWaitHours = ReadInt(provider, "UserActivity", "MaxWaitHours", 24, 0, 168);

            // System repair
            if (ReadNullableBool(provider, "Repair", "Configured") == true)
            {
                p.Repair.Configured = true;
                p.Repair.RepairSource = ReadString(provider, "Repair", "RepairSource", "");
                p.Repair.LimitAccess = ReadBool(provider, "Repair", "LimitAccess", false);
                p.Repair.CheckFileSystem = ReadBool(provider, "Repair", "CheckFileSystem", false);
            }

            // Disk cleanup
            if (ReadNullableBool(provider, "Cleanup", "Configured") == true)
            {
                CleanupPolicy c = p.Cleanup;
                c.Configured = true;
                c.TempFiles = ReadBool(provider, "Cleanup", "TempFiles", true);
                c.BrowserCaches = ReadBool(provider, "Cleanup", "BrowserCaches", true);
                c.WindowsUpdateFiles = ReadBool(provider, "Cleanup", "WindowsUpdateFiles", true);
                c.ErrorReportsAndLogs = ReadBool(provider, "Cleanup", "ErrorReportsAndLogs", true);
                c.SystemCaches = ReadBool(provider, "Cleanup", "SystemCaches", true);
                c.RecycleBin = ReadBool(provider, "Cleanup", "RecycleBin", true);
                c.RecycleBinMinAgeDays = ReadInt(provider, "Cleanup", "RecycleBinMinAgeDays", 30, 0, 365);
                c.PreviousWindowsInstallation = ReadBool(provider, "Cleanup", "PreviousWindowsInstallation", false);
                c.DriverPackages = ReadBool(provider, "Cleanup", "DriverPackages", false);
                c.ResetBase = ReadBool(provider, "Cleanup", "ResetBase", false);
                c.MinFileAgeDays = ReadInt(provider, "Cleanup", "MinFileAgeDays", 2, 0, 30);
                c.ExcludedPaths = ReadString(provider, "Cleanup", "ExcludedPaths", "");
            }

            // Clean up when disk space is low
            p.LowDiskSpace.Enabled = ReadBool(provider, "LowDiskSpace", "Enabled", false);
            if (p.LowDiskSpace.Enabled)
            {
                p.LowDiskSpace.FreeSpaceThresholdGB = ReadInt(provider, "LowDiskSpace", "FreeSpaceThresholdGB", 10, 1, 500);
                p.LowDiskSpace.MinIntervalHours = ReadInt(provider, "LowDiskSpace", "MinIntervalHours", 24, 1, 720);
            }

            // Agent self-update
            p.SelfUpdate.Enabled = ReadBool(provider, "SelfUpdate", "Enabled", false);
            if (p.SelfUpdate.Enabled)
            {
                p.SelfUpdate.Source = ReadString(provider, "SelfUpdate", "Source", "");
                p.SelfUpdate.TargetVersion = ReadString(provider, "SelfUpdate", "TargetVersion", "").TrimStart('v', 'V');
                p.SelfUpdate.SetSignerThumbprint(ReadString(provider, "SelfUpdate", "SignerThumbprint", ""));
                ReadScheduleInto(provider, "SelfUpdate", p.SelfUpdate.Schedule);
            }

            // Uninstall protection
            p.UninstallProtection.Readable = !provider.IsDenied(WarConstants.UninstallProtectionKey);
            p.UninstallProtection.Enabled = ReadBool(provider, WarConstants.UninstallProtectionKey, "Enabled", false);
            if (p.UninstallProtection.Enabled)
                p.UninstallProtection.SetSecret(ReadString(provider, WarConstants.UninstallProtectionKey, "Password", ""));

            return p;
        }

        /// <summary>Reads a schedule block, keeping the current values of <paramref name="target"/> as defaults.</summary>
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
            target.CatchUpIfMissed = ReadBool(provider, subKey, "CatchUpIfMissed", target.CatchUpIfMissed);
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
