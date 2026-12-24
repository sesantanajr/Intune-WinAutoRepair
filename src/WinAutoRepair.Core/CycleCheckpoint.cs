using System;
using System.Collections.Generic;
using System.Globalization;

namespace WinAutoRepair.Core
{
    /// <summary>
    /// The finished steps of the running cycle with their results, kept in the state store: a resumed cycle goes on where it
    /// stopped, takes the same decisions and reports all the work.
    /// </summary>
    internal static class CycleCheckpoint
    {
        private const string Steps = "ActiveSteps";
        private const string StepNamesOf110 = "CompletedSteps";

        public static List<StepExecutionResult> Load(IStateStore state)
        {
            var steps = new List<StepExecutionResult>();
            try
            {
                string json = state.GetString(Steps, "");
                if (json.Length > 0 && MiniJson.Parse(json) is List<object> list)
                {
                    foreach (object item in list)
                        if (item is Dictionary<string, object> fields) steps.Add(Read(fields));
                    return steps;
                }
            }
            catch (FormatException) { steps.Clear(); }

            // Version 1.1.0 only wrote the names
            foreach (string name in state.GetString(StepNamesOf110, "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                steps.Add(new StepExecutionResult { StepId = name.Trim(), DisplayName = name.Trim(), Status = "Success" });
            return steps;
        }

        public static void Add(IStateStore state, StepExecutionResult step)
        {
            List<StepExecutionResult> steps = Load(state);
            steps.Add(step);
            state.SetString(Steps, SimpleJson.Serialize(steps.ConvertAll(Write), indented: false));
        }

        public static void Clear(IStateStore state)
        {
            state.DeleteValue(Steps);
            state.DeleteValue(StepNamesOf110);
            state.DeleteValue("CurrentStep");
            state.DeleteValue("ActiveOccurrenceUtc");
            state.DeleteValue("ActiveBootId");
            state.DeleteValue("ActiveBypassSafeguards");
        }

        private static Dictionary<string, object> Write(StepExecutionResult step) => new Dictionary<string, object>
        {
            ["id"] = step.StepId,
            ["name"] = step.DisplayName,
            ["status"] = step.Status,
            ["exit"] = step.ExitCode,
            ["health"] = step.HealthCode,
            ["freed"] = step.FreedBytes,
            ["restart"] = step.RebootRequired,
            ["seconds"] = step.Duration.TotalSeconds,
            ["detail"] = step.Detail
        };

        private static StepExecutionResult Read(Dictionary<string, object> fields)
        {
            string text(string name) => MiniJson.GetString(fields, name) ?? string.Empty;
            double number(string name) => double.TryParse(text(name), NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ? n : 0;
            return new StepExecutionResult
            {
                StepId = text("id"),
                DisplayName = text("name"),
                Status = text("status"),
                ExitCode = (int)number("exit"),
                HealthCode = text("health"),
                FreedBytes = (long)number("freed"),
                RebootRequired = fields.TryGetValue("restart", out object restart) && restart is bool b && b,
                Duration = TimeSpan.FromSeconds(number("seconds")),
                Detail = text("detail")
            };
        }
    }
}
