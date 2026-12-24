using System;
using System.Collections.Generic;
using System.Linq;
using WinAutoRepair.Core;
using Xunit;

namespace WinAutoRepair.Core.Tests
{
    /// <summary>What the agent understands from the registry values that the ADMX writes.</summary>
    public class PolicyTests
    {
        private static EffectivePolicy Load(params (string Key, string Name, object Value)[] values)
        {
            var store = new DictionaryPolicyValueProvider();
            foreach ((string key, string name, object value) in values) store.Set(key, name, value);
            return PolicyLoader.Load(store);
        }

        [Fact]
        public void Settings_Of_Version_1_2_Change_Nothing_Until_They_Are_Configured()
        {
            // The profile of an administrator who still uses the 1.1 templates
            EffectivePolicy p = Load(("", "Enabled", 1), ("Safeguards", "Configured", 1), ("Repair", "Configured", 1), ("Cleanup", "Configured", 1));

            Assert.False(p.UserActivity.Enabled);
            Assert.False(p.LowDiskSpace.Enabled);
            Assert.False(p.Repair.CheckFileSystem);
            Assert.Equal("", p.Cleanup.ExcludedPaths);
            Assert.True(p.Safeguards.KeepAwake);
            Assert.Empty(p.Warnings);
        }

        [Fact]
        public void Settings_Of_Version_1_2_Are_Read()
        {
            EffectivePolicy p = Load(
                ("Safeguards", "Configured", 1), ("Safeguards", "KeepAwake", 0),
                ("UserActivity", "Enabled", 1), ("UserActivity", "MaxWaitHours", 0),
                ("Repair", "Configured", 1), ("Repair", "CheckFileSystem", 1),
                ("Cleanup", "Configured", 1), ("Cleanup", "ExcludedPaths", @" C:\Windows\Temp\Vendor "),
                ("LowDiskSpace", "Enabled", 1), ("LowDiskSpace", "FreeSpaceThresholdGB", 25), ("LowDiskSpace", "MinIntervalHours", 6));

            Assert.False(p.Safeguards.KeepAwake);
            Assert.True(p.UserActivity.Enabled);
            Assert.Equal(0, p.UserActivity.MaxWaitHours);
            Assert.True(p.Repair.CheckFileSystem);
            Assert.Equal(@"C:\Windows\Temp\Vendor", p.Cleanup.ExcludedPaths);
            Assert.True(p.LowDiskSpace.Enabled);
            Assert.Equal(25, p.LowDiskSpace.FreeSpaceThresholdGB);
            Assert.Equal(6, p.LowDiskSpace.MinIntervalHours);
        }

        [Fact]
        public void New_Policies_Fall_Back_To_Their_Defaults_And_Limits()
        {
            EffectivePolicy defaults = Load(("UserActivity", "Enabled", 1), ("LowDiskSpace", "Enabled", 1));
            Assert.Equal(24, defaults.UserActivity.MaxWaitHours);
            Assert.Equal(10, defaults.LowDiskSpace.FreeSpaceThresholdGB);
            Assert.Equal(24, defaults.LowDiskSpace.MinIntervalHours);

            EffectivePolicy limits = Load(
                ("UserActivity", "Enabled", 1), ("UserActivity", "MaxWaitHours", 9999),
                ("LowDiskSpace", "Enabled", 1), ("LowDiskSpace", "FreeSpaceThresholdGB", 0), ("LowDiskSpace", "MinIntervalHours", 0));
            Assert.Equal(168, limits.UserActivity.MaxWaitHours);
            Assert.Equal(1, limits.LowDiskSpace.FreeSpaceThresholdGB);
            Assert.Equal(1, limits.LowDiskSpace.MinIntervalHours);
        }

