using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace WinAutoRepair.Core
{
    /// <summary>
    /// Uninstall protection. The MSI runs "WinAutoRepair.exe uninstall-check &lt;password&gt;" as a deferred, SYSTEM
    /// custom action before any file is removed; a non-zero exit code rolls the uninstall back (MSI error 1603).
    /// This is tamper resistance against users and casual removal, not a security boundary against local
    /// administrators (who can change policies or services). See SECURITY.md.
    /// </summary>
    public static class UninstallGuard
    {
        public const int Allowed = 0;
        public const int Denied = 1;

        /// <summary>
        /// Reads the password from the raw command line. The MSI passes it as uninstall-check "[UNINSTALL_PASSWORD]", and
        /// the usual argument parsing would turn a password ending in a backslash (pass\) into pass" and drop
        /// embedded quotes. Everything between the first and the last quote after the verb is taken literally.
        /// </summary>
        public static string ReadPasswordArgument(string commandLine, string verb)
        {
            if (string.IsNullOrEmpty(commandLine) || string.IsNullOrEmpty(verb)) return string.Empty;
            int at = commandLine.IndexOf(verb, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return string.Empty;
            string rest = commandLine.Substring(at + verb.Length).Trim();
            if (rest.StartsWith("--password", StringComparison.OrdinalIgnoreCase))
                rest = rest.Substring("--password".Length).Trim();
            if (rest.Length >= 2 && rest[0] == '"' && rest[rest.Length - 1] == '"')
                return rest.Substring(1, rest.Length - 2);
            return rest;
        }

        /// <summary>Validates an uninstall request. Logs and raises event 1022 when it is blocked.</summary>
        public static int Check(EffectivePolicy policy, string suppliedPassword, IWarLogger log)
        {
            UninstallProtectionPolicy up = policy?.UninstallProtection ?? new UninstallProtectionPolicy();
            if (!up.IsActive)
            {
                log?.Write("Uninstall", "Uninstall protection is not active; removal allowed.");
                return Allowed;
            }

            if (up.Verify(suppliedPassword))
            {
                log?.Write("Uninstall", "Uninstall password accepted; removal allowed.");
                log?.WriteEvent(1023, "WinAutoRepair: uninstall authorized with the policy password.", EventLogEntryType.Information);
                return Allowed;
            }

            string why = string.IsNullOrEmpty(suppliedPassword) ? "no password was supplied" : "the password is wrong";
            log?.Write("Uninstall", $"Uninstall blocked: {why}. Pass UNINSTALL_PASSWORD=\"...\" to msiexec, or disable the 'Uninstall protection' policy first.", WarLogSeverity.Warning);
            log?.WriteEvent(1022, $"WinAutoRepair: uninstall blocked by the 'Uninstall protection' policy ({why}).", EventLogEntryType.Warning);
            return Denied;
        }

        /// <summary>
        /// Restricts the UninstallProtection policy key to SYSTEM (full control) and Administrators (read), so standard
        /// users cannot read the password and administrators cannot change it without first taking ownership. Policy
        /// engines (Intune Policy CSP, Group Policy) run as SYSTEM and keep working. Idempotent; no-op when the key is absent.
        /// </summary>
        public static bool HardenPolicyKey(IWarLogger log = null)
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return false;
            try
            {
                string path = WarConstants.PolicyRootKey + "\\" + WarConstants.UninstallProtectionKey;
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey key = hklm.OpenSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ReadKey | RegistryRights.ChangePermissions | RegistryRights.ReadPermissions))
                {
                    if (key == null) return false;

                    var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
                    var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

                    RegistrySecurity current = key.GetAccessControl(AccessControlSections.Access);
                    if (IsAlreadyHardened(current, system, admins)) return true;

                    var sec = new RegistrySecurity();
                    sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                    sec.AddAccessRule(new RegistryAccessRule(system, RegistryRights.FullControl, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
                    sec.AddAccessRule(new RegistryAccessRule(admins, RegistryRights.ReadKey, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
                    key.SetAccessControl(sec);
                    log?.Write("Uninstall", "Uninstall protection policy key restricted to SYSTEM (full) and Administrators (read).", WarLogSeverity.Verbose);
                    return true;
                }
            }
            catch (Exception ex)
            {
                log?.Write("Uninstall", $"Could not restrict the uninstall protection policy key: {ex.Message}", WarLogSeverity.Verbose);
                return false;
            }
        }

        private static bool IsAlreadyHardened(RegistrySecurity sec, SecurityIdentifier system, SecurityIdentifier admins)
        {
            if (!sec.AreAccessRulesProtected) return false;
            bool systemFull = false, adminsRead = false;
            foreach (RegistryAccessRule rule in sec.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType != AccessControlType.Allow) return false;
                var sid = (SecurityIdentifier)rule.IdentityReference;
                if (sid.Equals(system) && (rule.RegistryRights & RegistryRights.FullControl) == RegistryRights.FullControl) systemFull = true;
                else if (sid.Equals(admins) && (rule.RegistryRights & ~(RegistryRights.ReadKey | RegistryRights.ExecuteKey)) == 0) adminsRead = true;
                else return false;
            }
            return systemFull && adminsRead;
        }
    }
}
