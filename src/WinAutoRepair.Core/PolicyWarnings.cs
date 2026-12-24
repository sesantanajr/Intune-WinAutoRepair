using System.Collections.Generic;

namespace WinAutoRepair.Core
{
    /// <summary>
    /// Finds settings that do not do what the administrator probably expects. Nothing is corrected silently: the agent keeps
    /// the safe side and says what it does. Policy names are the ones that Intune and Group Policy show.
    /// </summary>
    internal static class PolicyWarnings
    {
        internal static IReadOnlyList<string> Find(EffectivePolicy p)
        {
            var found = new List<string>();

            if (p.OnDemand.Enabled && p.OnDemand.RunToken.Length == 0)
                found.Add("\"Run maintenance now\" is enabled, but its run token is empty: nothing starts until it has one.");

            if (p.Repair.LimitAccess && p.Repair.RepairSource.Length == 0)
                found.Add("\"System repair\" blocks Windows Update without a repair source to use instead: DISM can use only the files that are on the device.");

            foreach (string entry in PathExclusions.Parse(p.Cleanup.ExcludedPaths, new[] { @"C:\Users\Default" }).Rejected)
                found.Add($"\"Disk cleanup\": '{entry}' is not a full local path, so it protects nothing.");

            if (p.LowDiskSpace.Enabled && p.Agent.OperationMode == AgentOperationMode.AuditOnly)
                found.Add("\"Clean up when disk space is low\" does nothing while the operation mode is Audit only.");
            if (p.LowDiskSpace.Enabled && p.Cleanup.EnabledGroups().Count == 0)
                found.Add("\"Clean up when disk space is low\" does nothing: every cleanup group is off in \"Disk cleanup\".");

            AddSelfUpdate(p.SelfUpdate, found);

            if (p.UninstallProtection.Enabled && !p.UninstallProtection.PasswordConfigured)
                found.Add("\"Uninstall protection\" is enabled, but its password is empty: anyone who can uninstall programs can remove the agent.");
            if (p.UninstallProtection.PasswordHashInvalid)
                found.Add("\"Uninstall protection\": sha256: must be followed by 64 hexadecimal digits. No password is accepted until it is corrected.");

            return found;
        }

        private static void AddSelfUpdate(SelfUpdatePolicy su, List<string> found)
        {
            if (!su.Enabled) return;
            if (!su.SourceIsValid)
                found.Add($"\"Agent self-update\": source '{su.Source}' is not a GitHub repository (owner/repository), an https:// address or a folder. No update is accepted until it is corrected.");
            if (su.TargetVersion.Length > 0 && !UpdateVersion.TryParse(su.TargetVersion, out _))
                found.Add($"\"Agent self-update\": '{su.TargetVersion}' is not a version (for example 1.2.0), so no update is found until it is corrected or removed.");
            if (su.SignerThumbprintInvalid)
                found.Add("\"Agent self-update\": the signer certificate thumbprint must have 40 hexadecimal digits. No update is accepted until it is corrected or removed.");
        }
    }
}
