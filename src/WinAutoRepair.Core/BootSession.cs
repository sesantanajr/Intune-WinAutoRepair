using System;
using Microsoft.Win32;

namespace WinAutoRepair.Core
{
    /// <summary>
    /// An id for the time between two restarts of Windows. It is kept in a volatile registry key: Windows drops the key at every
    /// restart and keeps it through sleep, hibernation and fast startup.
    /// </summary>
    internal static class BootSession
    {
        private const string ValueName = "Id";

        /// <returns>The id, or null when there is none yet and the account cannot create one.</returns>
        public static string GetId(RegistryKey root, string path)
        {
            try
            {
                using (RegistryKey existing = root.OpenSubKey(path))
                    if (existing?.GetValue(ValueName) is string id && id.Length > 0) return id;

                using (RegistryKey key = root.CreateSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.Volatile))
                {
                    key.SetValue(ValueName, Guid.NewGuid().ToString("N"));
                    return (string)key.GetValue(ValueName);
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is System.Security.SecurityException || ex is System.IO.IOException)
            {
                return null;
            }
        }
    }
}
