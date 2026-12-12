using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace WinAutoRepair.Core
{
    public static class ScheduleCalculator
    {
        private static readonly DateTime BiweeklyEpochMonday = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
        private static readonly DateTime IntervalEpoch = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);

        private static readonly IReadOnlyDictionary<DayOfWeek, string> PtWeekdayAbbrev = new Dictionary<DayOfWeek, string>
        {
            [DayOfWeek.Sunday] = "Dom",
            [DayOfWeek.Monday] = "Seg",
            [DayOfWeek.Tuesday] = "Ter",
            [DayOfWeek.Wednesday] = "Qua",
            [DayOfWeek.Thursday] = "Qui",
            [DayOfWeek.Friday] = "Sex",
            [DayOfWeek.Saturday] = "Sáb"
        };

        /// <summary>
        /// Retorna a ocorrência agendada mais recente (em horário local) que seja &lt;= nowLocal.
        /// </summary>
        public static DateTime? GetLastOccurrence(SchedulePolicy schedule, DateTime nowLocal)
        {
            var time = new TimeSpan(schedule.Hour, schedule.Minute, 0);

            switch (schedule.Frequency)
            {
                case ScheduleFrequency.Daily:
                {
                    DateTime candidate = nowLocal.Date.Add(time);
                    if (candidate > nowLocal) candidate = candidate.AddDays(-1);
                    return candidate;
                }

                case ScheduleFrequency.Weekly:
                {
                    IReadOnlyList<DayOfWeek> days = schedule.GetActiveWeekdays();
                    for (int i = 0; i <= 7; i++)
                    {
                        DateTime date = nowLocal.Date.AddDays(-i);
                        if (days.Contains(date.DayOfWeek))
                        {
                            DateTime candidate = date.Add(time);
                            if (candidate <= nowLocal) return candidate;
                        }
                    }
                    return null;
                }

                case ScheduleFrequency.Biweekly:
                {
                    IReadOnlyList<DayOfWeek> days = schedule.GetActiveWeekdays();
                    for (int i = 0; i <= 15; i++)
                    {
                        DateTime date = nowLocal.Date.AddDays(-i);
                        if (IsBiweeklyActiveWeek(date) && days.Contains(date.DayOfWeek))
                        {
                            DateTime candidate = date.Add(time);
                            if (candidate <= nowLocal) return candidate;
                        }
                    }
                    return null;
                }

                case ScheduleFrequency.MonthlyDay:
                {
                    var firstOfMonth = new DateTime(nowLocal.Year, nowLocal.Month, 1);
                    for (int m = 0; m <= 12; m++)
                    {
                        DateTime month = firstOfMonth.AddMonths(-m);
                        int daysInMonth = DateTime.DaysInMonth(month.Year, month.Month);
                        // v2.1: dia exato; quando o mês é mais curto (ex.: 31 em abril, 30 em fevereiro), usa o último dia do mês.
                        int day = Math.Min(Math.Max(1, schedule.DayOfMonth), daysInMonth);
                        DateTime candidate = month.AddDays(day - 1).Add(time);
                        if (candidate <= nowLocal) return candidate;
                    }
                    return null;
                }

                case ScheduleFrequency.MonthlyNthWeekday:
                {
                    IReadOnlyList<DayOfWeek> days = schedule.GetActiveWeekdays();
                    var firstOfMonth = new DateTime(nowLocal.Year, nowLocal.Month, 1);
                    for (int m = 0; m <= 12; m++)
                    {
                        DateTime month = firstOfMonth.AddMonths(-m);
                        List<DateTime> monthCandidates = GetMonthlyNthWeekdayDates(month.Year, month.Month, schedule.MonthlyWeekOrdinal, days)
                            .Select(d => d.Add(time))
                            .Where(c => c <= nowLocal)
                            .OrderByDescending(c => c)
                            .ToList();
                        if (monthCandidates.Count > 0)
                            return monthCandidates[0];
                    }
                    return null;
                }

                case ScheduleFrequency.Interval:
                {
                    // A cada N horas, ancorado em 01/01/2024 no horário Hour:Minute (ancoragem determinística e estável)
                    int hours = Math.Max(1, Math.Min(168, schedule.IntervalHours));
                    DateTime anchor = IntervalEpoch.Add(time);
                    if (nowLocal < anchor) return null;
                    long steps = (long)Math.Floor((nowLocal - anchor).TotalHours / hours);
                    return anchor.AddHours(steps * (double)hours);
                }

                default:
                    return null;
            }
        }

        public static DateTime? GetNextOccurrence(SchedulePolicy schedule, DateTime nowLocal)
        {
            if (schedule.Frequency == ScheduleFrequency.Interval)
            {
                DateTime? last = GetLastOccurrence(schedule, nowLocal);
                int hours = Math.Max(1, Math.Min(168, schedule.IntervalHours));
                return last.HasValue ? last.Value.AddHours(hours) : IntervalEpoch.Add(new TimeSpan(schedule.Hour, schedule.Minute, 0));
            }

            for (int i = 0; i <= 400; i++)
            {
                DateTime probe = nowLocal.Date.AddDays(i).AddHours(23).AddMinutes(59).AddSeconds(59);
                DateTime? occ = GetLastOccurrence(schedule, probe);
                if (occ.HasValue && occ.Value > nowLocal)
                    return occ.Value;
            }
            return null;
        }

        public static int GetDeterministicJitterMinutes(string machineName, DateTime occurrenceLocal, int maxJitterMinutes)
        {
            if (maxJitterMinutes <= 0) return 0;
            string seed = (machineName ?? "HOST").ToUpperInvariant() + "|" + occurrenceLocal.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture);
            string hex = EffectivePolicy.ComputeSha256Hex(seed);
            uint val = uint.Parse(hex.Substring(0, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return (int)(val % (uint)(maxJitterMinutes + 1));
        }

        public static bool IsWithinMaintenanceWindow(MaintenanceWindowPolicy window, DateTime localNow)
        {
            if (window == null || !window.Enabled) return true;
            if (window.StartHour == window.EndHour) return true; // 24h

            int hour = localNow.Hour;
            if (window.StartHour < window.EndHour)
            {
                // Janela diurna: ex. 11h ate 15h => [11:00, 15:00)
                return hour >= window.StartHour && hour < window.EndHour;
            }
            // Janela noturna cruzando meia-noite: ex. 18h ate 07h => >= 18 ou < 7
            return hour >= window.StartHour || hour < window.EndHour;
        }

        public static string DescribeSchedule(SchedulePolicy schedule)
        {
            string time = string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", schedule.Hour, schedule.Minute);
            string daysText = string.Join(", ", schedule.GetActiveWeekdays().Select(d => PtWeekdayAbbrev[d]));
            string baseText;

            switch (schedule.Frequency)
            {
                case ScheduleFrequency.Daily:
                    baseText = $"Diária às {time}";
                    break;
                case ScheduleFrequency.Biweekly:
                    baseText = $"Quinzenal ({daysText}) às {time}";
                    break;
                case ScheduleFrequency.MonthlyDay:
                    baseText = schedule.DayOfMonth >= 29
                        ? $"Mensal (dia {schedule.DayOfMonth} ou último dia do mês) às {time}"
                        : $"Mensal (dia {schedule.DayOfMonth}) às {time}";
                    break;
                case ScheduleFrequency.MonthlyNthWeekday:
                    string ord = schedule.MonthlyWeekOrdinal == 5 ? "Última" : $"{schedule.MonthlyWeekOrdinal}ª";
                    baseText = $"Mensal ({ord} ocorrência: {daysText}) às {time}";
                    break;
                case ScheduleFrequency.Interval:
                    baseText = $"A cada {schedule.IntervalHours} h (âncora {time})";
                    break;
                default:
                    baseText = $"Semanal ({daysText}) às {time}";
                    break;
            }

            if (schedule.RandomJitterMinutes > 0)
                baseText += $", dispersão de até {schedule.RandomJitterMinutes} min";
            return baseText;
        }

        private static bool IsBiweeklyActiveWeek(DateTime date)
        {
            int offsetFromMonday = ((int)date.DayOfWeek + 6) % 7;
            DateTime mondayOfDate = date.Date.AddDays(-offsetFromMonday);
            int totalDays = (int)(mondayOfDate - BiweeklyEpochMonday).TotalDays;
            int weekIndex = totalDays >= 0 ? totalDays / 7 : (totalDays - 6) / 7;
            return Math.Abs(weekIndex % 2) == 0;
        }

        private static IEnumerable<DateTime> GetMonthlyNthWeekdayDates(int year, int month, int ordinal, IReadOnlyList<DayOfWeek> weekdays)
        {
            int daysInMonth = DateTime.DaysInMonth(year, month);
            foreach (DayOfWeek dow in weekdays)
            {
                var matches = new List<DateTime>(5);
                for (int d = 1; d <= daysInMonth; d++)
                {
                    var dt = new DateTime(year, month, d);
                    if (dt.DayOfWeek == dow) matches.Add(dt);
                }
                if (matches.Count == 0) continue;
                if (ordinal >= 5)
                    yield return matches[matches.Count - 1];
                else if (ordinal >= 1 && ordinal <= matches.Count)
                    yield return matches[ordinal - 1];
            }
        }
    }
}
