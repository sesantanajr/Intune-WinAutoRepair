#pragma warning disable CA1416 // EventLogEntryType só é usado como valor nos fakes
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using WinAutoRepair.Core;
using Xunit;

namespace WinAutoRepair.Core.Tests
{
    public sealed class FakeLogger : IWarLogger
    {
        public List<string> Lines { get; } = new List<string>();
        public List<int> Events { get; } = new List<int>();
        public string LogDirectory { get; set; } = Path.GetTempPath();
        public string MainLogPath => Path.Combine(LogDirectory, "WinAutoRepair.log");
        public bool Verbose => true;
        public void Configure(bool verbose, bool readOnly = false) { }
        public void Write(string component, string message, WarLogSeverity severity = WarLogSeverity.Info) => Lines.Add($"[{component}] {message}");
        public void WriteEvent(int eventId, string message, EventLogEntryType type = EventLogEntryType.Information) => Events.Add(eventId);
    }

    public sealed class FakeTransport : IUpdateTransport
    {
        public Dictionary<string, string> Texts { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public byte[] Package { get; set; } = Encoding.ASCII.GetBytes("fake-msi-payload");
        public List<string> Downloads { get; } = new List<string>();

        public string GetText(string url, CancellationToken ct)
        {
            if (Texts.TryGetValue(url, out string t)) return t;
            throw new InvalidOperationException("HTTP 404 Not Found em " + url);
        }

        public void DownloadFile(string location, string destinationPath, long maxBytes, CancellationToken ct)
        {
            Downloads.Add(location);
            File.WriteAllBytes(destinationPath, Package);
        }

        public string TryReadSiblingText(string packageLocation, string siblingName, CancellationToken ct)
        {
            string key = packageLocation.Substring(0, packageLocation.LastIndexOfAny(new[] { '/', '\\' }) + 1) + siblingName;
            return Texts.TryGetValue(key, out string t) ? t : null;
        }
    }

    public sealed class FakeVerifier : IUpdatePackageVerifier
    {
        public MsiPackageInfo Info { get; set; }
        public SignatureInfo Signature { get; set; } = new SignatureInfo { IsValid = false, Error = "unsigned" };
        public MsiPackageInfo ReadMsi(string msiPath) => Info;
        public SignatureInfo VerifySignature(string filePath) => Signature;
    }

    public sealed class FakeHandle : IInstallHandle
    {
        public bool HasExited { get; set; }
        public int ExitCode { get; set; }
    }

    public sealed class FakeInstaller : IUpdateInstaller
    {
        public List<string> Launched { get; } = new List<string>();
        public FakeHandle Handle { get; } = new FakeHandle();
        public void PrepareSecureDirectory(string directory) => Directory.CreateDirectory(directory);
        public IInstallHandle LaunchInstall(string msiPath, string msiLogPath)
        {
            Assert.True(File.Exists(msiPath), "o MSI validado deve existir no momento da instalação");
            Launched.Add(msiPath);
            return Handle;
        }
    }

    public class SelfUpdateAndPowerTests : IDisposable
    {
        private readonly string _work = Path.Combine(Path.GetTempPath(), "war-su-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            try { Directory.Delete(_work, recursive: true); } catch { }
        }

