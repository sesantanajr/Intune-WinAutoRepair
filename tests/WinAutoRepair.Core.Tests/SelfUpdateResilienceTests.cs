using System;
using System.IO;
using System.Threading;
using WinAutoRepair.Core;
using Xunit;

namespace WinAutoRepair.Core.Tests
{
    /// <summary>The self-update when the clock is wrong, the device sleeps, or somebody uses the console at the same time.</summary>
    public sealed class SelfUpdateResilienceTests : IDisposable
    {
        private static readonly SelfUpdatePlan ByHand = new SelfUpdatePlan { Reason = "Manual", Manual = true };
        private readonly string _work = Path.Combine(Path.GetTempPath(), "war-sur-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            try { Directory.Delete(_work, recursive: true); } catch { }
        }

        private static void Install(UpdateRig rig, SelfUpdateManager service)
        {
            Assert.Equal("InstallStarted", service.Run(rig.Policy, ByHand, checkOnly: false, CancellationToken.None).Outcome);
        }

        [Theory]
        [InlineData(@"server\share\WinAutoRepair")]
        [InlineData("contoso")]
        [InlineData("https://github.com/contoso/war-fork/releases/latest")]
        public void A_Source_With_A_Typo_Never_Updates_From_The_Official_Repository(string source)
        {
            var rig = new UpdateRig(_work);
            rig.Policy.SelfUpdate.Source = source;

            SelfUpdateResult result = rig.Manager().Run(rig.Policy, ByHand, checkOnly: false, CancellationToken.None);

            Assert.Equal("Failed", result.Outcome);
            Assert.Contains(source, result.Detail);
            Assert.Empty(rig.Transport.Downloads);
        }

        [Fact]
        public void A_Clock_That_Was_Ahead_Once_Does_Not_Stop_The_Update_Checks()
        {
            var rig = new UpdateRig(_work);
            rig.Inspector.Uptime = TimeSpan.FromHours(3);
            rig.State.SetString("SelfUpdateScheduleFingerprint", "SU|" + EffectivePolicy.ComputeScheduleFingerprint(rig.Policy.SelfUpdate.Schedule));
            rig.State.SetString("SelfUpdateLastCoveredUtc", "2028-03-01T15:00:00.0000000Z");
            SelfUpdateManager service = rig.Manager();

            SelfUpdatePlan plan = null;
            for (int hours = 0; hours < 48 && plan == null; hours++)
            {
                plan = service.Evaluate(rig.Policy, maintenanceBusy: false);
                rig.Inspector.UtcNow = rig.Inspector.UtcNow.AddHours(1);
                rig.Inspector.Uptime += TimeSpan.FromHours(1);
            }
            Assert.NotNull(plan);
        }

        [Fact]
        public void A_Check_That_Comes_Due_During_A_Long_Maintenance_Is_Not_Missed()
        {
            var rig = new UpdateRig(_work);
            rig.Policy.SelfUpdate.Schedule.CatchUpIfMissed = false;
            rig.Inspector.UtcNow = SimulatedDevice.Local("2026-12-08 11:30").ToUniversalTime();
            rig.Inspector.Uptime = TimeSpan.FromHours(3);
            SelfUpdateManager service = rig.Manager();
            Assert.Null(service.Evaluate(rig.Policy, maintenanceBusy: false));

            var tools = new FakeToolExecutor { OnFileCleanup = () => rig.Inspector.UtcNow += TimeSpan.FromHours(3) };
            var engine = new MaintenanceOrchestrator(rig.State, rig.Inspector, tools, rig.Log, useGlobalMutex: false);
            engine.TryExecuteCycle(rig.Policy, new PendingCyclePlan { Reason = "ServiceTrigger" }, CancellationToken.None, out _);

            Assert.NotNull(service.Evaluate(rig.Policy, maintenanceBusy: false));
        }

        [Fact]
        public void A_Retry_Date_From_A_Wrong_Clock_Is_Ignored()
        {
            var rig = new UpdateRig(_work);
            SelfUpdateManager service = rig.Manager();
            Assert.NotNull(rig.ReachScheduledWindow(service));
            rig.State.SetUtcDate("SelfUpdateRetryAfterUtc", rig.Inspector.UtcNow.AddYears(2));

            Assert.NotNull(service.Evaluate(rig.Policy, maintenanceBusy: false));
        }

        [Fact]
        public void An_Installation_Without_Result_Is_Given_Up_Even_If_The_Clock_Moved_Back()
        {
            var rig = new UpdateRig(_work);
            SelfUpdateManager service = rig.Manager();
            Install(rig, service);

            rig.Inspector.UtcNow = rig.Inspector.UtcNow.AddYears(-1);
            rig.Awake += TimeSpan.FromMinutes(46);
            service.Poll();

            Assert.False(service.IsInstallInProgress(out _));
            Assert.Equal("Failed", rig.State.GetString("SelfUpdateLastResult"));
        }

