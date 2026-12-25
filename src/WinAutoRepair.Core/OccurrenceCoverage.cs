using System;

namespace WinAutoRepair.Core
{
    /// <summary>Conversions between UTC and the local time of the device.</summary>
    internal static class DeviceTime
    {
        public static DateTime ToLocal(this ISystemInspector inspector, DateTime utc)
        {
            return DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(utc, DateTimeKind.Utc), inspector.TimeZone), DateTimeKind.Unspecified);
        }

        /// <summary>
        /// A time that daylight saving skips moves forward (02:30 becomes 03:30); a time that it repeats means the second one.
        /// </summary>
        public static DateTime ToUtc(this ISystemInspector inspector, DateTime local)
        {
            DateTime nominal = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
            return DateTime.SpecifyKind(nominal - inspector.TimeZone.GetUtcOffset(nominal), DateTimeKind.Utc);
        }
    }

    /// <summary>A scheduled occurrence that was not handled yet.</summary>
    internal sealed class PendingOccurrence
    {
        /// <summary>The scheduled time on the clock of the device.</summary>
        public DateTime Local { get; set; }
        public DateTime Utc { get; set; }
        /// <summary>The start on this device: the scheduled time plus its random delay.</summary>
        public DateTime DueUtc { get; set; }
    }

    /// <summary>
    /// Remembers the last scheduled occurrence that was handled, for maintenance and for the self-update.
    /// Occurrences are compared by the time they show on the clock ("Wednesday 02:00"), so neither a trip to another time
    /// zone nor daylight saving repeats one.
    /// </summary>
    internal sealed class OccurrenceCoverage
    {
        private static readonly TimeSpan ClockDoubt = TimeSpan.FromDays(1);
        private static readonly TimeSpan ClockTrustedAfter = TimeSpan.FromHours(2);
        private static readonly TimeSpan BetweenRuns = TimeSpan.FromMinutes(10);

        // One pair for both schedules: a maintenance run also delays the self-update
        private const string BusySince = "BusySinceUtc";
        private const string BusyUntil = "BusyUntilUtc";

        private readonly IStateStore _state;
        private readonly ISystemInspector _inspector;
        private readonly string _utcName;
        private readonly string _offsetName;
        private TimeSpan? _doubtSince;

        public OccurrenceCoverage(IStateStore state, ISystemInspector inspector, string utcName, string offsetName)
        {
            _state = state;
            _inspector = inspector;
            _utcName = utcName;
            _offsetName = offsetName;
        }

        /// <summary>Marks an occurrence, and every one before it, as handled.</summary>
        public void Advance(DateTime? occurrenceUtc)
        {
            if (!occurrenceUtc.HasValue) return;
            DateTime? covered = GetCoveredLocal();
            if (!covered.HasValue || _inspector.ToLocal(occurrenceUtc.Value) > covered.Value)
                Set(occurrenceUtc.Value);
        }

        /// <summary>A new schedule starts with its next occurrence: everything until now counts as handled.</summary>
        public void StartFromNow(SchedulePolicy schedule)
        {
            DateTime? last = ScheduleCalculator.GetLastOccurrence(schedule, _inspector.LocalNow);
            if (last.HasValue) Set(_inspector.ToUtc(last.Value));
        }

        /// <summary>
        /// The clock was ahead when the last occurrence was recorded: once the device has been up for a while with the current
        /// clock, the schedule goes on from it. Before that the clock may simply not be corrected yet after a boot, and
        /// accepting it would repeat the last run. Returns the wrong date when it was replaced.
        /// </summary>
        public DateTime? RecoverFromWrongClock(SchedulePolicy schedule)
        {
            DateTime? covered = _state.GetUtcDate(_utcName);
            if (!covered.HasValue || covered.Value - _inspector.UtcNow <= ClockDoubt)
            {
                _doubtSince = null;
                return null;
            }

            TimeSpan uptime = _inspector.Uptime;
            if (!_doubtSince.HasValue || _doubtSince.Value > uptime) _doubtSince = uptime;
            if (uptime - _doubtSince.Value < ClockTrustedAfter) return null;

            _doubtSince = null;
            StartFromNow(schedule);
            return covered;
        }

        /// <summary>The latest occurrence, unless it was already handled.</summary>
        public PendingOccurrence GetPending(SchedulePolicy schedule)
        {
            DateTime? last = ScheduleCalculator.GetLastOccurrence(schedule, _inspector.LocalNow);
            if (!last.HasValue) return null;

            DateTime? covered = GetCoveredLocal();
            if (covered.HasValue && covered.Value >= last.Value) return null;

            DateTime utc = _inspector.ToUtc(last.Value);
            return new PendingOccurrence { Local = last.Value, Utc = utc, DueUtc = utc.AddMinutes(Delay(schedule, last.Value)) };
        }

        /// <summary>
        /// How late the occurrence is. The time that the agent spent on another run does not count: an occurrence that came due
        /// meanwhile was not missed.
        /// </summary>
        public TimeSpan GetLateness(PendingOccurrence occurrence)
        {
            DateTime? since = _state.GetUtcDate(BusySince);
            DateTime? until = _state.GetUtcDate(BusyUntil);
            DateTime now = _inspector.UtcNow;
            bool wasBusy = since <= occurrence.DueUtc && occurrence.DueUtc < until && until <= now;
            return now - (wasBusy ? until.Value : occurrence.DueUtc);
        }

        /// <summary>A run starts. Runs that follow each other at once are one busy time.</summary>
        public void BeginBusy()
        {
            DateTime now = _inspector.UtcNow;
            DateTime? until = _state.GetUtcDate(BusyUntil);
            bool goesOn = until <= now && now - until < BetweenRuns;
            if (!goesOn || !_state.GetUtcDate(BusySince).HasValue) _state.SetUtcDate(BusySince, now);
        }

        public void EndBusy() => _state.SetUtcDate(BusyUntil, _inspector.UtcNow);

        /// <summary>When the next run starts on this device, with its random delay.</summary>
        public DateTime? GetNextStartLocal(SchedulePolicy schedule)
        {
            PendingOccurrence pending = GetPending(schedule);
            if (pending != null && pending.DueUtc > _inspector.UtcNow)
                return _inspector.ToLocal(pending.DueUtc);

            DateTime? next = ScheduleCalculator.GetNextOccurrence(schedule, _inspector.LocalNow);
            return next.HasValue ? _inspector.ToLocal(_inspector.ToUtc(next.Value).AddMinutes(Delay(schedule, next.Value))) : (DateTime?)null;
        }

        /// <summary>What the clock showed for the last handled occurrence (version 1.1.0 only recorded it in UTC).</summary>
        public DateTime? GetCoveredLocal()
        {
            DateTime? covered = _state.GetUtcDate(_utcName);
            if (!covered.HasValue) return null;
            int offset = _state.GetInt(_offsetName, int.MinValue);
            return offset == int.MinValue
                ? _inspector.ToLocal(covered.Value)
                : DateTime.SpecifyKind(covered.Value.AddMinutes(offset), DateTimeKind.Unspecified);
        }

        private void Set(DateTime occurrenceUtc)
        {
            _state.SetInt(_offsetName, (int)(_inspector.ToLocal(occurrenceUtc) - occurrenceUtc).TotalMinutes);
            _state.SetUtcDate(_utcName, occurrenceUtc);
        }

        private int Delay(SchedulePolicy schedule, DateTime occurrenceLocal)
        {
            return ScheduleCalculator.GetDeterministicJitterMinutes(_inspector.MachineName, occurrenceLocal, schedule.EffectiveJitterMinutes);
        }
    }
}
