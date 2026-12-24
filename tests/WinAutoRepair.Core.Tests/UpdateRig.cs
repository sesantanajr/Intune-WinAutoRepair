using System;
using System.IO;
using System.Linq;
using WinAutoRepair.Core;
using Xunit;

namespace WinAutoRepair.Core.Tests
{
    /// <summary>A device that checks a published release, with fakes for the network, the package and Windows Installer.</summary>
    internal sealed class UpdateRig
    {
        public InMemoryStateStore State = new InMemoryStateStore();
        public FakeSystemInspector Inspector = new FakeSystemInspector();
        public FakeLogger Log = new FakeLogger();
        public FakeTransport Transport = new FakeTransport();
        public FakeVerifier Verifier = new FakeVerifier();
        public FakeInstaller Installer = new FakeInstaller();
        public EffectivePolicy Policy = new EffectivePolicy();
        public string Work;

        public UpdateRig(string work, string releaseTag = "v1.2.0", bool publishSums = true, string sumsHash = null)
        {
            Work = work;
            Log.LogDirectory = work;
            Directory.CreateDirectory(work);
            Policy.SelfUpdate.Enabled = true;
            Policy.SelfUpdate.Schedule = new SchedulePolicy { Frequency = ScheduleFrequency.Daily, Hour = 12, Minute = 0, RandomJitterMinutes = 0 };

            // A release as Build-Release.ps1 publishes it: WinAutoRepair-update.json (with or without the hash)
            string repo = WarConstants.DefaultGitHubRepository;
            string releaseDir = $"https://github.com/{repo}/releases/download/{releaseTag}/";
            string hash = sumsHash ?? Sha(Transport.Package);
            string manifest = "{\"version\":\"" + UpdateVersion.Normalize(releaseTag) + "\",\"url\":\"" + releaseDir + "WinAutoRepair.msi\"" +
                              (publishSums ? ",\"sha256\":\"" + hash.ToLowerInvariant() + "\"" : "") + "}";
            Transport.Texts[$"https://github.com/{repo}/releases/latest/download/WinAutoRepair-update.json"] = manifest;
            Transport.Texts[releaseDir + "WinAutoRepair-update.json"] = manifest;

            Verifier.Info = new MsiPackageInfo
            {
                ProductName = "WinAutoRepair",
                ProductVersion = UpdateVersion.Normalize(releaseTag) + ".0",
                UpgradeCode = "{" + WarConstants.MsiUpgradeCode + "}"
            };
        }

        /// <summary>Time the device was awake, independent of its clock.</summary>
        public TimeSpan Awake;

        public SelfUpdateManager Manager(string currentVersion = "1.1.0") =>
            new SelfUpdateManager(State, Inspector, Log, Transport, Verifier, Installer, Work, currentVersion, () => Awake);

        /// <summary>The package waiting in the Updates folder, or null.</summary>
        public string DownloadedPackage()
        {
            string updates = Path.Combine(Work, "Updates");
            return Directory.Exists(updates) ? Directory.GetFiles(updates).SingleOrDefault() : null;
        }

        public static string Sha(byte[] data)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return string.Concat(sha.ComputeHash(data).Select(b => b.ToString("X2")));
        }

        /// <summary>The first evaluation sets the baseline; then the clock moves one day forward, into the 12:00 local window.</summary>
        public SelfUpdatePlan ReachScheduledWindow(SelfUpdateManager m)
        {
            DateTime local = new DateTime(2026, 12, 8, 12, 15, 0, DateTimeKind.Local);
            Inspector.UtcNow = local.ToUniversalTime();
            Inspector.BootTimeUtc = Inspector.UtcNow.AddHours(-3);
            Assert.Null(m.Evaluate(Policy, maintenanceBusy: false));
            Inspector.UtcNow = Inspector.UtcNow.AddDays(1);
            return m.Evaluate(Policy, maintenanceBusy: false);
        }
    }
}
