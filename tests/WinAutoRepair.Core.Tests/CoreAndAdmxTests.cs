using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Linq;
using WinAutoRepair.Core;
using Xunit;

namespace WinAutoRepair.Core.Tests
{
    public sealed class FakeSystemInspector : ISystemInspector
    {
        public string MachineName { get; set; } = "WIN11-ENT-01";
        public string OsVersion { get; set; } = "10.0.26100.2894";
        public DateTime UtcNow { get; set; } = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        public TimeZoneInfo TimeZone { get; set; } = TimeZoneInfo.Local;
        public DateTime LocalNow => TimeZoneInfo.ConvertTimeFromUtc(UtcNow, TimeZone);
        /// <summary>Set it to move the uptime apart from the clock; otherwise it follows <see cref="BootTimeUtc"/>.</summary>
        public TimeSpan Uptime { get => _uptime ?? UtcNow - _bootTimeUtc; set => _uptime = value; }
        public DateTime BootTimeUtc { get => _uptime.HasValue ? UtcNow - _uptime.Value : _bootTimeUtc; set => _bootTimeUtc = value; }
        private TimeSpan? _uptime;
        private DateTime _bootTimeUtc = new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc);
        public string CurrentBootId { get; set; } = "BOOT-1";
        public PowerSnapshot Power { get; set; } = new PowerSnapshot { HasBattery = false, OnAcPower = true, BatteryPercent = 100 };
        public bool Metered { get; set; }
        public long FreeBytes { get; set; } = 40L * 1024 * 1024 * 1024;
        public List<string> PendingReboot { get; set; } = new List<string>();
        public bool UserActive { get; set; }