        private static string FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "WinAutoRepair.sln")))
                dir = dir.Parent;
            Assert.NotNull(dir);
            return dir.FullName;
        }

        // ------------------------------------------------------------------ Power (no AC requirement by default)

        [Fact]
        public void Safeguards_NotConfigured_Or_Disabled_Do_Not_Require_AC_Power()
        {
            var store = new DictionaryPolicyValueProvider();
            EffectivePolicy notConfigured = PolicyLoader.Load(store);
            Assert.False(notConfigured.Safeguards.RequireAcPower);
            Assert.Equal(20, notConfigured.Safeguards.MinBatteryPercent);
            Assert.False(notConfigured.Safeguards.PauseOnBatterySaver);

            store.Set("Safeguards", "Configured", 0); // policy explicitly Disabled
            EffectivePolicy disabled = PolicyLoader.Load(store);
            Assert.False(disabled.Safeguards.RequireAcPower);

            var onBattery = new PowerSnapshot { HasBattery = true, OnAcPower = false, BatteryPercent = 55 };
            Assert.Null(PowerGate.Evaluate(notConfigured.Safeguards, onBattery));

            onBattery.BatteryPercent = 12;
            Assert.Contains("20%", PowerGate.Evaluate(notConfigured.Safeguards, onBattery));

            store.Set("Safeguards", "Configured", 1);
            store.Set("Safeguards", "RequireAcPower", 1);
            store.Set("Safeguards", "MinBatteryPercent", 0);
            store.Set("Safeguards", "PauseOnBatterySaver", 1);
            EffectivePolicy strict = PolicyLoader.Load(store);
            Assert.Equal(0, strict.Safeguards.MinBatteryPercent);
            Assert.Contains("AC power", PowerGate.Evaluate(strict.Safeguards, new PowerSnapshot { HasBattery = true, OnAcPower = false, BatteryPercent = 99 }));
            Assert.Null(PowerGate.Evaluate(strict.Safeguards, new PowerSnapshot { HasBattery = true, OnAcPower = true, BatteryPercent = 5 }));

            strict.Safeguards.RequireAcPower = false;
            Assert.Contains("Battery Saver", PowerGate.Evaluate(strict.Safeguards, new PowerSnapshot { HasBattery = true, OnAcPower = false, BatteryPercent = 80, BatterySaverOn = true }));
            Assert.Null(PowerGate.Evaluate(strict.Safeguards, new PowerSnapshot { HasBattery = false }));
        }

        [Fact]
        public void Orchestrator_Runs_On_Battery_By_Default_And_Defers_Without_Log_Spam_When_AC_Required()
        {
            var state = new InMemoryStateStore();
            var inspector = new FakeSystemInspector { Power = new PowerSnapshot { HasBattery = true, OnAcPower = false, BatteryPercent = 60 } };
            var tools = new FakeToolExecutor();
            var log = new FakeLogger { LogDirectory = _work };
            Directory.CreateDirectory(_work);

            EffectivePolicy policy = PolicyLoader.Load(new DictionaryPolicyValueProvider());
            policy.Agent.Enabled = true;
            var orch = new MaintenanceOrchestrator(state, inspector, tools, log, useGlobalMutex: false);

            orch.ExecuteCycle(policy, new PendingCyclePlan { Reason = "ServiceTrigger", EffectiveMode = AgentOperationMode.RepairOnly }, CancellationToken.None);
            Assert.Contains("DISM:RestoreHealth", tools.Calls);

            tools.Calls.Clear();
            policy.Safeguards.RequireAcPower = true;
            for (int pct = 60; pct > 50; pct--)
            {
                inspector.Power.BatteryPercent = pct;
                orch.ExecuteCycle(policy, new PendingCyclePlan { Reason = "Scheduled", EffectiveMode = AgentOperationMode.Full }, CancellationToken.None);
            }
            Assert.Empty(tools.Calls);
            Assert.Contains("AC power", state.GetString("LastDeferredReason"));
            // stable reason: one log line despite 10 evaluations with different percentages
            Assert.Single(log.Lines, l => l.Contains("Maintenance deferred"));
        }

        // ------------------------------------------------------------------ Schedule

        [Fact]
        public void Schedule_Interval_And_Precise_Monthly_Day()
        {
            var interval = new SchedulePolicy { Frequency = ScheduleFrequency.Interval, IntervalHours = 6, Hour = 0, Minute = 30 };
            Assert.Equal(new DateTime(2026, 12, 8, 12, 30, 0), ScheduleCalculator.GetLastOccurrence(interval, new DateTime(2026, 12, 8, 14, 0, 0)));
            Assert.Equal(new DateTime(2026, 12, 8, 18, 30, 0), ScheduleCalculator.GetNextOccurrence(interval, new DateTime(2026, 12, 8, 14, 0, 0)));
            Assert.Equal(new DateTime(2026, 12, 8, 0, 30, 0), ScheduleCalculator.GetLastOccurrence(interval, new DateTime(2026, 12, 8, 0, 30, 0)));

            var monthly30 = new SchedulePolicy { Frequency = ScheduleFrequency.MonthlyDay, DayOfMonth = 30, Hour = 3 };
            Assert.Equal(new DateTime(2027, 2, 28, 3, 0, 0), ScheduleCalculator.GetLastOccurrence(monthly30, new DateTime(2027, 3, 15, 0, 0, 0)));
            Assert.Equal(new DateTime(2027, 3, 30, 3, 0, 0), ScheduleCalculator.GetLastOccurrence(monthly30, new DateTime(2027, 3, 31, 0, 0, 0)));
            var monthly29 = new SchedulePolicy { Frequency = ScheduleFrequency.MonthlyDay, DayOfMonth = 29, Hour = 3 };
            Assert.Equal(new DateTime(2027, 1, 29, 3, 0, 0), ScheduleCalculator.GetLastOccurrence(monthly29, new DateTime(2027, 1, 31, 0, 0, 0)));

            // The fingerprint layout is frozen: changing it would re-baseline every schedule on upgrade
            var weekly = new SchedulePolicy();
            string frozenRaw = "2|2|0|3|15|3|30";
            Assert.Equal(EffectivePolicy.ComputeSha256Hex(frozenRaw), EffectivePolicy.ComputeScheduleFingerprint(weekly));
        }

        [Fact]
        public void PolicyLoader_Reads_SelfUpdate_And_Its_Own_Schedule()
        {
            var store = new DictionaryPolicyValueProvider();
            EffectivePolicy off = PolicyLoader.Load(store);
            Assert.False(off.SelfUpdate.Enabled);
            Assert.True(off.SelfUpdate.Schedule.Tuesday);
            Assert.Equal(12, off.SelfUpdate.Schedule.Hour);

            store.Set("SelfUpdate", "Enabled", 1);
            store.Set("SelfUpdate", "Source", " https://contoso.example/war/manifest.json ");
            store.Set("SelfUpdate", "SignerThumbprint", "ab cd\u200e 12");
            store.Set("SelfUpdate", "TargetVersion", "v1.1.1");
            store.Set("SelfUpdate", "Frequency", 6);
            store.Set("SelfUpdate", "IntervalHours", 500);
            EffectivePolicy on = PolicyLoader.Load(store);
            Assert.True(on.SelfUpdate.Enabled);
            Assert.Equal(SelfUpdateSourceType.HttpsUrl, on.SelfUpdate.SourceType);
            Assert.Equal("https://contoso.example/war/manifest.json", on.SelfUpdate.Source);
            Assert.Equal("ABCD12", on.SelfUpdate.SignerThumbprint);
            Assert.True(on.SelfUpdate.RequireSignature);
            Assert.Equal("1.1.1", on.SelfUpdate.TargetVersion);
            Assert.Equal(SelfUpdateSourceType.GitHubReleases, SelfUpdateDefaults.DetectSourceType(""));
            Assert.Equal(SelfUpdateSourceType.GitHubReleases, SelfUpdateDefaults.DetectSourceType("contoso/war-fork"));
            Assert.Equal(SelfUpdateSourceType.GitHubReleases, SelfUpdateDefaults.DetectSourceType("https://github.com/contoso/war-fork"));
            Assert.Equal(SelfUpdateSourceType.HttpsUrl, SelfUpdateDefaults.DetectSourceType("https://github.com/contoso/war/releases/download/v1.2.0/WinAutoRepair.msi"));
            Assert.Equal(SelfUpdateSourceType.FileShare, SelfUpdateDefaults.DetectSourceType(@"\\srv\share\war"));
            Assert.Equal(SelfUpdateSourceType.FileShare, SelfUpdateDefaults.DetectSourceType(@"D:\Packages\WAR"));
            Assert.Equal(ScheduleFrequency.Interval, on.SelfUpdate.Schedule.Frequency);
            Assert.Equal(168, on.SelfUpdate.Schedule.IntervalHours);
            // the maintenance schedule is not affected
            Assert.Equal(ScheduleFrequency.Weekly, on.Schedule.Frequency);
        }

        // ------------------------------------------------------------------ Utilitários

        [Fact]
        public void Versions_Checksums_And_Json_Are_Parsed_Strictly()
        {
            Assert.True(UpdateVersion.TryParse("v1.2.0-beta.1", out Version v));
            Assert.Equal(new Version(1, 2, 0, 0), v);
            Assert.Equal(0, UpdateVersion.Compare("1.1.0.0", "v1.1.0"));
            Assert.True(UpdateVersion.Compare("1.10.0", "1.9.9") > 0);
            Assert.Equal("1.1.0", UpdateVersion.Normalize("v1.1.0.0"));
            Assert.False(UpdateVersion.TryParse("latest", out _));

            string h = new string('a', 64);
            string sums = $"{new string('b', 64)}  WinAutoRepair.intunewin\n{h} *WinAutoRepair.msi\n";
            Assert.Equal(h.ToUpperInvariant(), ChecksumFile.FindHash(sums, "WinAutoRepair.msi"));
            Assert.Null(ChecksumFile.FindHash(sums, "Other.msi"));
            Assert.Equal(h.ToUpperInvariant(), ChecksumFile.FindHash("﻿" + h + "\r\n", "WinAutoRepair.msi"));

            object json = MiniJson.Parse("{\"version\":\"1.2.0\",\"draft\":false,\"n\":-1.5e2,\"list\":[{\"name\":\"a\\u00e9\\\"\"}],\"x\":null}");
            Assert.Equal("1.2.0", MiniJson.GetString(json, "version"));
            var list = (System.Collections.Generic.List<object>)((System.Collections.Generic.Dictionary<string, object>)json)["list"];
            Assert.Equal("aé\"", MiniJson.GetString(list[0], "name"));
            Assert.Throws<FormatException>(() => MiniJson.Parse("{\"a\":1,}"));
            Assert.Throws<FormatException>(() => MiniJson.Parse("[1] 2"));
        }

        [Fact]
        public void Feed_Rejects_Insecure_Urls_And_Resolves_Manifests()
        {
            var policy = new SelfUpdatePolicy { Enabled = true, Source = "http://contoso.example/WinAutoRepair.msi" };
            Assert.Throws<InvalidOperationException>(() => UpdateFeedResolver.Resolve(policy, new FakeTransport(), CancellationToken.None));

            var t = new FakeTransport();
            string sha = new string('c', 64);
            t.Texts["https://contoso.example/war/manifest.json"] = "{\"version\":\"1.3.0\",\"url\":\"pkg/WinAutoRepair.msi\",\"sha256\":\"" + sha + "\"}";
            policy.Source = "https://contoso.example/war/manifest.json";
            UpdateCandidate c = UpdateFeedResolver.Resolve(policy, t, CancellationToken.None);
            Assert.Equal("1.3.0", c.Version);
            Assert.Equal("https://contoso.example/war/pkg/WinAutoRepair.msi", c.PackageLocation);
            Assert.Equal(sha.ToUpperInvariant(), c.ExpectedSha256);

            Assert.Equal("contoso/war-fork", UpdateFeedResolver.GetGitHubRepository(new SelfUpdatePolicy { Source = "https://github.com/contoso/war-fork.git" }));
            Assert.Equal(WarConstants.DefaultGitHubRepository, UpdateFeedResolver.GetGitHubRepository(new SelfUpdatePolicy { Source = "not a repo" }));
        }

        // ------------------------------------------------------------------ Autoatualização ponta a ponta

        private sealed class Rig
        {
            public InMemoryStateStore State = new InMemoryStateStore();
            public FakeSystemInspector Inspector = new FakeSystemInspector();
            public FakeLogger Log = new FakeLogger();
            public FakeTransport Transport = new FakeTransport();
            public FakeVerifier Verifier = new FakeVerifier();
            public FakeInstaller Installer = new FakeInstaller();
            public EffectivePolicy Policy = new EffectivePolicy();
            public string Work;

            public Rig(string work, string releaseTag = "v1.2.0", bool publishSums = true, string sumsHash = null)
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

            public SelfUpdateManager Manager(string currentVersion = "1.1.0") =>
                new SelfUpdateManager(State, Inspector, Log, Transport, Verifier, Installer, Work, currentVersion);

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

        [Fact]
        public void SelfUpdate_Installs_Newer_Verified_Release_On_Schedule_And_Confirms_After_Restart()
        {
            var rig = new Rig(_work);
            SelfUpdateManager m = rig.Manager();

            SelfUpdatePlan plan = rig.ReachScheduledWindow(m);
            Assert.NotNull(plan);
            Assert.Equal("Scheduled", plan.Reason);
            Assert.Null(m.Evaluate(rig.Policy, maintenanceBusy: true)); // never during a maintenance cycle

            SelfUpdateResult r = m.Run(rig.Policy, plan, checkOnly: false, CancellationToken.None);
            Assert.Equal("InstallStarted", r.Outcome);
            Assert.Single(rig.Installer.Launched);
            Assert.True(m.IsInstallInProgress(out string target));
            Assert.Equal("1.2.0", target);
            Assert.Contains(1032, rig.Log.Events);
            Assert.Null(m.Evaluate(rig.Policy, maintenanceBusy: false));

            // Windows Installer restarted the service on the new version
            SelfUpdateManager after = rig.Manager("1.2.0");
            after.ReconcileAfterStart();
            Assert.Equal("Updated", rig.State.GetString("SelfUpdateLastResult"));
            Assert.False(after.IsInstallInProgress(out _));
            Assert.Contains(1031, rig.Log.Events);
            Assert.Empty(Directory.GetFiles(Path.Combine(_work, "Updates"), "*.msi"));

            // The next evaluation in the same window confirms "UpToDate" and marks the window as covered
            SelfUpdatePlan again = after.Evaluate(rig.Policy, maintenanceBusy: false);
            Assert.NotNull(again);
            Assert.Equal("UpToDate", after.Run(rig.Policy, again, false, CancellationToken.None).Outcome);
            Assert.Null(after.Evaluate(rig.Policy, maintenanceBusy: false));
        }

        [Fact]
        public void SelfUpdate_Rejects_Tampered_Or_Foreign_Packages()
        {
            var tampered = new Rig(Path.Combine(_work, "a"), sumsHash: new string('0', 64));
            SelfUpdateManager m1 = tampered.Manager();
            SelfUpdateResult r1 = m1.Run(tampered.Policy, new SelfUpdatePlan { Reason = "Manual", Manual = true }, false, CancellationToken.None);
            Assert.Equal("Failed", r1.Outcome);
            Assert.Contains("SHA-256", r1.Detail);
            Assert.Empty(tampered.Installer.Launched);
            Assert.Contains(1034, tampered.Log.Events);
            Assert.Empty(Directory.GetFiles(Path.Combine(tampered.Work, "Updates")));

            var foreign = new Rig(Path.Combine(_work, "b"));
            foreign.Verifier.Info.UpgradeCode = "{00000000-0000-0000-0000-000000000000}";
            SelfUpdateResult r2 = foreign.Manager().Run(foreign.Policy, new SelfUpdatePlan { Manual = true }, false, CancellationToken.None);
            Assert.Equal("Failed", r2.Outcome);
            Assert.Contains("UpgradeCode", r2.Detail);
            Assert.Empty(foreign.Installer.Launched);

            var renamed = new Rig(Path.Combine(_work, "b2"));
            renamed.Verifier.Info.ProductName = "Other Product";
            SelfUpdateResult r2b = renamed.Manager().Run(renamed.Policy, new SelfUpdatePlan { Manual = true }, false, CancellationToken.None);
            Assert.Equal("Failed", r2b.Outcome);
            Assert.Contains("ProductName", r2b.Detail);
            Assert.Empty(renamed.Installer.Launched);

            var noEvidence = new Rig(Path.Combine(_work, "c"), publishSums: false);
            SelfUpdateResult r3 = noEvidence.Manager().Run(noEvidence.Policy, new SelfUpdatePlan { Manual = true }, false, CancellationToken.None);
            Assert.Equal("Failed", r3.Outcome);
            Assert.Empty(noEvidence.Installer.Launched);

            // A valid signature from an unknown publisher is not enough without a published hash
            var anySigner = new Rig(Path.Combine(_work, "c2"), publishSums: false);
            anySigner.Verifier.Signature = new SignatureInfo { IsValid = true, Thumbprint = "AB12" };
            SelfUpdateResult r3b = anySigner.Manager().Run(anySigner.Policy, new SelfUpdatePlan { Manual = true }, false, CancellationToken.None);
            Assert.Equal("Failed", r3b.Outcome);
            Assert.Contains("no integrity evidence", r3b.Detail);
            Assert.Empty(anySigner.Installer.Launched);

            var signedOnly = new Rig(Path.Combine(_work, "d"), publishSums: false);
            signedOnly.Verifier.Signature = new SignatureInfo { IsValid = true, Thumbprint = "AB12" };
            signedOnly.Policy.SelfUpdate.SignerThumbprint = "FFFF";
            Assert.Equal("Failed", signedOnly.Manager().Run(signedOnly.Policy, new SelfUpdatePlan { Manual = true }, false, CancellationToken.None).Outcome);
            signedOnly.Policy.SelfUpdate.SignerThumbprint = "AB12";
            Assert.Equal("InstallStarted", signedOnly.Manager().Run(signedOnly.Policy, new SelfUpdatePlan { Manual = true }, false, CancellationToken.None).Outcome);

            // A pinned thumbprint is checked even when the hash matches
            var pinnedSigner = new Rig(Path.Combine(_work, "f"));
            pinnedSigner.Policy.SelfUpdate.SignerThumbprint = "FFFF";
            pinnedSigner.Verifier.Signature = new SignatureInfo { IsValid = true, Thumbprint = "AB12" };
            SelfUpdateResult r4 = pinnedSigner.Manager().Run(pinnedSigner.Policy, new SelfUpdatePlan { Manual = true }, false, CancellationToken.None);
            Assert.Equal("Failed", r4.Outcome);
            Assert.Empty(pinnedSigner.Installer.Launched);
            pinnedSigner.Verifier.Signature = new SignatureInfo { IsValid = false, Error = "unsigned" };
            pinnedSigner.Policy.SelfUpdate.SignerThumbprint = "AB12";
            Assert.Equal("Failed", pinnedSigner.Manager().Run(pinnedSigner.Policy, new SelfUpdatePlan { Manual = true }, false, CancellationToken.None).Outcome);
            Assert.Empty(pinnedSigner.Installer.Launched);

            var mismatchVersion = new Rig(Path.Combine(_work, "e"));
            mismatchVersion.Verifier.Info.ProductVersion = "9.9.9.0";
            Assert.Equal("Failed", mismatchVersion.Manager().Run(mismatchVersion.Policy, new SelfUpdatePlan { Manual = true }, false, CancellationToken.None).Outcome);
        }

        [Fact]
        public void SelfUpdate_Notify_UpToDate_Pinning_Power_And_Failure_Handling()
        {
            // Same version -> UpToDate, nothing downloaded
            var same = new Rig(Path.Combine(_work, "same"), releaseTag: "v1.1.0");
            Assert.Equal("UpToDate", same.Manager().Run(same.Policy, new SelfUpdatePlan { Manual = true }, false, CancellationToken.None).Outcome);
            Assert.Empty(same.Transport.Downloads);

            // 'update --check' only reports
            var notify = new Rig(Path.Combine(_work, "notify"));
            SelfUpdateResult rn = notify.Manager().Run(notify.Policy, new SelfUpdatePlan { Manual = true }, checkOnly: true, CancellationToken.None);
            Assert.Equal("UpdateAvailable", rn.Outcome);
            Assert.Equal("1.2.0", rn.AvailableVersion);
            Assert.Empty(notify.Installer.Launched);
            Assert.Contains(1030, notify.Log.Events);

            // A pinned version reads the manifest of that exact release
            var pinned = new Rig(Path.Combine(_work, "pin"), releaseTag: "v1.1.5");
            pinned.Transport.Texts.Remove($"https://github.com/{WarConstants.DefaultGitHubRepository}/releases/latest/download/WinAutoRepair-update.json");
            pinned.Policy.SelfUpdate.TargetVersion = "1.1.5";
            Assert.Equal("InstallStarted", pinned.Manager().Run(pinned.Policy, new SelfUpdatePlan { Manual = true }, false, CancellationToken.None).Outcome);

            // Low battery defers the update
            var power = new Rig(Path.Combine(_work, "power"));
            power.Inspector.Power = new PowerSnapshot { HasBattery = true, OnAcPower = false, BatteryPercent = 5 };
            SelfUpdateManager pm = power.Manager();
            Assert.Null(power.ReachScheduledWindow(pm));
            Assert.Contains("battery", power.State.GetString("SelfUpdateDeferredReason"));
            power.Inspector.Power.OnAcPower = true;
            Assert.NotNull(pm.Evaluate(power.Policy, maintenanceBusy: false));

            // Self-update turned off and on again later waits for the next window instead of catching up
            var late = new Rig(Path.Combine(_work, "late"));
            SelfUpdateManager lm = late.Manager();
            late.Inspector.UtcNow = new DateTime(2026, 12, 8, 12, 15, 0, DateTimeKind.Local).ToUniversalTime();
            late.Inspector.BootTimeUtc = late.Inspector.UtcNow.AddHours(-3);
            Assert.Null(lm.Evaluate(late.Policy, maintenanceBusy: false)); // baseline
            late.Policy.SelfUpdate.Enabled = false;
            Assert.Null(lm.Evaluate(late.Policy, maintenanceBusy: false));
            late.Inspector.UtcNow = late.Inspector.UtcNow.AddDays(2).AddHours(6);
            late.Policy.SelfUpdate.Enabled = true;
            Assert.Null(lm.Evaluate(late.Policy, maintenanceBusy: false));

            // msiexec failed (1603): the version is marked as failed and a retry is scheduled
            var failing = new Rig(Path.Combine(_work, "fail"));
            SelfUpdateManager fm = failing.Manager();
            Assert.Equal("InstallStarted", fm.Run(failing.Policy, new SelfUpdatePlan { Manual = true }, false, CancellationToken.None).Outcome);
            failing.Installer.Handle.HasExited = true;
            failing.Installer.Handle.ExitCode = 1603;
            fm.Poll();
            Assert.False(fm.IsInstallInProgress(out _));
            Assert.Equal("Failed", failing.State.GetString("SelfUpdateLastResult"));
            Assert.Equal(1, failing.State.GetInt("SelfUpdateFailedCount"));
            Assert.NotNull(failing.State.GetUtcDate("SelfUpdateRetryAfterUtc"));

            // 1618 (another installation in progress) does not count against the version
            var busy = new Rig(Path.Combine(_work, "busy"));
            SelfUpdateManager bm = busy.Manager();
            bm.Run(busy.Policy, new SelfUpdatePlan { Manual = true }, false, CancellationToken.None);
            busy.Installer.Handle.HasExited = true;
            busy.Installer.Handle.ExitCode = 1618;
            bm.Poll();
            Assert.Equal("Deferred", busy.State.GetString("SelfUpdateLastResult"));
            Assert.Equal(0, busy.State.GetInt("SelfUpdateFailedCount"));

            // Network failure: retry in 60 minutes without covering the window
            var offline = new Rig(Path.Combine(_work, "offline"));
            offline.Transport.Texts.Clear();
            SelfUpdateManager om = offline.Manager();
            SelfUpdatePlan op = offline.ReachScheduledWindow(om);
            Assert.Equal("Failed", om.Run(offline.Policy, op, false, CancellationToken.None).Outcome);
            Assert.Equal(1, offline.State.GetInt("SelfUpdateRetryCount"));
            Assert.Null(om.Evaluate(offline.Policy, maintenanceBusy: false));
            offline.Inspector.UtcNow = offline.Inspector.UtcNow.AddMinutes(61);
            Assert.NotNull(om.Evaluate(offline.Policy, maintenanceBusy: false));

            // A console 'update --check' that fails must not clear an installation the service started
            var running = new Rig(Path.Combine(_work, "running"));
            Assert.Equal("InstallStarted", running.Manager().Run(running.Policy, new SelfUpdatePlan { Manual = true }, false, CancellationToken.None).Outcome);
            running.Transport.Texts.Clear();
            SelfUpdateManager console = running.Manager();
            Assert.Equal("Failed", console.Run(running.Policy, new SelfUpdatePlan { Manual = true }, checkOnly: true, CancellationToken.None).Outcome);
            Assert.True(console.IsInstallInProgress(out string stillRunning));
            Assert.Equal("1.2.0", stillRunning);
        }

        [Fact]
        public void SelfUpdate_Reads_The_Release_Manifest_For_Latest_And_Pinned_Versions()
        {
            var rig = new Rig(Path.Combine(_work, "manifest"));
            string repo = WarConstants.DefaultGitHubRepository;
            rig.Transport.Texts[$"https://github.com/{repo}/releases/latest/download/WinAutoRepair-update.json"] =
                "{\"version\":\"1.2.0\",\"url\":\"https://github.com/" + repo + "/releases/download/v1.2.0/WinAutoRepair.msi\",\"sha256\":\"" +
                Rig.Sha(rig.Transport.Package).ToLowerInvariant() + "\"}";

            SelfUpdateResult r = rig.Manager().Run(rig.Policy, new SelfUpdatePlan { Manual = true }, false, CancellationToken.None);
            Assert.Equal("InstallStarted", r.Outcome);
            Assert.Contains("/releases/download/v1.2.0/WinAutoRepair.msi", rig.Transport.Downloads.Single());

            // A manifest with a relative URL, for a pinned version
            var pinned = new Rig(Path.Combine(_work, "manifest-pin"), releaseTag: "v1.1.7");
            pinned.Transport.Texts.Clear();
            pinned.Transport.Texts[$"https://github.com/{repo}/releases/download/v1.1.7/WinAutoRepair-update.json"] =
                "{\"version\":\"1.1.7\",\"url\":\"WinAutoRepair.msi\",\"sha256\":\"" + Rig.Sha(pinned.Transport.Package) + "\"}";
            pinned.Policy.SelfUpdate.TargetVersion = "v1.1.7";
            Assert.Equal("InstallStarted", pinned.Manager().Run(pinned.Policy, new SelfUpdatePlan { Manual = true }, false, CancellationToken.None).Outcome);
            Assert.Equal($"https://github.com/{repo}/releases/download/v1.1.7/WinAutoRepair.msi", pinned.Transport.Downloads.Single());
        }

        // ------------------------------------------------------------------ Versão única e MSI

        [Fact]
        public void WinHttp_Proxy_Strings_Become_A_WebProxy_With_Bypass_Rules()
        {
            Assert.Null(WinHttpProxy.Build(null, null));
            Assert.Null(WinHttpProxy.Build("  ", "<local>"));

            System.Net.WebProxy plain = WinHttpProxy.Build("proxy.contoso.com:8080", "<local>;*.contoso.com;10.*");
            Assert.Equal(new Uri("http://proxy.contoso.com:8080/"), plain.Address);
            Assert.True(plain.BypassProxyOnLocal);
            Assert.True(plain.UseDefaultCredentials);
            Assert.True(plain.IsBypassed(new Uri("https://intranet.contoso.com/pkg/WinAutoRepair.msi")));
            Assert.True(plain.IsBypassed(new Uri("https://10.1.2.3:8443/WinAutoRepair.msi")));
            Assert.False(plain.IsBypassed(new Uri("https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest")));
            Assert.False(plain.IsBypassed(new Uri("https://contoso.com.evil.example/")));

            System.Net.WebProxy perScheme = WinHttpProxy.Build("http=web:80;https=secure:3128", null);
            Assert.Equal(new Uri("http://secure:3128/"), perScheme.Address);
            Assert.Equal(new Uri("http://web:80/"), WinHttpProxy.Build("http=web:80", "").Address);
        }

        [Fact]
        public void Version_Is_Single_Sourced_And_Msi_Uses_It()
        {
            string root = FindRepoRoot();
            string props = File.ReadAllText(Path.Combine(root, "Directory.Build.props"));
            string propVersion = Regex.Match(props, "<WarVersion>([^<]+)</WarVersion>").Groups[1].Value;
            Assert.Equal(WarConstants.Version, propVersion);

            string wxs = File.ReadAllText(Path.Combine(root, "installer", "Package.wxs"));
            Assert.Contains("Version=\"$(var.ProductVersion)\"", wxs);
            Assert.Contains("DelayedAutoStart=\"yes\"", wxs);
            Assert.Contains(WarConstants.MsiUpgradeCode, wxs);
            Assert.DoesNotContain("Codepage=\"65001\"", wxs);

            string detect = File.ReadAllText(Path.Combine(root, "Intune", "Win32App", "Detect-WinAutoRepair.ps1"));
            Assert.Contains("[version]'" + WarConstants.Version + ".0'", detect);
        }
    }
}
