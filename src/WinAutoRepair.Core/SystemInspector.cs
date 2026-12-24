using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WinAutoRepair.Core
{
    public sealed class PowerSnapshot
    {
        public bool HasBattery { get; set; }
        public bool OnAcPower { get; set; } = true;
        public int BatteryPercent { get; set; } = 100;
        public bool BatterySaverOn { get; set; }
    }

    public interface ISystemInspector
    {
        string MachineName { get; }
        /// <summary>Real Windows version (major.minor.build.UBR); Environment.OSVersion is shimmed to 6.2 for net48.</summary>
        string OsVersion { get; }
        DateTime UtcNow { get; }
        DateTime LocalNow { get; }
        /// <summary>The time zone of the device right now: it can change while the service runs.</summary>
        TimeZoneInfo TimeZone { get; }
        /// <summary>Time since the last restart, sleep included. It does not depend on the clock being right.</summary>
        TimeSpan Uptime { get; }
        DateTime BootTimeUtc { get; }
        string CurrentBootId { get; }
        PowerSnapshot GetPowerStatus();
        bool IsMeteredNetwork();
        /// <summary>Free bytes on the system drive, or -1 when Windows does not say.</summary>
        long GetSystemDriveFreeBytes();
        IReadOnlyList<string> GetPendingRebootReasons();
        /// <summary>True while somebody is signed in with an unlocked session, at the device or through Remote Desktop.</summary>
        bool IsUserActive();
    }

    /// <summary>Single decision point for power conditions (maintenance and self-update).</summary>
    public static class PowerGate
    {
        /// <summary>Returns null when the cycle may run, otherwise a stable reason (no live percentage inside).</summary>
        public static string Evaluate(SafeguardsPolicy safeguards, PowerSnapshot power)
        {
            if (safeguards == null || power == null || !power.HasBattery || power.OnAcPower)
                return null;
            if (safeguards.RequireAcPower)
                return "waiting for AC power (Require AC power is enabled)";
            if (safeguards.PauseOnBatterySaver && power.BatterySaverOn)
                return "Battery Saver is on";
            if (safeguards.MinBatteryPercent > 0 && power.BatteryPercent < safeguards.MinBatteryPercent)
                return $"battery below the {safeguards.MinBatteryPercent}% minimum";
            return null;
        }
    }

    /// <summary>
    /// Time that stops while the device sleeps: a laptop that sleeps during a long DISM run does not use up the time limit.
    /// </summary>
    public static class AwakeClock
    {
        private static readonly Stopwatch Fallback = Stopwatch.StartNew();

        [DllImport("kernel32.dll")]
        private static extern bool QueryUnbiasedInterruptTime(out ulong unbiasedTime);

        public static TimeSpan Now => WindowsSystemInspector.IsWindows && QueryUnbiasedInterruptTime(out ulong ticks)
            ? TimeSpan.FromTicks((long)ticks)
            : Fallback.Elapsed;
    }

    public sealed class WindowsSystemInspector : ISystemInspector
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public int BatteryLifeTime;
            public int BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS sps);

        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        internal static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

        public string MachineName => Environment.MachineName;

        public string OsVersion
        {
            get
            {
                if (IsWindows)
                {
                    try
                    {
                        using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                        using (RegistryKey k = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                        {
                            if (k?.GetValue("CurrentMajorVersionNumber") is int major
                                && k.GetValue("CurrentMinorVersionNumber") is int minor
                                && k.GetValue("CurrentBuildNumber") is string build && build.Length > 0)
                            {
                                int ubr = k.GetValue("UBR") is int u ? u : 0;
                                return string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}.{3}", major, minor, build, ubr);
                            }
                        }
                    }
                    catch { }
                }
                return Environment.OSVersion.Version.ToString();
            }
        }

        public DateTime UtcNow => DateTime.UtcNow;
        public DateTime LocalNow => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZone);

        public TimeZoneInfo TimeZone
        {
            get
            {
                // .NET keeps the zone it saw first, and this service runs for weeks on laptops that travel
                TimeZoneInfo.ClearCachedData();
                return TimeZoneInfo.Local;
            }
        }

        public TimeSpan Uptime => IsWindows ? TimeSpan.FromMilliseconds(GetTickCount64()) : TimeSpan.FromHours(1);

        public DateTime BootTimeUtc => DateTime.UtcNow - Uptime;

        /// <summary>Changes with every restart. Without access to the registry it is the boot time in steps of five minutes.</summary>
        public string CurrentBootId
        {
            get
            {
                if (IsWindows)
                {
                    using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                    {
                        string id = BootSession.GetId(hklm, WarConstants.BootSessionKey);
                        if (id != null) return id;
                    }
                }
                long epochSec = (long)(BootTimeUtc - new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                return "T" + (epochSec / 300).ToString(CultureInfo.InvariantCulture);
            }
        }

        public PowerSnapshot GetPowerStatus()
        {
            var snap = new PowerSnapshot { HasBattery = false, OnAcPower = true, BatteryPercent = 100 };
            if (!IsWindows) return snap;
            try
            {
                if (GetSystemPowerStatus(out SYSTEM_POWER_STATUS sps))
                {
                    // BatteryFlag 128 = no system battery, 255 = unknown
                    bool hasBat = sps.BatteryFlag != 128 && sps.BatteryFlag != 255;
                    snap.HasBattery = hasBat;
                    if (hasBat)
                    {
                        snap.OnAcPower = sps.ACLineStatus != 0; // 1 = online, 255 = unknown (assume AC)
                        snap.BatteryPercent = sps.BatteryLifePercent <= 100 ? sps.BatteryLifePercent : 100;
                    }
                    snap.BatterySaverOn = sps.SystemStatusFlag == 1;
                }
            }
            catch { }
            return snap;
        }

        public bool IsMeteredNetwork()
        {
            if (!IsWindows) return false;
            bool? nlm = NetworkCostProbe.IsMetered();
            if (nlm.HasValue) return nlm.Value;
            try
            {
                foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                    int typeCode = (int)ni.NetworkInterfaceType;
                    if (typeCode == 243 || typeCode == 244) return true; // WWAN
                }
            }
            catch { }
            return false;
        }

        public long GetSystemDriveFreeBytes()
        {
            try
            {
                var di = new DriveInfo(SystemPaths.SystemDrive);
                return di.IsReady ? di.AvailableFreeSpace : -1L;
            }
            catch
            {
                return -1L;
            }
        }

        public IReadOnlyList<string> GetPendingRebootReasons()
        {
            var reasons = new List<string>(2);
            if (!IsWindows) return reasons;
            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                {
                    using (RegistryKey cbs = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending"))
                        if (cbs != null) reasons.Add("CBS");
                    using (RegistryKey wu = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"))
                        if (wu != null) reasons.Add("WindowsUpdate");
                }
            }
            catch { }
            return reasons;
        }

        public bool IsUserActive() => IsWindows && UserSessions.IsAnyInUse();

        /// <summary>True when this process runs as LocalSystem (the service), false in an administrator console.</summary>
        public static bool IsRunningAsSystem()
        {
            if (!IsWindows) return false;
            try { using (var id = System.Security.Principal.WindowsIdentity.GetCurrent()) return id.IsSystem; }
            catch { return false; }
        }

        /// <summary>
        /// True when Windows Update / servicing is installing something (Windows Update Agent IsBusy, or a
        /// TrustedInstaller worker running). Cleanup of the update cache waits in that case.
        /// </summary>
        public static bool IsServicingBusy()
        {
            if (!IsWindows) return false;
            object installer = null;
            try
            {
                Type t = Type.GetTypeFromProgID("Microsoft.Update.Installer", throwOnError: false);
                if (t != null)
                {
                    installer = Activator.CreateInstance(t);
                    object busy = t.InvokeMember("IsBusy", BindingFlags.GetProperty, null, installer, null);
                    if (busy is bool b && b) return true;
                }
            }
            catch { }
            finally
            {
                if (installer != null && Marshal.IsComObject(installer))
                {
                    try { Marshal.ReleaseComObject(installer); } catch { }
                }
            }
            try
            {
                Process[] workers = Process.GetProcessesByName("TiWorker");
                foreach (Process worker in workers) worker.Dispose();
                return workers.Length > 0;
            }
            catch { return false; }
        }
    }

    /// <summary>Who is signed in, as Remote Desktop Services sees it (the console of the device is one of its sessions).</summary>
    internal static class UserSessions
    {
        private const int WTSActive = 0;
        private const int WTSSessionInfoEx = 25;
        private const int WTS_SESSIONSTATE_UNLOCK = 1;

        [StructLayout(LayoutKind.Sequential)]
        private struct WTS_SESSION_INFO
        {
            public int SessionId;
            public IntPtr WinStationName;
            public int State;
        }

        /// <summary>WTSINFOEXW with WTSINFOEX_LEVEL1_W, up to the user name. The union starts at the alignment of its dates.</summary>
        [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Unicode)]
        private struct WTSINFOEX
        {
            [FieldOffset(0)] public int Level;
            [FieldOffset(12)] public int SessionState;
            [FieldOffset(16)] public int SessionFlags;
            [FieldOffset(86)] public char FirstCharOfUserName;
        }

        [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool WTSEnumerateSessionsW(IntPtr server, int reserved, int version, out IntPtr sessions, out int count);

        [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool WTSQuerySessionInformationW(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytes);

        [DllImport("wtsapi32.dll")]
        private static extern void WTSFreeMemory(IntPtr memory);

        public static bool IsAnyInUse()
        {
            if (!WTSEnumerateSessionsW(IntPtr.Zero, 0, 1, out IntPtr sessions, out int count)) return false;
            try
            {
                int size = Marshal.SizeOf<WTS_SESSION_INFO>();
                for (int i = 0; i < count; i++)
                {
                    var session = Marshal.PtrToStructure<WTS_SESSION_INFO>(IntPtr.Add(sessions, i * size));
                    if (session.State == WTSActive && IsUnlocked(session.SessionId)) return true;
                }
                return false;
            }
            finally { WTSFreeMemory(sessions); }
        }

        /// <summary>A session at the sign-in screen has no user; a locked one, or one that Windows cannot tell, does not count.</summary>
        private static bool IsUnlocked(int sessionId)
        {
            if (!WTSQuerySessionInformationW(IntPtr.Zero, sessionId, WTSSessionInfoEx, out IntPtr buffer, out int bytes)) return false;
            try
            {
                if (bytes < Marshal.SizeOf<WTSINFOEX>()) return false;
                var info = Marshal.PtrToStructure<WTSINFOEX>(buffer);
                return info.Level == 1 && info.SessionState == WTSActive && info.SessionFlags == WTS_SESSIONSTATE_UNLOCK && info.FirstCharOfUserName != '\0';
            }
            finally { WTSFreeMemory(buffer); }
        }
    }

    /// <summary>Common Windows folders, resolved once (64-bit view).</summary>
    public static class SystemPaths
    {
        public static string WindowsDir => Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
        public static string System32 => Path.Combine(WindowsDir, "System32");
        public static string ProgramData => Environment.GetEnvironmentVariable("ProgramData") ?? @"C:\ProgramData";

        public static string SystemDrive
        {
            get
            {
                string d = Environment.GetEnvironmentVariable("SystemDrive");
                if (string.IsNullOrWhiteSpace(d)) d = Path.GetPathRoot(WindowsDir) ?? @"C:\";
                return d.EndsWith("\\", StringComparison.Ordinal) ? d : d + "\\";
            }
        }

        public static string Exe(string name) => Path.Combine(System32, name);

        /// <summary>Local user profile folders from ProfileList (domain, local and Entra ID accounts).</summary>
        public static IReadOnlyList<string> UserProfiles()
        {
            var results = new List<string>();
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return results;
            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey profList = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList", writable: false))
                {
                    if (profList == null) return results;
                    foreach (string sid in profList.GetSubKeyNames())
                    {
                        if (!sid.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase) &&
                            !sid.StartsWith("S-1-12-1-", StringComparison.OrdinalIgnoreCase))
                            continue;
                        using (RegistryKey sk = profList.OpenSubKey(sid, writable: false))
                        {
                            string rawPath = sk?.GetValue("ProfileImagePath", null) as string;
                            if (string.IsNullOrWhiteSpace(rawPath)) continue;
                            string expanded = Environment.ExpandEnvironmentVariables(rawPath);
                            if (Directory.Exists(expanded) && !results.Contains(expanded, StringComparer.OrdinalIgnoreCase))
                                results.Add(expanded);
                        }
                    }
                }
            }
            catch { }
            return results;
        }
    }

    /// <summary>INetworkCostManager (netprofm): same "metered" signal Windows Update uses.</summary>
    internal static class NetworkCostProbe
    {
        private const uint NLM_CONNECTION_COST_FIXED = 0x2;
        private const uint NLM_CONNECTION_COST_VARIABLE = 0x4;
        private const uint NLM_CONNECTION_COST_OVERDATALIMIT = 0x10000;
        private const uint NLM_CONNECTION_COST_ROAMING = 0x40000;

        [ComImport]
        [Guid("DCB00008-570F-4A9B-8D69-199FDBA5723B")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface INetworkCostManager
        {
            [PreserveSig]
            int GetCost(out uint pCost, IntPtr pDestIPAddr);
        }

        public static bool? IsMetered()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return null;
            object instance = null;
            try
            {
                Type t = Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"), throwOnError: false);
                if (t == null) return null;
                instance = Activator.CreateInstance(t);
                if (!(instance is INetworkCostManager mgr)) return null;
                if (mgr.GetCost(out uint cost, IntPtr.Zero) != 0) return null;
                const uint meteredMask = NLM_CONNECTION_COST_FIXED | NLM_CONNECTION_COST_VARIABLE |
                                         NLM_CONNECTION_COST_OVERDATALIMIT | NLM_CONNECTION_COST_ROAMING;
                return (cost & meteredMask) != 0;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (instance != null && Marshal.IsComObject(instance))
                {
                    try { Marshal.ReleaseComObject(instance); } catch { }
                }
            }
        }
    }
}
