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
        public DateTime UtcNow { get; set; } = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        public DateTime LocalNow => UtcNow.ToLocalTime();
        public DateTime BootTimeUtc { get; set; } = new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc);
        public string CurrentBootId { get; set; } = "BOOT-1";
        public PowerSnapshot Power { get; set; } = new PowerSnapshot { HasBattery = false, OnAcPower = true, BatteryPercent = 100 };
        public bool Metered { get; set; }
        public long FreeBytes { get; set; } = 40L * 1024 * 1024 * 1024;
        public List<string> PendingReboot { get; set; } = new List<string>();
        public bool UserSignedIn { get; set; }

        public PowerSnapshot GetPowerStatus() => Power;
        public bool IsMeteredNetwork() => Metered;
        public long GetSystemDriveFreeBytes() => FreeBytes;
        public IReadOnlyList<string> GetPendingRebootReasons() => PendingReboot;
        public bool IsInteractiveUserSignedIn() => UserSignedIn;
    }

    public sealed class FakeToolExecutor : IToolExecutor
    {
        public List<string> Calls { get; } = new List<string>();
        public Func<string, CancellationToken, StepExecutionResult> OnDism { get; set; }
        public Func<bool, CancellationToken, StepExecutionResult> OnSfc { get; set; }
        public Func<CancellationToken, StepExecutionResult> OnCleanmgr { get; set; }
        public Func<CancellationToken, StepExecutionResult> OnProfileCleanup { get; set; }
        public int RebootActionsTriggered { get; private set; }

        public StepExecutionResult RunDism(EffectivePolicy policy, string operation, string logDir, CancellationToken ct)
        {
            Calls.Add("DISM:" + operation);
            if (OnDism != null) return OnDism(operation, ct);
            return new StepExecutionResult
            {
                StepId = "DISM_" + operation,
                DisplayName = "DISM " + operation,
                Status = "Success",
                HealthCode = operation == "RestoreHealth" ? "Repaired" : "Healthy",
                Duration = TimeSpan.FromSeconds(5)
            };
        }

        public StepExecutionResult RunSfc(EffectivePolicy policy, bool auditOverride, string logDir, CancellationToken ct)
        {
            Calls.Add(auditOverride ? "SFC:VerifyOnly" : "SFC:" + policy.Sfc.Mode);
            if (OnSfc != null) return OnSfc(auditOverride, ct);
            return new StepExecutionResult
            {
                StepId = "SFC",
                DisplayName = "SFC /scannow",
                Status = "Success",
                HealthCode = "NoViolations",
                Duration = TimeSpan.FromSeconds(4)
            };
        }

        public StepExecutionResult RunCleanmgr(EffectivePolicy policy, CancellationToken ct)
        {
            Calls.Add("Cleanmgr");
            if (OnCleanmgr != null) return OnCleanmgr(ct);
            return new StepExecutionResult
            {
                StepId = "Cleanmgr",
                DisplayName = "Limpeza de Disco (cleanmgr)",
                Status = "Success",
                FreedBytes = 250 * 1024 * 1024L,
                Duration = TimeSpan.FromSeconds(3)
            };
        }

        public StepExecutionResult RunProfileCleanup(EffectivePolicy policy, CancellationToken ct)
        {
            Calls.Add("ProfileCleanup");
            if (OnProfileCleanup != null) return OnProfileCleanup(ct);
            return new StepExecutionResult
            {
                StepId = "ProfileCleanup",
                DisplayName = "Limpeza multiusuário",
                Status = "Success",
                FreedBytes = 120 * 1024 * 1024L,
                Duration = TimeSpan.FromSeconds(1)
            };
        }

        public void HandleRebootPolicy(EffectivePolicy policy, ISystemInspector inspector)
        {
            RebootActionsTriggered++;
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
        public void Admx_And_Both_Admls_Have_100Percent_Parity_With_CSharp_PolicySchema()
        {
            string root = FindRepoRoot();
            string admxPath = Path.Combine(root, "ADMX", "WinAutoRepair.admx");
            Assert.True(new FileInfo(admxPath).Length < 1024 * 1024, "Intune ADMX size limit < 1 MB");

            string admxRaw = File.ReadAllText(admxPath, Encoding.UTF8);
            XDocument admx = XDocument.Parse(admxRaw);

            // Sem dependencias externas (<using>)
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
                        Assert.Fail($"Elemento ADMX inesperado para ingestão Intune: {local}");
                    }
                }
            }

            // Verifica correspondência 1:1 com PolicyLoader.Schema
            var csharpFields = PolicyLoader.Schema.ToDictionary(
                f => $"{f.SubKey}|{f.ValueName}",
                f => f,
                StringComparer.OrdinalIgnoreCase);

            Assert.Equal(admxFields.Count, csharpFields.Count);
            foreach (var kv in admxFields)
            {
                Assert.True(csharpFields.TryGetValue(kv.Key, out PolicySchemaField sf), $"Campo '{kv.Key}' ausente no C# PolicyLoader.Schema");
                Assert.Equal(kv.Value.Type, sf.FieldType);
                if (kv.Value.Min.HasValue)
                {
                    Assert.Equal(kv.Value.Min.Value, sf.MinValue);
                    Assert.Equal(kv.Value.Max.Value, sf.MaxValue);
                }
            }

            // Verifica ambos ADML (en-US e pt-BR) incluindo valores padrao das apresentacoes
            var stringRefs = Regex.Matches(admxRaw, @"\$\(string\.([A-Za-z0-9_]+)\)")
                .Cast<Match>().Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

            foreach (string lang in new[] { "en-US", "pt-BR" })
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

            // Not Configured -> Resilience, DISM, SFC sao habilitados por padrao; Agent e Cleanmgr desligados
            EffectivePolicy defPol = PolicyLoader.Load(store);
            Assert.False(defPol.Agent.Enabled);
            Assert.True(defPol.Resilience.Enabled);
            Assert.True(defPol.Resilience.CatchUpIfOff);
            Assert.True(defPol.Resilience.ResumeOnInterruption);
            Assert.True(defPol.Dism.Enabled);
            Assert.True(defPol.Sfc.Enabled);
            Assert.False(defPol.Cleanmgr.Enabled);

            // Explicitamente Disabled (Enabled = 0) em Resilience, DISM e SFC -> realmente desliga!
            store.Set("Resilience", "Enabled", 0);
            store.Set("DISM", "Enabled", 0);
            store.Set("SFC", "Enabled", 0);
            EffectivePolicy disPol = PolicyLoader.Load(store);
            Assert.False(disPol.Resilience.Enabled);
            Assert.False(disPol.Resilience.CatchUpIfOff);
            Assert.False(disPol.Resilience.ResumeOnInterruption);
            Assert.False(disPol.Dism.Enabled);
            Assert.False(disPol.Sfc.Enabled);

            // Clamping de limites
            store.Set("Schedule", "Configured", 1);
            store.Set("Schedule", "Hour", 99);
            store.Set("Schedule", "Minute", -10);
            EffectivePolicy clamped = PolicyLoader.Load(store);
            Assert.Equal(23, clamped.Schedule.Hour);
            Assert.Equal(0, clamped.Schedule.Minute);
        }

        [Fact]
        public void ScheduleCalculator_Handles_All_5_Frequencies_And_MaintenanceWindows()
        {
            // 1) Daily
            var daily = new SchedulePolicy { Frequency = ScheduleFrequency.Daily, Hour = 2, Minute = 30 };
            Assert.Equal(new DateTime(2026, 12, 7, 2, 30, 0), ScheduleCalculator.GetLastOccurrence(daily, new DateTime(2026, 12, 7, 8, 0, 0)));
            Assert.Equal(new DateTime(2026, 12, 6, 2, 30, 0), ScheduleCalculator.GetLastOccurrence(daily, new DateTime(2026, 12, 7, 1, 0, 0)));

            // 2) Weekly (Seg, Qua, Sex as 02:00)
            var weekly = new SchedulePolicy
            {
                Frequency = ScheduleFrequency.Weekly,
                Hour = 2,
                Monday = true,
                Wednesday = true,
                Friday = true
            };
            // 2026-12-07 e segunda-feira
            Assert.Equal(new DateTime(2026, 12, 7, 2, 0, 0), ScheduleCalculator.GetLastOccurrence(weekly, new DateTime(2026, 12, 7, 9, 0, 0)));
            Assert.Equal(new DateTime(2026, 12, 4, 2, 0, 0), ScheduleCalculator.GetLastOccurrence(weekly, new DateTime(2026, 12, 7, 1, 0, 0)));
            Assert.Equal(new DateTime(2026, 12, 9, 2, 0, 0), ScheduleCalculator.GetNextOccurrence(weekly, new DateTime(2026, 12, 7, 9, 0, 0)));

            // 3) Biweekly (diferencia semanas alternadas)
            var biweekly = new SchedulePolicy { Frequency = ScheduleFrequency.Biweekly, Hour = 3, Wednesday = true };
            DateTime? occ1 = ScheduleCalculator.GetNextOccurrence(biweekly, new DateTime(2026, 12, 1, 0, 0, 0));
            Assert.NotNull(occ1);
            DateTime? occ2 = ScheduleCalculator.GetNextOccurrence(biweekly, occ1.Value.AddMinutes(1));
            Assert.NotNull(occ2);
            Assert.Equal(14, (occ2.Value - occ1.Value).TotalDays);

            // 4) MonthlyDay com clamping de ultimo dia do mes (fevereiro comum 2027 e bissexto 2028)
            var monthlyLast = new SchedulePolicy { Frequency = ScheduleFrequency.MonthlyDay, Hour = 23, DayOfMonth = 31 };
            Assert.Equal(new DateTime(2027, 2, 28, 23, 0, 0), ScheduleCalculator.GetNextOccurrence(monthlyLast, new DateTime(2027, 2, 1, 0, 0, 0)));
            Assert.Equal(new DateTime(2028, 2, 29, 23, 0, 0), ScheduleCalculator.GetNextOccurrence(monthlyLast, new DateTime(2028, 2, 1, 0, 0, 0)));

            // 5) MonthlyNthWeekday: 3a quarta-feira de dezembro de 2026 = 16/12/2026
            var nth = new SchedulePolicy { Frequency = ScheduleFrequency.MonthlyNthWeekday, Hour = 12, Wednesday = true, MonthlyWeekOrdinal = 3 };
            Assert.Equal(new DateTime(2026, 12, 16, 12, 0, 0), ScheduleCalculator.GetNextOccurrence(nth, new DateTime(2026, 12, 1, 0, 0, 0)));

            // MaintenanceWindow noturna (18h ate 07h) e diurna (11h ate 15h)
            var nightWin = new MaintenanceWindowPolicy { Enabled = true, StartHour = 18, EndHour = 7 };
            Assert.True(ScheduleCalculator.IsWithinMaintenanceWindow(nightWin, new DateTime(2026, 12, 7, 22, 0, 0)));
            Assert.True(ScheduleCalculator.IsWithinMaintenanceWindow(nightWin, new DateTime(2026, 12, 7, 5, 30, 0)));
            Assert.False(ScheduleCalculator.IsWithinMaintenanceWindow(nightWin, new DateTime(2026, 12, 7, 10, 0, 0)));

            var dayWin = new MaintenanceWindowPolicy { Enabled = true, StartHour = 11, EndHour = 15 };
            Assert.True(ScheduleCalculator.IsWithinMaintenanceWindow(dayWin, new DateTime(2026, 12, 7, 12, 0, 0)));
            Assert.False(ScheduleCalculator.IsWithinMaintenanceWindow(dayWin, new DateTime(2026, 12, 7, 16, 0, 0)));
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
                    CurrentBootId = "BOOT-100"
                };
                var tools = new FakeToolExecutor();
                var logger = new CmTraceLogger(echoConsole: false);

                var policy = new EffectivePolicy();
                policy.Agent.Enabled = true;
                policy.Schedule.Frequency = ScheduleFrequency.Daily;
                policy.Schedule.Hour = 2;
                policy.Schedule.RandomJitterMinutes = 0;
                policy.Cleanmgr.Enabled = true;
                policy.Logging.CustomLogDirectory = tmpLogs;
                logger.Configure(policy.Logging);

                var orch = new MaintenanceOrchestrator(state, inspector, tools, logger, useGlobalMutex: false);

                // Primeiro sync inicializa o baseline da janela atual; vamos simular que a ultima janela coberta foi 2 dias atras
                Assert.Null(orch.SyncPolicyAndEvaluate(policy));
                state.SetUtcDate("LastCoveredOccurrenceUtc", inspector.UtcNow.AddDays(-2));

                // Maquina estava desligada as 02:00 e ligou as 13:30 (ja passaram 30 min > BootDelayMinutes=5)
                PendingCyclePlan catchUpPlan = orch.SyncPolicyAndEvaluate(policy);
                Assert.NotNull(catchUpPlan);
                Assert.Equal("CatchUp", catchUpPlan.Reason);

                // Simula reinicializacao do sistema NO MEIO do SFC (depois que Cleanmgr e DISM_RestoreHealth ja concluiram!)
                using (var shutdownCts = new CancellationTokenSource())
                {
                    tools.OnSfc = (_, ct) =>
                    {
                        shutdownCts.Cancel(); // Windows inicia desligamento durante o SFC!
                        return new StepExecutionResult { StepId = "SFC", DisplayName = "SFC /scannow", Status = "Interrupted" };
                    };

                    orch.ExecuteCycle(policy, catchUpPlan, shutdownCts.Token);
                }

                // Verifica que o checkpoint salvou Cleanmgr e DISM_RestoreHealth e marcou estado Interrupted
                Assert.Equal("Interrupted", state.GetString("RunState"));
                HashSet<string> savedSteps = state.GetCompletedSteps();
                Assert.Contains("Cleanmgr", savedSteps);
                Assert.Contains("DISM_RestoreHealth", savedSteps);
                Assert.DoesNotContain("SFC_Pass1", savedSteps);

                // Simula proximo boot (BOOT-101)
                tools.Calls.Clear();
                tools.OnSfc = null; // Desta vez o SFC termina normalmente!
                inspector.BootTimeUtc = new DateTime(2026, 12, 7, 14, 10, 0, DateTimeKind.Utc);
                inspector.CurrentBootId = "BOOT-101";

                // 2 minutos apos o boot (< BootDelayMinutes=5): aguarda estabilizacao
                inspector.UtcNow = new DateTime(2026, 12, 7, 14, 12, 0, DateTimeKind.Utc);
                Assert.Null(orch.SyncPolicyAndEvaluate(policy));

                // 6 minutos apos o boot: retoma usando checkpoint!
                inspector.UtcNow = new DateTime(2026, 12, 7, 14, 16, 0, DateTimeKind.Utc);
                PendingCyclePlan resumePlan = orch.SyncPolicyAndEvaluate(policy);
                Assert.NotNull(resumePlan);
                Assert.Equal("Resume", resumePlan.Reason);
                Assert.True(resumePlan.IsResume);
                Assert.Equal(1, resumePlan.ResumeAttemptNumber);

                int rc = orch.ExecuteCycle(policy, resumePlan, CancellationToken.None);
                Assert.Equal(0, rc);

                // Cleanmgr e DISM_RestoreHealth NAO foram repetidos — apenas o SFC pendente rodou!
                Assert.Equal(new[] { "SFC:ScanNow" }, tools.Calls);
                Assert.Equal("Idle", state.GetString("RunState"));
                Assert.Equal("Success", state.GetString("LastRunResult"));

                // Verifica que WinAutoRepair.log (CMTrace com BOM) e WinAutoRepair-Summary.json (sem BOM) foram gerados
                string mainLog = Path.Combine(tmpLogs, WarConstants.MainLogFileName);
                string summaryJson = Path.Combine(tmpLogs, WarConstants.SummaryJsonFileName);
                Assert.True(File.Exists(mainLog));
                Assert.True(File.Exists(summaryJson));

                byte[] logBytes = File.ReadAllBytes(mainLog);
                Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, logBytes.Take(3).ToArray());

                byte[] jsonBytes = File.ReadAllBytes(summaryJson);
                Assert.Equal((byte)'{', jsonBytes[0]);
                using JsonDocument doc = JsonDocument.Parse(jsonBytes);
                Assert.Equal("2.0", doc.RootElement.GetProperty("schemaVersion").GetString());
                Assert.Equal("Resume", doc.RootElement.GetProperty("lastRun").GetProperty("reason").GetString());
            }
            finally
            {
                if (Directory.Exists(tmpLogs)) Directory.Delete(tmpLogs, recursive: true);
            }
        }

        [Fact]
        public void Orchestrator_AntiLoop_Stops_After_MaxResumeAttempts_And_Handles_Adaptive_Escalation()
        {
            string tmpLogs = Path.Combine(Path.GetTempPath(), "war-test2-" + Guid.NewGuid().ToString("N"));
            try
            {
                var state = new InMemoryStateStore();
                var inspector = new FakeSystemInspector();
                var tools = new FakeToolExecutor();
                var logger = new CmTraceLogger(echoConsole: false);
                var policy = new EffectivePolicy();
                policy.Agent.Enabled = true;
                policy.Logging.CustomLogDirectory = tmpLogs;
                logger.Configure(policy.Logging);

                var orch = new MaintenanceOrchestrator(state, inspector, tools, logger, useGlobalMutex: false);

                // 1) Simula ciclo que ja atingiu MaxResumeAttempts = 3
                state.SetString("RunState", "Interrupted");
                state.SetInt("ResumeAttempts", 3);
                state.SetUtcDate("ActiveOccurrenceUtc", inspector.UtcNow.AddHours(-3));

                Assert.Null(orch.SyncPolicyAndEvaluate(policy));
                Assert.Equal("Idle", state.GetString("RunState"));
                Assert.Equal("Interrupted", state.GetString("LastRunResult"));
                Assert.Equal(0, state.GetInt("ResumeAttempts"));

                // 2) Modo AdaptiveSmart: SFC encontra corrupcao nao reparada -> escalona para DISM RestoreHealth + 2a passagem SFC
                policy.Repair.ExecutionOrder = RepairExecutionOrder.AdaptiveSmart;
                int sfcCount = 0;
                tools.OnSfc = (_, _) =>
                {
                    sfcCount++;
                    return new StepExecutionResult
                    {
                        StepId = "SFC",
                        DisplayName = "SFC /scannow",
                        Status = sfcCount == 1 ? "Failed" : "Warning",
                        HealthCode = sfcCount == 1 ? "Unrepaired" : "Repaired"
                    };
                };

                policy.OnDemand.Enabled = true;
                policy.OnDemand.RunToken = "INC-9001";
                PendingCyclePlan onDemand = orch.SyncPolicyAndEvaluate(policy);
                Assert.NotNull(onDemand);
                Assert.Equal("OnDemand", onDemand.Reason);

                orch.ExecuteCycle(policy, onDemand, CancellationToken.None);
                Assert.Equal(new[] { "SFC:ScanNow", "DISM:RestoreHealth", "SFC:ScanNow" }, tools.Calls);
                Assert.Equal("INC-9001", state.GetString("LastProcessedToken"));

                // Mesmo token nao dispara novamente
                Assert.Null(orch.SyncPolicyAndEvaluate(policy));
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
