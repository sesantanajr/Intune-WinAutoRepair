using System;

namespace WinAutoRepair.Core
{
    /// <summary>
    /// Group Policy and Intune write a policy value by value, and may remove all of it first when they apply it again. A policy
    /// read in between looks like another one, so a policy only counts after it stayed the same for a while.
    /// </summary>
    internal sealed class PolicySettler
    {
        private static readonly TimeSpan QuietTime = TimeSpan.FromSeconds(10);

        private readonly Func<TimeSpan> _clock;
        private string _settled;
        private string _seen;
        private TimeSpan _seenAt;

        public PolicySettler(string settledFingerprint, Func<TimeSpan> clock)
        {
            _settled = settledFingerprint;
            _clock = clock;
        }

        /// <returns>The time still to wait, or zero when the policy can be used.</returns>
        public TimeSpan TimeLeft(EffectivePolicy policy)
        {
            string fingerprint = policy.GetPolicyFingerprint();
            if (fingerprint != _settled)
            {
                TimeSpan now = _clock();
                if (fingerprint != _seen)
                {
                    _seen = fingerprint;
                    _seenAt = now;
                }
                TimeSpan left = _seenAt + QuietTime - now;
                if (left > TimeSpan.Zero) return left;
                _settled = fingerprint;
            }
            _seen = null;
            return TimeSpan.Zero;
        }
    }
}
