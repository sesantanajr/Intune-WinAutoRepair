using System;
using System.Runtime.InteropServices;
using System.Threading;
#if NETFRAMEWORK
using System.Security.AccessControl;
using System.Security.Principal;
#endif

namespace WinAutoRepair.Core
{
    /// <summary>
    /// The machine-wide mutex that keeps the service and an elevated console run from repairing at the same time.
    /// Any user can create a mutex in the Global\ namespace, so the agent creates it with a SYSTEM/Administrators-only
    /// DACL and ignores one owned by anybody else; otherwise a standard user could block maintenance indefinitely by
    /// creating the mutex first and holding it.
    /// </summary>
    public static class ExecutionLock
    {
        /// <summary>
        /// Creates or opens the agent's mutex. Returns null when the name is taken by a mutex the agent did not create
        /// (the caller then runs without it) or when the Global\ namespace is not available.
        /// </summary>
        public static Mutex CreateOrOpen(IWarLogger log)
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return null;
            try
            {
#if NETFRAMEWORK
                var mutex = new Mutex(false, WarConstants.ExecutionMutexName, out bool created, CreateSecurity());
#else
                var mutex = new Mutex(false, WarConstants.ExecutionMutexName, out bool created);
#endif
                if (created || IsTrusted(mutex)) return mutex;
                mutex.Dispose();
            }
            catch (UnauthorizedAccessException)
            {
                // The agent's own mutex grants SYSTEM and Administrators full access, so this one is not ours.
            }
            catch (Exception ex)
            {
                log?.Write("Engine", $"Execution lock unavailable ({ex.Message}); continuing without it.", WarLogSeverity.Verbose);
                return null;
            }
            log?.Write("Engine", $"Ignoring {WarConstants.ExecutionMutexName}: it was created by an account other than SYSTEM or Administrators.", WarLogSeverity.Warning);
            return null;
        }

        /// <summary>True when the agent's mutex exists and another process holds it.</summary>
        public static bool IsHeldByAnotherProcess()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return false;
            Mutex existing = null;
            try
            {
#if NETFRAMEWORK
                if (!Mutex.TryOpenExisting(WarConstants.ExecutionMutexName,
                        MutexRights.Synchronize | MutexRights.Modify | MutexRights.ReadPermissions, out existing))
                    return false;
#else
                if (!Mutex.TryOpenExisting(WarConstants.ExecutionMutexName, out existing))
                    return false;
#endif
                if (!IsTrusted(existing)) return false;

                bool acquired;
                try { acquired = existing.WaitOne(0); }
                catch (AbandonedMutexException) { acquired = true; }
                if (acquired)
                {
                    try { existing.ReleaseMutex(); } catch { }
                    return false;
                }
                return true;
            }
            catch
            {
                // Access denied means a mutex the agent did not create (its own grants full access to
                // SYSTEM and Administrators); anything else means no usable lock. Neither blocks maintenance.
                return false;
            }
            finally
            {
                existing?.Dispose();
            }
        }

        private static bool IsTrusted(Mutex mutex)
        {
#if NETFRAMEWORK
            try
            {
                var owner = mutex.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
                return owner != null &&
                       (owner.IsWellKnown(WellKnownSidType.LocalSystemSid) || owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid));
            }
            catch
            {
                return false;
            }
#else
            return true; // the shipped agent is the .NET Framework build; other targets only run unit tests
#endif
        }

#if NETFRAMEWORK
        private static MutexSecurity CreateSecurity()
        {
            var security = new MutexSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), MutexRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), MutexRights.FullControl, AccessControlType.Allow));
            return security;
        }
#endif
    }
}