        [Fact]
        public void The_Time_The_Device_Sleeps_Does_Not_Count_Against_An_Installation()
        {
            var rig = new UpdateRig(_work);
            SelfUpdateManager service = rig.Manager();
            Install(rig, service);

            rig.Inspector.UtcNow = rig.Inspector.UtcNow.AddHours(8); // the lid was closed during the installation
            rig.Awake += TimeSpan.FromMinutes(2);
            service.Poll();

            Assert.True(service.IsInstallInProgress(out _));
        }

        [Fact]
        public void A_Failed_Installation_Leaves_No_Package_Behind()
        {
            var rig = new UpdateRig(_work);
            SelfUpdateManager service = rig.Manager();
            Install(rig, service);
            Assert.NotNull(rig.DownloadedPackage());

            rig.Installer.Handle.HasExited = true;
            rig.Installer.Handle.ExitCode = 1603;
            service.Poll();

            Assert.Null(rig.DownloadedPackage());
        }

        [Fact]
        public void A_Console_Check_Does_Not_Delete_The_Package_That_Is_Being_Installed()
        {
            var rig = new UpdateRig(_work);
            Install(rig, rig.Manager());
            string installing = rig.DownloadedPackage();

            rig.Manager().Run(rig.Policy, ByHand, checkOnly: true, CancellationToken.None);

            Assert.True(File.Exists(installing));
        }

        [Fact]
        public void A_Console_Check_Does_Not_Cancel_An_Update_Requested_From_The_Service()
        {
            var rig = new UpdateRig(_work);
            SelfUpdateManager.RequestManualRun(rig.State);

            rig.Manager().Run(rig.Policy, ByHand, checkOnly: true, CancellationToken.None);

            SelfUpdatePlan plan = rig.Manager().Evaluate(rig.Policy, maintenanceBusy: false);
            Assert.True(plan != null && plan.Manual, "the service must still see the request of 'update --now'");
        }

        [Fact]
        public void A_Console_Check_Leaves_The_Retries_Of_The_Service_Alone()
        {
            var rig = new UpdateRig(_work);
            rig.State.SetInt("SelfUpdateRetryCount", 2);
            rig.State.SetUtcDate("SelfUpdateRetryAfterUtc", rig.Inspector.UtcNow.AddMinutes(40));

            rig.Manager().Run(rig.Policy, ByHand, checkOnly: true, CancellationToken.None);

            Assert.Equal(2, rig.State.GetInt("SelfUpdateRetryCount"));
            Assert.NotNull(rig.State.GetUtcDate("SelfUpdateRetryAfterUtc"));
        }

        [Theory]
        [InlineData("0A1B2C3D4E5F60718293A4B5C6D7E8F901234567", "0A1B2C3D4E5F60718293A4B5C6D7E8F901234567")]
        [InlineData("\u200e0a 1b 2c 3d 4e 5f 60 71 82 93 a4 b5 c6 d7 e8 f9 01 23 45 67", "0A1B2C3D4E5F60718293A4B5C6D7E8F901234567")]
        [InlineData("0A:1B:2C:3D:4E:5F:60:71:82:93:A4:B5:C6:D7:E8:F9:01:23:45:67", "0A1B2C3D4E5F60718293A4B5C6D7E8F901234567")]
        [InlineData("   ", "")]
        public void A_Signer_Thumbprint_Is_Read_As_Windows_Shows_It(string policyValue, string expected)
        {
            SelfUpdatePolicy policy = LoadWithThumbprint(policyValue).SelfUpdate;
            Assert.Equal(expected, policy.SignerThumbprint);
            Assert.False(policy.SignerThumbprintInvalid);
            Assert.Equal(expected.Length > 0, policy.RequireSignature);
        }

        [Theory]
        [InlineData("-")]                                           // version 1.1.0 found no digit here and dropped the check
        [InlineData("?")]
        [InlineData("(your thumbprint)")]
        [InlineData("0A1B2C3D4E5F60718293A4B5C6D7E8F90123456")]     // one digit short
        [InlineData("0A1B2C3D4E5F60718293A4B5C6D7E8F9012345678")]   // one digit more
        [InlineData("CN=Contoso Code Signing")]
        public void A_Signer_Thumbprint_That_Cannot_Be_One_Blocks_Every_Update(string policyValue)
        {
            var rig = new UpdateRig(_work);
            rig.Verifier.Signature = new SignatureInfo { IsValid = true, Thumbprint = "0A1B2C3D4E5F60718293A4B5C6D7E8F901234567" };
            EffectivePolicy policy = LoadWithThumbprint(policyValue);

            SelfUpdateResult result = rig.Manager().Run(policy, ByHand, checkOnly: false, CancellationToken.None);

            Assert.Equal("Failed", result.Outcome);
            Assert.Contains("thumbprint", result.Detail);
            Assert.Empty(rig.Installer.Launched);
            Assert.Contains(1034, rig.Log.Events);
        }

        private static EffectivePolicy LoadWithThumbprint(string value)
        {
            var store = new DictionaryPolicyValueProvider();
            store.Set("SelfUpdate", "Enabled", 1);
            store.Set("SelfUpdate", "SignerThumbprint", value);
            return PolicyLoader.Load(store);
        }
    }
}
