using System;
using System.Collections.Generic;
using System.Globalization;

namespace WinAutoRepair.Core
{
    /// <summary>One line of the history: a maintenance run or a cleanup for low disk space.</summary>
    public sealed class RunRecord
    {
        public DateTime StartedUtc { get; set; }
        public DateTime EndedUtc { get; set; }
        public string Reason { get; set; }
        public string Mode { get; set; }
        public string Result { get; set; }
        public long FreedBytes { get; set; }
        public bool RestartRequired { get; set; }
        public string Summary { get; set; }
    }

    /// <summary>The last runs, newest first, kept in the state store.</summary>
    public static class RunHistory
    {
        private const string Value = "RunHistory";
        private const int MaxRuns = 10;
        private const int MaxSummaryLength = 300;

        public static List<RunRecord> Load(IStateStore state)
        {
            var runs = new List<RunRecord>();
            try
            {
                string json = state.GetString(Value, "");
                if (json.Length > 0 && MiniJson.Parse(json) is List<object> list)
                {
                    foreach (object item in list)
                        if (item is Dictionary<string, object> fields) runs.Add(Read(fields));
                }
            }
            catch (FormatException) { runs.Clear(); }
            return runs;
        }

        internal static void Add(IStateStore state, RunRecord run)
        {
            if (run.Summary.Length > MaxSummaryLength)
                run.Summary = run.Summary.Substring(0, MaxSummaryLength - 3) + "...";
            List<RunRecord> runs = Load(state);
            runs.Insert(0, run);
            if (runs.Count > MaxRuns) runs.RemoveRange(MaxRuns, runs.Count - MaxRuns);
            state.SetString(Value, SimpleJson.Serialize(runs, indented: false));
        }

        private static RunRecord Read(Dictionary<string, object> fields)
        {
            string text(string name) => MiniJson.GetString(fields, name) ?? string.Empty;
            return new RunRecord
            {
                StartedUtc = FormatUtils.ParseIsoUtc(text("startedUtc")) ?? DateTime.MinValue,
                EndedUtc = FormatUtils.ParseIsoUtc(text("endedUtc")) ?? DateTime.MinValue,
                Reason = text("reason"),
                Mode = text("mode"),
                Result = text("result"),
                FreedBytes = double.TryParse(text("freedBytes"), NumberStyles.Float, CultureInfo.InvariantCulture, out double freed) ? (long)freed : 0,
                RestartRequired = fields.TryGetValue("restartRequired", out object restart) && restart is bool b && b,
                Summary = text("summary")
            };
        }
    }
}