        public PowerSnapshot GetPowerStatus() => Power;
        public bool IsMeteredNetwork() => Metered;
        public long GetSystemDriveFreeBytes() => FreeBytes;
        public IReadOnlyList<string> GetPendingRebootReasons() => PendingReboot;
        public bool IsUserActive() => UserActive;
    }

    public sealed class FakeToolExecutor : IToolExecutor
    {
        public List<string> Calls { get; } = new List<string>();
        public Func<string, CancellationToken, StepExecutionResult> OnDism { get; set; }
        public Func<bool, CancellationToken, StepExecutionResult> OnSfc { get; set; }
        public Action OnFileCleanup { get; set; }
        public Func<StepExecutionResult> OnCheckDisk { get; set; }

        public StepExecutionResult RunDism(EffectivePolicy policy, string operation, CancellationToken ct)
        {
            Calls.Add("DISM:" + operation);
            if (OnDism != null) return OnDism(operation, ct);
            return new StepExecutionResult
            {
                DisplayName = "DISM " + operation,
                Status = "Success",
                HealthCode = operation == "RestoreHealth" ? "Repaired" : operation == "ScanHealth" ? "Healthy" : "",
                Duration = TimeSpan.FromSeconds(5)
            };
        }

        public StepExecutionResult RunSfc(bool verifyOnly, CancellationToken ct, bool appendLog = false)
        {
            Calls.Add(verifyOnly ? "SFC:VerifyOnly" : "SFC:ScanNow");
            if (OnSfc != null) return OnSfc(verifyOnly, ct);
            return new StepExecutionResult { DisplayName = "SFC", Status = "Success", HealthCode = "NoViolations", Duration = TimeSpan.FromSeconds(4) };
        }

        public StepExecutionResult RunFileCleanup(EffectivePolicy policy, bool dryRun, CancellationToken ct)
        {
            Calls.Add(dryRun ? "FileCleanup:DryRun" : "FileCleanup");
            OnFileCleanup?.Invoke();
            return new StepExecutionResult { DisplayName = "Disk cleanup", Status = "Success", FreedBytes = 120 * 1024 * 1024L };
        }

        public StepExecutionResult RunCleanmgr(EffectivePolicy policy, CancellationToken ct)
        {
            Calls.Add("Cleanmgr");
            return new StepExecutionResult { DisplayName = "Disk Cleanup handlers", Status = "Success", FreedBytes = 250 * 1024 * 1024L };
        }

        public StepExecutionResult RunCheckDisk(CancellationToken ct)
        {
            Calls.Add("CheckDisk");
            if (OnCheckDisk != null) return OnCheckDisk();
            return new StepExecutionResult { DisplayName = "File system check", Status = "Success", HealthCode = "Healthy" };
        }
    }

    public class CoreAndAdmxTests
    {
        private static readonly XNamespace GpNs = "http://schemas.microsoft.com/GroupPolicy/2006/07/PolicyDefinitions";

        private static string FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "WinAutoRepair.sln")))
                dir = dir.Parent;
            Assert.NotNull(dir);
            return dir.FullName;
        }

        [Fact]
        public void Admx_And_EnUs_Adml_Have_100Percent_Parity_With_CSharp_PolicySchema()
        {
            string root = FindRepoRoot();
            string admxPath = Path.Combine(root, "ADMX", "WinAutoRepair.admx");
            Assert.True(new FileInfo(admxPath).Length < 1024 * 1024, "Intune ADMX size limit < 1 MB");

            string admxRaw = File.ReadAllText(admxPath, Encoding.UTF8);
            XDocument admx = XDocument.Parse(admxRaw);

            // No external dependencies (<using>)
            Assert.Empty(admx.Descendants(GpNs + "using"));
            Assert.DoesNotContain("windows:SUPPORTED", admxRaw, StringComparison.OrdinalIgnoreCase);

            var admxFields = new Dictionary<string, (string Type, int? Min, int? Max)>(StringComparer.OrdinalIgnoreCase);
            const string policyRootPrefix = @"Software\Policies\WinAutoRepair";

            foreach (XElement pol in admx.Descendants(GpNs + "policy"))
            {
                Assert.Equal("Machine", (string)pol.Attribute("class"));
                string key = (string)pol.Attribute("key");
                Assert.StartsWith(policyRootPrefix, key, StringComparison.OrdinalIgnoreCase);
                string relKey = key.Substring(policyRootPrefix.Length).TrimStart('\\');

                string valName = (string)pol.Attribute("valueName");
                Assert.False(string.IsNullOrWhiteSpace(valName), $"Policy {pol.Attribute("name")} should declare explicit valueName");
                admxFields[$"{relKey}|{valName}"] = ("Bool", null, null);

                XElement els = pol.Element(GpNs + "elements");
                if (els == null) continue;
                foreach (XElement el in els.Elements())
                {
                    string elSubKey = (string)el.Attribute("key") != null
                        ? ((string)el.Attribute("key")).Substring(policyRootPrefix.Length).TrimStart('\\')
                        : relKey;
                    string evName = (string)el.Attribute("valueName");
                    string local = el.Name.LocalName;

                    if (local == "boolean")
                    {
                        admxFields[$"{elSubKey}|{evName}"] = ("Bool", null, null);
                    }
                    else if (local == "decimal")
                    {
                        int min = int.Parse((string)el.Attribute("minValue"), CultureInfo.InvariantCulture);
                        int max = int.Parse((string)el.Attribute("maxValue"), CultureInfo.InvariantCulture);
                        admxFields[$"{elSubKey}|{evName}"] = ("Int", min, max);
                    }
                    else if (local == "enum")
                    {
                        var vals = el.Elements(GpNs + "item")
                            .Select(i => int.Parse((string)i.Element(GpNs + "value").Element(GpNs + "decimal").Attribute("value"), CultureInfo.InvariantCulture))
                            .ToList();
                        admxFields[$"{elSubKey}|{evName}"] = ("Int", vals.Min(), vals.Max());
                    }
                    else if (local == "text")
                    {
                        admxFields[$"{elSubKey}|{evName}"] = ("String", null, null);
                    }
                    else
                    {
                        Assert.Fail($"Unexpected ADMX element for Intune ingestion: {local}");
                    }
                }
            }

            // 1:1 match with PolicyLoader.Schema
            var csharpFields = PolicyLoader.Schema.ToDictionary(
                f => $"{f.SubKey}|{f.ValueName}",
                f => f,
                StringComparer.OrdinalIgnoreCase);

            Assert.Equal(admxFields.Count, csharpFields.Count);
            foreach (var kv in admxFields)
            {
                Assert.True(csharpFields.TryGetValue(kv.Key, out PolicySchemaField sf), $"Field '{kv.Key}' missing from PolicyLoader.Schema");
                Assert.Equal(kv.Value.Type, sf.FieldType);
                if (kv.Value.Min.HasValue)
                {
                    Assert.Equal(kv.Value.Min.Value, sf.MinValue);
                    Assert.Equal(kv.Value.Max.Value, sf.MaxValue);
                }
            }

            // English-only ADMX/ADML
            Assert.Equal(new[] { "en-US" }, Directory.GetDirectories(Path.Combine(root, "ADMX")).Select(Path.GetFileName).ToArray());
            var stringRefs = Regex.Matches(admxRaw, @"\$\(string\.([A-Za-z0-9_]+)\)")
                .Cast<Match>().Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

            foreach (string lang in new[] { "en-US" })
            {
                string admlPath = Path.Combine(root, "ADMX", lang, "WinAutoRepair.adml");
                string admlRaw = File.ReadAllText(admlPath, Encoding.UTF8);
                Assert.DoesNotContain("<comboBox", admlRaw, StringComparison.OrdinalIgnoreCase);

                XDocument adml = XDocument.Parse(admlRaw);
                var strings = adml.Descendants(GpNs + "string")
                    .ToDictionary(s => (string)s.Attribute("id"), s => s.Value, StringComparer.Ordinal);

                Assert.Equal(stringRefs, strings.Keys.ToHashSet(StringComparer.Ordinal));
                Assert.All(strings.Values, v => Assert.False(string.IsNullOrWhiteSpace(v)));

                var presentations = adml.Descendants(GpNs + "presentation")
                    .ToDictionary(p => (string)p.Attribute("id"), p => p, StringComparer.Ordinal);

                foreach (XElement pol in admx.Descendants(GpNs + "policy"))
                {
                    XElement els = pol.Element(GpNs + "elements");
                    if (els == null) continue;

                    string presRef = Regex.Match((string)pol.Attribute("presentation"), @"\$\(presentation\.([^)]+)\)").Groups[1].Value;
                    Assert.True(presentations.TryGetValue(presRef, out XElement presEl));

                    string relKey = ((string)pol.Attribute("key")).Substring(policyRootPrefix.Length).TrimStart('\\');
                    var controls = presEl.Elements().Where(c => c.Attribute("refId") != null)
                        .ToDictionary(c => (string)c.Attribute("refId"), c => c);

                    foreach (XElement el in els.Elements())
                    {
                        string id = (string)el.Attribute("id");
                        string vName = (string)el.Attribute("valueName");
                        Assert.True(controls.TryGetValue(id, out XElement ctl));
                        PolicySchemaField sf = csharpFields[$"{relKey}|{vName}"];

                        switch (ctl.Name.LocalName)
                        {
                            case "checkBox":
                                bool defBool = string.Equals((string)ctl.Attribute("defaultChecked"), "true", StringComparison.OrdinalIgnoreCase);
                                Assert.Equal((bool)sf.DefaultValue, defBool);
                                break;
                            case "decimalTextBox":
                                int defInt = int.Parse((string)ctl.Attribute("defaultValue"), CultureInfo.InvariantCulture);
                                Assert.Equal((int)sf.DefaultValue, defInt);
                                break;
                            case "dropdownList":
                                int idx = int.Parse((string)ctl.Attribute("defaultItem"), CultureInfo.InvariantCulture);
                                List<XElement> items = el.Elements(GpNs + "item").ToList();
                                int enumVal = int.Parse((string)items[idx].Element(GpNs + "value").Element(GpNs + "decimal").Attribute("value"), CultureInfo.InvariantCulture);
                                Assert.Equal((int)sf.DefaultValue, enumVal);
                                break;
                        }
                    }
                }
            }
        }

        [Fact]
        public void PolicyLoader_Distinguishes_NotConfigured_Enabled_And_Disabled()
        {
            var store = new DictionaryPolicyValueProvider();

            // Not configured: maintenance off, safe cleanup groups on, big groups off, battery-friendly safeguards
            EffectivePolicy def = PolicyLoader.Load(store);
            Assert.False(def.Agent.Enabled);
            Assert.Equal(AgentOperationMode.Full, def.Agent.OperationMode);
            Assert.True(def.Schedule.CatchUpIfMissed);
            Assert.Equal(new[] { CleanupGroup.TempFiles, CleanupGroup.BrowserCaches, CleanupGroup.WindowsUpdateFiles, CleanupGroup.ErrorReportsAndLogs, CleanupGroup.SystemCaches, CleanupGroup.RecycleBin },
                def.Cleanup.EnabledGroups());
            Assert.False(def.Safeguards.RequireAcPower);
            Assert.Equal(20, def.Safeguards.MinBatteryPercent);
            Assert.False(def.SelfUpdate.Enabled);
            Assert.False(def.UninstallProtection.IsActive);

            // Cleanup policy enabled with explicit choices
            store.Set("Cleanup", "Configured", 1);
            store.Set("Cleanup", "BrowserCaches", 0);
            store.Set("Cleanup", "PreviousWindowsInstallation", 1);
            store.Set("Cleanup", "RecycleBinMinAgeDays", 999);
            store.Set("Cleanup", "MinFileAgeDays", -4);
            EffectivePolicy c = PolicyLoader.Load(store);
            Assert.False(c.Cleanup.BrowserCaches);
            Assert.True(c.Cleanup.PreviousWindowsInstallation);
            Assert.Equal(365, c.Cleanup.RecycleBinMinAgeDays);
            Assert.Equal(0, c.Cleanup.MinFileAgeDays);

            // Values under a policy that is Disabled/Not configured are ignored
            store.Set("Cleanup", "Configured", 0);
            Assert.True(PolicyLoader.Load(store).Cleanup.BrowserCaches);

            // Clamping
            store.Set("Schedule", "Configured", 1);
            store.Set("Schedule", "Hour", 99);
            store.Set("Schedule", "Minute", -10);
            store.Set("Schedule", "CatchUpIfMissed", 0);
            EffectivePolicy clamped = PolicyLoader.Load(store);
            Assert.Equal(23, clamped.Schedule.Hour);
            Assert.Equal(0, clamped.Schedule.Minute);
            Assert.False(clamped.Schedule.CatchUpIfMissed);
        }

        [Fact]
        public void ScheduleCalculator_Handles_All_Frequencies()
        {
            var daily = new SchedulePolicy { Frequency = ScheduleFrequency.Daily, Hour = 2, Minute = 30 };
            Assert.Equal(new DateTime(2026, 12, 7, 2, 30, 0), ScheduleCalculator.GetLastOccurrence(daily, new DateTime(2026, 12, 7, 8, 0, 0)));
            Assert.Equal(new DateTime(2026, 12, 6, 2, 30, 0), ScheduleCalculator.GetLastOccurrence(daily, new DateTime(2026, 12, 7, 1, 0, 0)));

            // Weekly Mon/Wed/Fri 02:00 (2026-12-07 is a Monday)
            var weekly = new SchedulePolicy { Frequency = ScheduleFrequency.Weekly, Hour = 2, Monday = true, Wednesday = true, Friday = true };
            Assert.Equal(new DateTime(2026, 12, 7, 2, 0, 0), ScheduleCalculator.GetLastOccurrence(weekly, new DateTime(2026, 12, 7, 9, 0, 0)));
            Assert.Equal(new DateTime(2026, 12, 4, 2, 0, 0), ScheduleCalculator.GetLastOccurrence(weekly, new DateTime(2026, 12, 7, 1, 0, 0)));
            Assert.Equal(new DateTime(2026, 12, 9, 2, 0, 0), ScheduleCalculator.GetNextOccurrence(weekly, new DateTime(2026, 12, 7, 9, 0, 0)));

            var biweekly = new SchedulePolicy { Frequency = ScheduleFrequency.Biweekly, Hour = 3, Wednesday = true };
            DateTime? occ1 = ScheduleCalculator.GetNextOccurrence(biweekly, new DateTime(2026, 12, 1, 0, 0, 0));
            DateTime? occ2 = ScheduleCalculator.GetNextOccurrence(biweekly, occ1.Value.AddMinutes(1));
            Assert.Equal(14, (occ2.Value - occ1.Value).TotalDays);

            var monthlyLast = new SchedulePolicy { Frequency = ScheduleFrequency.MonthlyDay, Hour = 23, DayOfMonth = 31 };
            Assert.Equal(new DateTime(2027, 2, 28, 23, 0, 0), ScheduleCalculator.GetNextOccurrence(monthlyLast, new DateTime(2027, 2, 1, 0, 0, 0)));
            Assert.Equal(new DateTime(2028, 2, 29, 23, 0, 0), ScheduleCalculator.GetNextOccurrence(monthlyLast, new DateTime(2028, 2, 1, 0, 0, 0)));

            // 3rd Wednesday of December 2026 = 16th
            var nth = new SchedulePolicy { Frequency = ScheduleFrequency.MonthlyNthWeekday, Hour = 12, Wednesday = true, MonthlyWeekOrdinal = 3 };
            Assert.Equal(new DateTime(2026, 12, 16, 12, 0, 0), ScheduleCalculator.GetNextOccurrence(nth, new DateTime(2026, 12, 1, 0, 0, 0)));

            Assert.Equal("Monthly (3rd Wed) at 12:00, random delay up to 30 min", ScheduleCalculator.DescribeSchedule(nth));
            Assert.Equal("Weekly (Tue) at 12:00, random delay up to 120 min", ScheduleCalculator.DescribeSchedule(SelfUpdateDefaults.CreateSchedule()));
        }

        [Fact]
        public void Orchestrator_Recovers_PoweredOff_CatchUp_And_Resumes_From_Step_Checkpoint_After_Reboot()
        {
            string tmpLogs = Path.Combine(Path.GetTempPath(), "war-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var state = new InMemoryStateStore();
                var inspector = new FakeSystemInspector
                {
                    UtcNow = new DateTime(2026, 12, 7, 14, 0, 0, DateTimeKind.Utc),
                    BootTimeUtc = new DateTime(2026, 12, 7, 13, 30, 0, DateTimeKind.Utc),
                    CurrentBootId = "B100"
                };
                var tools = new FakeToolExecutor();
                var logger = new CmTraceLogger(echoConsole: false, logDirectory: tmpLogs);
                logger.Configure(verbose: true);

                var policy = new EffectivePolicy();
                policy.Agent.Enabled = true;
                policy.Schedule.Frequency = ScheduleFrequency.Daily;
                policy.Schedule.Hour = 2;
                policy.Schedule.RandomJitterMinutes = 0;

                var orch = new MaintenanceOrchestrator(state, inspector, tools, logger, useGlobalMutex: false);
                orch.StatusExtension = (report, p) => { report.SelfUpdateEnabled = true; report.SelfUpdateSource = "GitHub owner/repo (latest release)"; };

                // First sync sets the baseline; then pretend the last covered occurrence was two days ago
                Assert.Null(orch.SyncPolicyAndEvaluate(policy));
                state.SetUtcDate("LastCoveredOccurrenceUtc", inspector.UtcNow.AddDays(-2));

                // Device was off at 02:00 and booted at 13:30 (30 min > 5 min boot delay)
                PendingCyclePlan catchUpPlan = orch.SyncPolicyAndEvaluate(policy);
                Assert.NotNull(catchUpPlan);
                Assert.Equal("CatchUp", catchUpPlan.Reason);

                // Windows shuts down during SFC, after cleanup and DISM finished
                using (var shutdownCts = new CancellationTokenSource())
                {
                    tools.OnSfc = (_, ct) =>
                    {
                        shutdownCts.Cancel();
                        return new StepExecutionResult { DisplayName = "SFC", Status = "Interrupted" };
                    };
                    orch.ExecuteCycle(policy, catchUpPlan, shutdownCts.Token);
                }
                Assert.Equal(new[] { "FileCleanup", "Cleanmgr", "DISM:RestoreHealth", "SFC:ScanNow" }, tools.Calls);

                Assert.Equal("Interrupted", state.GetString("RunState"));
                List<string> saved = CycleCheckpoint.Load(state).ConvertAll(s => s.StepId);
                Assert.Contains("FileCleanup", saved);
                Assert.Contains("Cleanmgr", saved);
                Assert.Contains("DISM_RestoreHealth", saved);
                Assert.DoesNotContain("SFC_Pass1", saved);

                // Next boot
                tools.Calls.Clear();
                tools.OnSfc = null;
                inspector.BootTimeUtc = new DateTime(2026, 12, 7, 14, 10, 0, DateTimeKind.Utc);
                inspector.CurrentBootId = "B101";

                inspector.UtcNow = new DateTime(2026, 12, 7, 14, 12, 0, DateTimeKind.Utc); // inside the boot delay
                Assert.Null(orch.SyncPolicyAndEvaluate(policy));

                inspector.UtcNow = new DateTime(2026, 12, 7, 14, 16, 0, DateTimeKind.Utc);
                PendingCyclePlan resumePlan = orch.SyncPolicyAndEvaluate(policy);
                Assert.NotNull(resumePlan);
                Assert.Equal("Resume", resumePlan.Reason);
                Assert.Equal(1, resumePlan.ResumeAttemptNumber);

                Assert.Equal(0, orch.ExecuteCycle(policy, resumePlan, CancellationToken.None));

                // Completed steps are not repeated; the component store cleanup runs once (first time)
                Assert.Equal(new[] { "SFC:ScanNow", "DISM:StartComponentCleanup" }, tools.Calls);
                Assert.Equal("Idle", state.GetString("RunState"));
                Assert.Equal("Success", state.GetString("LastRunResult"));

                string mainLog = Path.Combine(tmpLogs, WarConstants.MainLogFileName);
                string summaryJson = Path.Combine(tmpLogs, WarConstants.SummaryJsonFileName);
                Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, File.ReadAllBytes(mainLog).Take(3).ToArray());
                byte[] jsonBytes = File.ReadAllBytes(summaryJson);
                Assert.Equal((byte)'{', jsonBytes[0]);
                using JsonDocument doc = JsonDocument.Parse(jsonBytes);
                Assert.Equal("1.1", doc.RootElement.GetProperty("schemaVersion").GetString());
                Assert.Equal("10.0.26100.2894", doc.RootElement.GetProperty("osVersion").GetString());
                JsonElement status = doc.RootElement.GetProperty("status");
                Assert.True(status.GetProperty("selfUpdateEnabled").GetBoolean());
                Assert.Equal("GitHub owner/repo (latest release)", status.GetProperty("selfUpdateSource").GetString());
                Assert.Equal("Resume", doc.RootElement.GetProperty("lastRun").GetProperty("reason").GetString());

                // The component store cleanup respects its 7-day interval
                tools.Calls.Clear();
                state.SetInt("PendingServiceTrigger", 1);
                PendingCyclePlan trig = orch.SyncPolicyAndEvaluate(policy);
                Assert.Equal("ServiceTrigger", trig.Reason);
                orch.ExecuteCycle(policy, trig, CancellationToken.None);
                Assert.Equal(new[] { "FileCleanup", "Cleanmgr", "DISM:RestoreHealth", "SFC:ScanNow" }, tools.Calls);
            }
            finally
            {
                if (Directory.Exists(tmpLogs)) Directory.Delete(tmpLogs, recursive: true);
            }
        }

        [Fact]
        public void Orchestrator_Resumes_A_Forced_Run_Still_Forced()
        {
            string tmpLogs = Path.Combine(Path.GetTempPath(), "war-test-force-" + Guid.NewGuid().ToString("N"));
            try
            {
                var state = new InMemoryStateStore();
                var inspector = new FakeSystemInspector();
                var tools = new FakeToolExecutor();
                var logger = new CmTraceLogger(echoConsole: false, logDirectory: tmpLogs);
                logger.Configure(verbose: false);
                var policy = new EffectivePolicy();
                policy.Agent.Enabled = true;
                var orch = new MaintenanceOrchestrator(state, inspector, tools, logger, useGlobalMutex: false);

                // A forced repair records the flag with its checkpoint
                int seen = -1;
                tools.OnDism = (op, _) => { seen = state.GetInt("ActiveBypassSafeguards", -1); return new StepExecutionResult { DisplayName = "DISM " + op, Status = "Success" }; };
                orch.ExecuteCycle(policy, new PendingCyclePlan { Reason = "OnDemand", EffectiveMode = AgentOperationMode.RepairOnly, BypassSafeguards = true }, CancellationToken.None);
                Assert.Equal(1, seen);
                Assert.Equal(-1, state.GetInt("ActiveBypassSafeguards", -1)); // cleared with the checkpoint

                // Interrupted mid-DISM: the resume keeps the bypass, so a leftover pending restart does not defer it
                state.SetString("RunState", "Interrupted");
                state.SetInt("ActiveMode", (int)AgentOperationMode.RepairOnly);
                state.SetInt("ActiveBypassSafeguards", 1);
                inspector.BootTimeUtc = inspector.UtcNow.AddHours(-2);
                inspector.PendingReboot.Add("CBS");
                PendingCyclePlan resume = orch.SyncPolicyAndEvaluate(policy);
                Assert.Equal("Resume", resume.Reason);
                Assert.True(resume.BypassSafeguards);
                tools.Calls.Clear();
                tools.OnDism = null;
                orch.ExecuteCycle(policy, resume, CancellationToken.None);
                Assert.Equal(new[] { "DISM:RestoreHealth", "SFC:ScanNow" }, tools.Calls);

                // A scheduled run interrupted the same way is not forced
                state.SetString("RunState", "Interrupted");
                state.SetInt("ActiveMode", (int)AgentOperationMode.RepairOnly);
                state.SetInt("ActiveBypassSafeguards", 0);
                Assert.False(orch.SyncPolicyAndEvaluate(policy).BypassSafeguards);

                // Ctrl+C in 'WinAutoRepair.exe run --force' ends the cycle: the service has nothing to resume
                state.SetString("RunState", "Idle");
                inspector.PendingReboot.Clear();
                using (var ctrlC = new CancellationTokenSource())
                {
                    tools.OnDism = (op, _) => { ctrlC.Cancel(); return new StepExecutionResult { DisplayName = "DISM " + op, Status = "Interrupted" }; };
                    int code = orch.ExecuteCycle(policy, new PendingCyclePlan { Reason = "Manual", EffectiveMode = AgentOperationMode.RepairOnly, BypassSafeguards = true, FromConsole = true }, ctrlC.Token);
                    Assert.Equal(1223, code);
                }
                Assert.Equal("Idle", state.GetString("RunState"));
                Assert.Equal("Cancelled", state.GetString("LastRunResult"));
                Assert.Equal(-1, state.GetInt("ActiveBypassSafeguards", -1));
                inspector.BootTimeUtc = inspector.UtcNow.AddMinutes(-30);
                policy.Agent.Enabled = false;
                Assert.Null(orch.SyncPolicyAndEvaluate(policy));
            }
            finally
            {
                try { Directory.Delete(tmpLogs, true); } catch { }
            }
        }

        [Fact]
        public void Enabling_Maintenance_Waits_For_The_Next_Occurrence()
        {
            string tmpLogs = Path.Combine(Path.GetTempPath(), "war-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var state = new InMemoryStateStore();
                var inspector = new FakeSystemInspector { CurrentBootId = "B1" };
                inspector.UtcNow = new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Local).ToUniversalTime(); // Thursday
                inspector.BootTimeUtc = inspector.UtcNow.AddHours(-3);
                var logger = new CmTraceLogger(echoConsole: false, logDirectory: tmpLogs);
                logger.Configure(verbose: true);
                var orch = new MaintenanceOrchestrator(state, inspector, new FakeToolExecutor(), logger, useGlobalMutex: false);

                var policy = new EffectivePolicy();
                policy.Schedule.Frequency = ScheduleFrequency.Weekly;
                policy.Schedule.Wednesday = true;
                policy.Schedule.Hour = 2;
                policy.Schedule.Minute = 0;
                policy.Schedule.RandomJitterMinutes = 0;

                // Installed with the policy off, turned on the next day: last Wednesday is not caught up
                Assert.Null(orch.SyncPolicyAndEvaluate(policy));

                // The sync time is written at most every 5 minutes, but always when the policy changes
                DateTime firstSync = state.GetUtcDate("LastPolicySyncUtc").Value;
                inspector.UtcNow = inspector.UtcNow.AddSeconds(30);
                Assert.Null(orch.SyncPolicyAndEvaluate(policy));
                Assert.Equal(firstSync, state.GetUtcDate("LastPolicySyncUtc").Value);
                policy.Agent.VerboseLogging = !policy.Agent.VerboseLogging;
                inspector.UtcNow = inspector.UtcNow.AddSeconds(30);
                Assert.Null(orch.SyncPolicyAndEvaluate(policy));
                Assert.Equal(inspector.UtcNow, state.GetUtcDate("LastPolicySyncUtc").Value);

                inspector.UtcNow = inspector.UtcNow.AddDays(1);
                policy.Agent.Enabled = true;
                Assert.Null(orch.SyncPolicyAndEvaluate(policy));

                // The first run is the next Wednesday at 02:00
                inspector.UtcNow = new DateTime(2026, 12, 16, 2, 10, 0, DateTimeKind.Local).ToUniversalTime();
                PendingCyclePlan plan = orch.SyncPolicyAndEvaluate(policy);
                Assert.NotNull(plan);
                Assert.Equal("Scheduled", plan.Reason);
            }
            finally
            {
                try { Directory.Delete(tmpLogs, true); } catch { }
            }
        }

        [Fact]
        public void Random_Delay_Fits_The_Interval_And_Empty_Weekdays_Fall_Back_To_The_Default_Day()
        {
            var interval = new SchedulePolicy { Frequency = ScheduleFrequency.Interval, IntervalHours = 1, RandomJitterMinutes = 240 };
            Assert.Equal(30, interval.EffectiveJitterMinutes);
            interval.IntervalHours = 24;
            Assert.Equal(240, interval.EffectiveJitterMinutes);
            var weekly = new SchedulePolicy { Frequency = ScheduleFrequency.Weekly, IntervalHours = 1, RandomJitterMinutes = 240 };
            Assert.Equal(240, weekly.EffectiveJitterMinutes);

            var maintenance = new SchedulePolicy { Wednesday = false };
            Assert.Equal(new[] { DayOfWeek.Wednesday }, maintenance.GetActiveWeekdays());
            SchedulePolicy update = SelfUpdateDefaults.CreateSchedule();
            update.Tuesday = false;
            Assert.Equal(new[] { DayOfWeek.Tuesday }, update.GetActiveWeekdays());
        }

        [Fact]
        public void Orchestrator_AntiLoop_SfcSecondPass_Modes_Metered_And_PendingReboot()
        {
            string tmpLogs = Path.Combine(Path.GetTempPath(), "war-test2-" + Guid.NewGuid().ToString("N"));
            try
            {
                var state = new InMemoryStateStore();
                var inspector = new FakeSystemInspector();
                var tools = new FakeToolExecutor();
                var logger = new CmTraceLogger(echoConsole: false, logDirectory: tmpLogs);
                logger.Configure(verbose: false);
                var policy = new EffectivePolicy();
                policy.Agent.Enabled = true;
                var orch = new MaintenanceOrchestrator(state, inspector, tools, logger, useGlobalMutex: false);

                // 1) A cycle that already used its 3 resume attempts is closed, not retried
                state.SetString("RunState", "Interrupted");
                state.SetInt("ResumeAttempts", 3);
                state.SetUtcDate("ActiveOccurrenceUtc", inspector.UtcNow.AddHours(-3));
                Assert.Null(orch.SyncPolicyAndEvaluate(policy));
                Assert.Equal("Idle", state.GetString("RunState"));
                Assert.Equal("Interrupted", state.GetString("LastRunResult"));
                Assert.Equal(0, state.GetInt("ResumeAttempts"));

                // 2) On-demand repair only: SFC pass 1 cannot repair everything -> pass 2 after DISM fixes it
                int sfcCount = 0;
                tools.OnSfc = (_, _) =>
                {
                    sfcCount++;
                    return new StepExecutionResult { DisplayName = "SFC", Status = sfcCount == 1 ? "Failed" : "Success", HealthCode = sfcCount == 1 ? "Unrepaired" : "NoViolations" };
                };
                policy.OnDemand.Enabled = true;
                policy.OnDemand.RunToken = "INC-9001";
                policy.OnDemand.Scope = AgentOperationMode.RepairOnly;
                PendingCyclePlan onDemand = orch.SyncPolicyAndEvaluate(policy);
                Assert.Equal("OnDemand", onDemand.Reason);
                Assert.Equal(0, orch.ExecuteCycle(policy, onDemand, CancellationToken.None));
                Assert.Equal(new[] { "DISM:RestoreHealth", "SFC:ScanNow", "SFC:ScanNow" }, tools.Calls);
                Assert.Equal("Warning", state.GetString("LastRunResult"));
                Assert.Equal("INC-9001", state.GetString("LastProcessedToken"));
                Assert.Null(orch.SyncPolicyAndEvaluate(policy)); // same token never runs twice

                // 3) Audit: estimate + ScanHealth + verifyonly, nothing deleted
                tools.Calls.Clear();
                tools.OnSfc = null;
                orch.ExecuteCycle(policy, new PendingCyclePlan { Reason = "Manual", EffectiveMode = AgentOperationMode.AuditOnly }, CancellationToken.None);
                Assert.Equal(new[] { "FileCleanup:DryRun", "DISM:ScanHealth", "SFC:VerifyOnly" }, tools.Calls);

                // 4) Metered network without a local source: ScanHealth only
                tools.Calls.Clear();
                inspector.Metered = true;
                orch.ExecuteCycle(policy, new PendingCyclePlan { Reason = "Manual", EffectiveMode = AgentOperationMode.RepairOnly }, CancellationToken.None);
                Assert.Equal(new[] { "DISM:ScanHealth", "SFC:ScanNow" }, tools.Calls);

                // ...but a configured repair source is used even on a metered network
                tools.Calls.Clear();
                policy.Repair.RepairSource = @"WIM:\\srv\share\install.wim:3";
                orch.ExecuteCycle(policy, new PendingCyclePlan { Reason = "Manual", EffectiveMode = AgentOperationMode.RepairOnly }, CancellationToken.None);
                Assert.Equal(new[] { "DISM:RestoreHealth", "SFC:ScanNow" }, tools.Calls);

                // 5) Pending restart: repair deferred, cleanup still runs; after the restart the repair runs
                tools.Calls.Clear();
                inspector.Metered = false;
                inspector.PendingReboot.Add("CBS");
                orch.ExecuteCycle(policy, new PendingCyclePlan { Reason = "Manual", EffectiveMode = AgentOperationMode.Full }, CancellationToken.None);
                Assert.Equal(new[] { "FileCleanup", "Cleanmgr" }, tools.Calls);
                Assert.NotNull(state.GetUtcDate("DeferredRepairSinceUtc"));

                inspector.PendingReboot.Clear();
                inspector.CurrentBootId = "BOOT-2";
                inspector.BootTimeUtc = inspector.UtcNow.AddMinutes(1);
                inspector.UtcNow = inspector.UtcNow.AddMinutes(10);
                PendingCyclePlan after = orch.SyncPolicyAndEvaluate(policy);
                Assert.Equal("DeferredReboot", after.Reason);
                Assert.Equal(AgentOperationMode.RepairOnly, after.EffectiveMode);

                // 6) Battery below minimum: deferred with a stable reason, nothing runs
                tools.Calls.Clear();
                inspector.Power = new PowerSnapshot { HasBattery = true, OnAcPower = false, BatteryPercent = 9 };
                orch.ExecuteCycle(policy, new PendingCyclePlan { Reason = "Manual" }, CancellationToken.None);
                Assert.Empty(tools.Calls);
                Assert.EndsWith("battery below the 20% minimum", state.GetString("LastDeferredReason"));
            }
            finally
            {
                if (Directory.Exists(tmpLogs)) Directory.Delete(tmpLogs, recursive: true);
            }
        }

        [Fact]
        public void SfcDecoder_And_Classifier_Handle_Utf16_DismProgress_And_Multilingual_Cbs()
        {
            string sfcUtf16 = "\r\nBeginning system scan.\r\nVerification 15% complete.\rVerification 100% complete.\r\nWindows Resource Protection did not find any integrity violations.\r\n";
            IReadOnlyList<string> decodedSfc = ProcessOutputDecoder.DecodeToolOutput(Encoding.Unicode.GetBytes(sfcUtf16));
            Assert.Contains("Windows Resource Protection did not find any integrity violations.", decodedSfc);
            Assert.DoesNotContain(decodedSfc, l => l.Contains('%'));

            string dismAscii = "Deployment Image Servicing and Management tool\r\n[====  42.0%  ]\r[===========100.0%===========]\r\nThe restore operation completed successfully.\r\n";
            IReadOnlyList<string> decodedDism = ProcessOutputDecoder.DecodeToolOutput(Encoding.ASCII.GetBytes(dismAscii));
            Assert.Contains("The restore operation completed successfully.", decodedDism);
            Assert.DoesNotContain(decodedDism, l => l.Contains("[="));

            Assert.Equal("NoViolations", SfcClassifier.Classify(new[] { "A Proteção de Recursos do Windows não encontrou nenhuma violação de integridade." }, Array.Empty<string>()));
            Assert.Equal("Repaired", SfcClassifier.Classify(new[] { "..." }, new[] { "2026-12-07 Info CSI [SR] Repairing corrupted file x.dll" }));
            Assert.Equal("Unrepaired", SfcClassifier.Classify(new[] { "..." }, new[] { "2026-12-07 Info CSI [SR] Cannot repair corrupted file y.dll" }));
        }

        [Fact]
        public void Uninstall_Password_Is_Read_Literally_From_The_Command_Line()
        {
            const string exe = "\"C:\\Program Files\\WinAutoRepair\\WinAutoRepair.exe\" ";
            Assert.Equal(@"pass\", UninstallGuard.ReadPasswordArgument(exe + "uninstall-check \"pass\\\"", "uninstall-check"));
            Assert.Equal("a\"b c", UninstallGuard.ReadPasswordArgument(exe + "uninstall-check \"a\"b c\"", "uninstall-check"));
            Assert.Equal("x y", UninstallGuard.ReadPasswordArgument(exe + "uninstall-check --password \"x y\"", "uninstall-check"));
            Assert.Equal("", UninstallGuard.ReadPasswordArgument(exe + "uninstall-check \"\"", "uninstall-check"));
            Assert.Equal("", UninstallGuard.ReadPasswordArgument(exe + "uninstall-check", "uninstall-check"));
            Assert.Equal("plain", UninstallGuard.ReadPasswordArgument(exe + "uninstall-check plain", "uninstall-check"));
        }

        [Fact]
        public void DismClassifier_Reads_The_Cbs_Summary_For_RestoreHealth()
        {
            string[] done = { "[==========================100.0%==========================]", "The restore operation completed successfully." };
            Assert.Equal("Healthy", DismClassifier.Classify(done, new[] { "Total Detected Corruption:\t0", "Total Repaired Corruption:\t0" }));
            Assert.Equal("Repaired", DismClassifier.Classify(done, new[] { "Total Detected Corruption:\t2", "Total Repaired Corruption:\t2" }));
            Assert.Equal("Unrepaired", DismClassifier.Classify(done, new[] { "Total Detected Corruption:\t3", "Total Repaired Corruption:\t1" }));
            Assert.Equal("Completed", DismClassifier.Classify(done, new string[0]));
            Assert.Equal("Healthy", DismClassifier.Classify(new[] { "No component store corruption detected." }));
            Assert.Equal("Repairable", DismClassifier.Classify(new[] { "The component store is repairable." }));
            Assert.Equal("NonRepairable", DismClassifier.Classify(new[] { "The component store cannot be repaired." }));
        }

        [Fact]
        public void The_Agent_Is_One_Program_That_Runs_Natively_On_X64_And_On_Arm64()
        {
            string agent = Path.Combine(FindRepoRoot(), "src", "WinAutoRepair.Agent");
            XElement project = XDocument.Load(Path.Combine(agent, "WinAutoRepair.Agent.csproj")).Root;
            string Setting(string name) => project.Descendants(name).Select(e => e.Value).SingleOrDefault();

            // Code for any processor, and never 32-bit: a 32-bit process would see other folders and registry keys
            Assert.Equal("AnyCPU", Setting("PlatformTarget"));
            Assert.Equal("false", Setting("Prefer32Bit"));

            // Windows on Arm runs such a program as emulated x64 unless its manifest says that it also supports arm64
            XDocument manifest = XDocument.Load(Path.Combine(agent, Setting("ApplicationManifest") ?? "missing.manifest"));
            XNamespace settings = "http://schemas.microsoft.com/SMI/2024/WindowsSettings";
            Assert.Equal("amd64 arm64", manifest.Descendants(settings + "supportedArchitectures").Single().Value);
            // Without this, Windows may guess from the file name that the program is an installer and ask for elevation
            XNamespace v3 = "urn:schemas-microsoft-com:asm.v3";
            Assert.Equal("asInvoker", manifest.Descendants(v3 + "requestedExecutionLevel").Single().Attribute("level").Value);
        }

        [Fact]
        public void Intune_Scripts_Are_Pure_Ascii_And_Match_Compliance_Rules()
        {
            string root = FindRepoRoot();
            foreach (string scriptPath in Directory.GetFiles(Path.Combine(root, "Intune"), "*.ps1", SearchOption.AllDirectories))
            {
                byte[] bytes = File.ReadAllBytes(scriptPath);
                Assert.All(bytes, b => Assert.True(b <= 127, $"Non-ASCII byte in {Path.GetFileName(scriptPath)}"));
            }

            string rulesJson = File.ReadAllText(Path.Combine(root, "Intune", "Compliance", "WinAutoRepair-ComplianceRules.json"), Encoding.UTF8);
            string discoverPs1 = File.ReadAllText(Path.Combine(root, "Intune", "Compliance", "Discover-WinAutoRepairCompliance.ps1"), Encoding.UTF8);
            using JsonDocument doc = JsonDocument.Parse(rulesJson);
            JsonElement rules = doc.RootElement.GetProperty("Rules");
            Assert.Equal(4, rules.GetArrayLength());
            foreach (JsonElement rule in rules.EnumerateArray())
            {
                string setting = rule.GetProperty("SettingName").GetString();
                Assert.Contains(setting, discoverPs1, StringComparison.Ordinal);
            }
        }
    }
}