        public static IEnumerable<object[]> SettingsThatDoNotDoWhatTheySeemTo()
        {
            object[] Case(string expected, params (string, string, object)[] values) => new object[] { expected, values };

            yield return Case("run token is empty", ("OnDemand", "Enabled", 1));
            yield return Case("password is empty", ("UninstallProtection", "Enabled", 1));
            yield return Case("64 hexadecimal digits", ("UninstallProtection", "Enabled", 1), ("UninstallProtection", "Password", "sha256:12ab"));
            yield return Case("40 hexadecimal digits", ("SelfUpdate", "Enabled", 1), ("SelfUpdate", "SignerThumbprint", "CN=Contoso"));
            yield return Case("'latest' is not a version", ("SelfUpdate", "Enabled", 1), ("SelfUpdate", "TargetVersion", "latest"));
            yield return Case("'http://intranet/war.msi' is not", ("SelfUpdate", "Enabled", 1), ("SelfUpdate", "Source", "http://intranet/war.msi"));
            yield return Case(@"'server\share\war' is not", ("SelfUpdate", "Enabled", 1), ("SelfUpdate", "Source", @"server\share\war"));
            yield return Case("without a repair source", ("Repair", "Configured", 1), ("Repair", "LimitAccess", 1));
            yield return Case(@"'Vendor\Cache' is not a full local path", ("Cleanup", "Configured", 1), ("Cleanup", "ExcludedPaths", @"C:\Windows\Temp\A;Vendor\Cache"));
            yield return Case("Audit only", ("", "OperationMode", 4), ("LowDiskSpace", "Enabled", 1));
            yield return Case("every cleanup group is off", ("LowDiskSpace", "Enabled", 1), ("Cleanup", "Configured", 1), ("Cleanup", "TempFiles", 0),
                ("Cleanup", "BrowserCaches", 0), ("Cleanup", "WindowsUpdateFiles", 0), ("Cleanup", "ErrorReportsAndLogs", 0), ("Cleanup", "SystemCaches", 0), ("Cleanup", "RecycleBin", 0));
        }

        [Theory]
        [MemberData(nameof(SettingsThatDoNotDoWhatTheySeemTo))]
        public void A_Setting_That_Does_Not_Do_What_It_Seems_To_Gives_A_Warning(string expected, (string, string, object)[] values)
        {
            Assert.Contains(expected, Assert.Single(Load(values).Warnings));
        }

        [Fact]
        public void A_Policy_That_Is_Right_Gives_No_Warning()
        {
            Assert.Empty(Load(
                ("OnDemand", "Enabled", 1), ("OnDemand", "RunToken", "INC-1234"),
                ("UninstallProtection", "Enabled", 1), ("UninstallProtection", "Password", "sha256:" + new string('a', 64)),
                ("SelfUpdate", "Enabled", 1), ("SelfUpdate", "Source", "https://packages.contoso.com/WinAutoRepair-update.json"), ("SelfUpdate", "TargetVersion", "v1.2.0"),
                ("SelfUpdate", "SignerThumbprint", new string('b', 40)),
                ("Repair", "Configured", 1), ("Repair", "LimitAccess", 1), ("Repair", "RepairSource", @"\\server\share\install.wim"),
                ("Cleanup", "Configured", 1), ("Cleanup", "ExcludedPaths", @"%LOCALAPPDATA%\Temp\Vendor;C:\ProgramData\Vendor\*.log"),
                ("LowDiskSpace", "Enabled", 1)).Warnings);
        }

        [Theory]
        [InlineData("")]
        [InlineData("contoso/war-fork")]
        [InlineData("https://github.com/contoso/war-fork")]
        [InlineData("https://github.com/contoso/war/releases/download/v1.2.0/WinAutoRepair.msi")]
        [InlineData("https://packages.contoso.com/WinAutoRepair.msi")]
        [InlineData(@"\\server\share\WinAutoRepair")]
        [InlineData(@"D:\Packages")]
        public void Every_Documented_Update_Source_Is_Accepted(string source)
        {
            Assert.Empty(Load(("SelfUpdate", "Enabled", 1), ("SelfUpdate", "Source", source)).Warnings);
        }

        [Fact]
        public void The_Warnings_Of_A_Policy_Are_Written_To_The_Log_When_It_Applies()
        {
            using var d = new SimulatedDevice("2026-12-07 10:00");
            d.Policy.OnDemand.Enabled = true;
            d.Live(TimeSpan.FromHours(1));
            Assert.Single(d.Log.Lines, l => l.StartsWith("[Policy]") && l.Contains("run token is empty"));
        }
    }
}
