using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Win32;

namespace WinAutoRepair.Core
{
    public interface IStateStore
    {
        string GetString(string name, string defaultValue = "");
        int GetInt(string name, int defaultValue = 0);
        long GetLong(string name, long defaultValue = 0);
        DateTime? GetUtcDate(string name);

        void SetString(string name, string value);
        void SetInt(string name, int value);
        void SetLong(string name, long value);
        void SetUtcDate(string name, DateTime? utcDate);
        void DeleteValue(string name);
    }

    public static class StateStoreExtensions
    {
        /// <summary>
        /// Advances LastCoveredOccurrenceUtc monotonically (never moves backward in time).
        /// </summary>
        public static void AdvanceCoveredOccurrence(this IStateStore store, DateTime? occurrenceUtc)
        {
            if (!occurrenceUtc.HasValue) return;
            DateTime target = occurrenceUtc.Value.ToUniversalTime();
            DateTime? prev = store.GetUtcDate("LastCoveredOccurrenceUtc");
            if (!prev.HasValue || target > prev.Value)
            {
                store.SetUtcDate("LastCoveredOccurrenceUtc", target);
            }
        }

        public static HashSet<string> GetCompletedSteps(this IStateStore store)
        {
            string raw = store.GetString("CompletedSteps", "");
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(raw)) return set;
            foreach (string part in raw.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string trimmed = part.Trim();
                if (trimmed.Length > 0) set.Add(trimmed);
            }
            return set;
        }

        public static void AddCompletedStep(this IStateStore store, string stepId)
        {
            if (string.IsNullOrWhiteSpace(stepId)) return;
            HashSet<string> set = store.GetCompletedSteps();
            set.Add(stepId.Trim());
            store.SetString("CompletedSteps", string.Join(",", set.OrderBy(s => s, StringComparer.OrdinalIgnoreCase)));
        }

        public static void ClearActiveCheckpoint(this IStateStore store)
        {
            store.DeleteValue("CompletedSteps");
            store.DeleteValue("CurrentStep");
            store.DeleteValue("ActiveOccurrenceUtc");
            store.DeleteValue("ActiveBootId");
            store.DeleteValue("ActiveBypassSafeguards");
        }
    }

    public sealed class InMemoryStateStore : IStateStore
    {
        private readonly Dictionary<string, object> _map = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        private readonly object _lock = new object();

        public string GetString(string name, string defaultValue = "")
        {
            lock (_lock)
            {
                return _map.TryGetValue(name, out object v) && v != null
                    ? Convert.ToString(v, CultureInfo.InvariantCulture) ?? defaultValue
                    : defaultValue;
            }
        }

        public int GetInt(string name, int defaultValue = 0)
        {
            lock (_lock)
            {
                if (!_map.TryGetValue(name, out object v) || v == null) return defaultValue;
                return int.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)
                    ? n
                    : defaultValue;
            }
        }

        public long GetLong(string name, long defaultValue = 0)
        {
            lock (_lock)
            {
                if (!_map.TryGetValue(name, out object v) || v == null) return defaultValue;
                return long.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out long n)
                    ? n
                    : defaultValue;
            }
        }

        public DateTime? GetUtcDate(string name)
        {
            return FormatUtils.ParseIsoUtc(GetString(name, ""));
        }

        public void SetString(string name, string value)
        {
            lock (_lock)
            {
                if (value == null) _map.Remove(name);
                else _map[name] = value;
            }
        }

        public void SetInt(string name, int value)
        {
            lock (_lock) { _map[name] = value; }
        }

        public void SetLong(string name, long value)
        {
            lock (_lock) { _map[name] = value.ToString(CultureInfo.InvariantCulture); }
        }

        public void SetUtcDate(string name, DateTime? utcDate)
        {
            if (!utcDate.HasValue) DeleteValue(name);
            else SetString(name, FormatUtils.ToIsoUtc(utcDate.Value));
        }

        public void DeleteValue(string name)
        {
            lock (_lock) { _map.Remove(name); }
        }
    }

    public sealed class RegistryStateStore : IStateStore
    {
        private readonly string _subKeyPath;

        public RegistryStateStore(string subKeyPath = WarConstants.StateRootKey)
        {
            _subKeyPath = subKeyPath;
        }

        public string GetString(string name, string defaultValue = "")
        {
            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey key = hklm.OpenSubKey(_subKeyPath, writable: false))
                {
                    object val = key?.GetValue(name, null);
                    return val == null ? defaultValue : Convert.ToString(val, CultureInfo.InvariantCulture) ?? defaultValue;
                }
            }
            catch
            {
                return defaultValue;
            }
        }

        public int GetInt(string name, int defaultValue = 0)
        {
            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey key = hklm.OpenSubKey(_subKeyPath, writable: false))
                {
                    object val = key?.GetValue(name, null);
                    if (val == null) return defaultValue;
                    return int.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)
                        ? n
                        : defaultValue;
                }
            }
            catch
            {
                return defaultValue;
            }
        }

        public long GetLong(string name, long defaultValue = 0)
        {
            string s = GetString(name, "");
            return long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) ? n : defaultValue;
        }

        public DateTime? GetUtcDate(string name)
        {
            return FormatUtils.ParseIsoUtc(GetString(name, ""));
        }

        public void SetString(string name, string value)
        {
            if (value == null)
            {
                DeleteValue(name);
                return;
            }
            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey key = hklm.CreateSubKey(_subKeyPath, writable: true))
                {
                    if (key == null || (key.GetValue(name) is string current && string.Equals(current, value, StringComparison.Ordinal)))
                        return;
                    key.SetValue(name, value, RegistryValueKind.String);
                }
            }
            catch { }
        }

        public void SetInt(string name, int value)
        {
            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey key = hklm.CreateSubKey(_subKeyPath, writable: true))
                {
                    if (key == null || (key.GetValue(name) is int current && current == value))
                        return;
                    key.SetValue(name, value, RegistryValueKind.DWord);
                }
            }
            catch { }
        }

        public void SetLong(string name, long value)
        {
            SetString(name, value.ToString(CultureInfo.InvariantCulture));
        }

        public void SetUtcDate(string name, DateTime? utcDate)
        {
            if (!utcDate.HasValue) DeleteValue(name);
            else SetString(name, FormatUtils.ToIsoUtc(utcDate.Value));
        }

        public void DeleteValue(string name)
        {
            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey key = hklm.OpenSubKey(_subKeyPath, writable: true))
                {
                    key?.DeleteValue(name, throwOnMissingValue: false);
                }
            }
            catch { }
        }
    }
}
