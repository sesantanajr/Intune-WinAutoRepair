using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace WinAutoRepair.Core
{
    /// <summary>
    /// The "Never clean these folders or files" setting of the Disk cleanup policy: full local paths separated by ';'.
    /// A segment may contain '*' and '?'. Environment variables are expanded; the ones that belong to a user
    /// (%USERPROFILE%, %LOCALAPPDATA%, %APPDATA%, %TEMP%, %USERNAME%) apply to every user profile, because the agent runs as SYSTEM.
    /// </summary>
    public sealed class PathExclusions
    {
        public static readonly PathExclusions None = new PathExclusions(new List<string[]>(), new List<string>());

        private static readonly Regex UserVariable = new Regex("%(USERPROFILE|LOCALAPPDATA|APPDATA|TEMP|TMP|USERNAME)%", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex UnknownVariable = new Regex(@"%[^%\\]+%", RegexOptions.CultureInvariant);

        private readonly List<string[]> _rules; // one item per excluded path: its segments, drive first

        private PathExclusions(List<string[]> rules, List<string> rejected)
        {
            _rules = rules;
            Rejected = rejected;
        }

        /// <summary>Entries that are not a full local path. They protect nothing, so the policy reports them.</summary>
        public IReadOnlyList<string> Rejected { get; }

        public static PathExclusions Parse(string raw, IEnumerable<string> userProfiles)
        {
            if (string.IsNullOrWhiteSpace(raw)) return None;
            string[] profiles = (userProfiles ?? Enumerable.Empty<string>()).ToArray();
            var rules = new List<string[]>();
            var rejected = new List<string>();

            foreach (string part in raw.Split(';'))
            {
                string entry = part.Trim().Trim('"').Trim();
                if (entry.Length == 0) continue;

                IEnumerable<string> candidates = UserVariable.IsMatch(entry)
                    ? profiles.Select(p => ExpandForProfile(entry, p)).Concat(MachineTemp(entry))
                    : new[] { entry };
                foreach (string candidate in candidates)
                {
                    string[] segments = ToSegments(candidate);
                    if (segments != null) { rules.Add(segments); continue; }
                    rejected.Add(entry);
                    break;
                }
            }
            return new PathExclusions(rules, rejected);
        }

        /// <summary>True when <paramref name="path"/> is an excluded location or lies inside one.</summary>
        public bool Covers(string path)
        {
            if (_rules.Count == 0) return false;
            string[] p = Split(path);
            return _rules.Any(rule => p.Length >= rule.Length && StartsAlike(p, rule, rule.Length));
        }

        /// <summary>True when <paramref name="folder"/> contains an excluded location, is one, or lies inside one.</summary>
        public bool Touches(string folder)
        {
            if (_rules.Count == 0) return false;
            string[] p = Split(folder);
            return _rules.Any(rule => StartsAlike(p, rule, Math.Min(p.Length, rule.Length)));
        }

        private static bool StartsAlike(string[] path, string[] rule, int count)
        {
            for (int i = 0; i < count; i++)
                if (!Wildcard.IsMatch(path[i], rule[i])) return false;
            return true;
        }

        private static string[] Split(string path)
            => SafeDelete.NormalizeFinalPath(path).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);

        private static string ExpandForProfile(string entry, string profile)
        {
            string root = profile.TrimEnd('\\', '/');
            return UserVariable.Replace(entry, m =>
            {
                switch (m.Groups[1].Value.ToUpperInvariant())
                {
                    case "USERPROFILE": return root;
                    case "LOCALAPPDATA": return root + @"\AppData\Local";
                    case "APPDATA": return root + @"\AppData\Roaming";
                    case "USERNAME": return Path.GetFileName(root);
                    default: return root + @"\AppData\Local\Temp";
                }
            });
        }

        /// <summary>%TEMP% also names the temporary folder of the services: C:\Windows\Temp.</summary>
        private static IEnumerable<string> MachineTemp(string entry)
        {
            string machine = Regex.Replace(entry, "^%(TEMP|TMP)%", @"%SystemRoot%\Temp", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!UserVariable.IsMatch(machine)) yield return machine;
        }

        private static string[] ToSegments(string path)
        {
            string p = Environment.ExpandEnvironmentVariables(path);
            if (UnknownVariable.IsMatch(p)) return null;
            string[] segments = Split(p);
            bool drive = segments.Length > 1 && segments[0].Length == 2 && segments[0][1] == ':' && char.IsLetter(segments[0][0])
                         && !p.StartsWith(@"\\", StringComparison.Ordinal);
            if (!drive) return null;
            for (int i = 1; i < segments.Length; i++)
            {
                if (segments[i].Trim('.').Length == 0 || segments[i].IndexOfAny(new[] { '<', '>', '|', '"', ':' }) >= 0) return null;
            }
            return segments;
        }
    }

    /// <summary>File name matching with '*' and '?', case-insensitive and without the short-name surprises of FindFirstFile.</summary>
    internal static class Wildcard
    {
        public static bool IsMatch(string text, string pattern)
        {
            int t = 0, p = 0, star = -1, resume = 0;
            while (t < text.Length)
            {
                if (p < pattern.Length && pattern[p] == '*') { star = p++; resume = t; }
                else if (p < pattern.Length && (pattern[p] == '?' || char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t]))) { p++; t++; }
                else if (star >= 0) { p = star + 1; t = ++resume; }
                else return false;
            }
            while (p < pattern.Length && pattern[p] == '*') p++;
            return p == pattern.Length;
        }
    }
}
