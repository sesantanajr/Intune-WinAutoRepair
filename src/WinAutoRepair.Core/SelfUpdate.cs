using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace WinAutoRepair.Core
{
    // ======================================================================================
    //  Agent self-update (WinAutoRepair.msi) controlled by ADMX policy (Intune/GPO)
    //
    //  Flow: own schedule (schedule values in the SelfUpdate key) -> power/network safeguards -> resolve
    //  the source (GitHub Releases, HTTPS URL/JSON manifest or UNC file share) -> download to
    //  %ProgramData%\WinAutoRepair\Updates (ACL: SYSTEM/Administrators only) -> validate SHA-256
    //  and/or Authenticode signature -> validate the MSI ProductName/UpgradeCode/ProductVersion -> msiexec /qn.
    //  The MSI stops the service, performs the MajorUpgrade and starts it again; the new version
    //  confirms the result in ReconcileAfterStart() (events 1030-1034 in the Application log).
    // ======================================================================================

    public sealed class UpdateCandidate
    {
        public string Version { get; set; }          // null when only known after downloading the MSI (direct URL/UNC)
        public string PackageLocation { get; set; }  // https:// URL or local/UNC path of the .msi
        public string ExpectedSha256 { get; set; }   // from SHA256SUMS.txt / .sha256 / manifest (uppercase hex) or null
        public string Origin { get; set; }           // description for logs
    }

    public sealed class MsiPackageInfo
    {
        public string ProductName { get; set; }
        public string ProductVersion { get; set; }
        public string ProductCode { get; set; }
        public string UpgradeCode { get; set; }
    }

    public sealed class SignatureInfo
    {
        public bool IsValid { get; set; }
        public string Thumbprint { get; set; }
        public string Subject { get; set; }
        public string Error { get; set; }
    }

    public interface IUpdateTransport
    {
        string GetText(string url, string proxyUrl, CancellationToken ct);
        void DownloadFile(string location, string destinationPath, string proxyUrl, long maxBytes, CancellationToken ct);
        /// <summary>Reads a sibling file (e.g. SHA256SUMS.txt) next to the package; null if it does not exist.</summary>
        string TryReadSiblingText(string packageLocation, string siblingName, string proxyUrl, CancellationToken ct);
    }

    public interface IUpdatePackageVerifier
    {
        MsiPackageInfo ReadMsi(string msiPath);
        SignatureInfo VerifySignature(string filePath);
    }

    public interface IInstallHandle
    {
        bool HasExited { get; }
        int ExitCode { get; }
    }

    public interface IUpdateInstaller
    {
        void PrepareSecureDirectory(string directory);
        IInstallHandle LaunchInstall(string msiPath, string msiLogPath);
    }

    public sealed class SelfUpdatePlan
    {
        public string Reason { get; set; } // Scheduled, CatchUp, Manual
        public DateTime? OccurrenceUtc { get; set; }
        public bool Manual { get; set; }
    }

    public sealed class SelfUpdateResult
    {
        public string Outcome { get; set; } = "None"; // UpToDate, UpdateAvailable, InstallStarted, Skipped, Deferred, Failed
        public string Detail { get; set; } = string.Empty;
        public string CurrentVersion { get; set; }
        public string AvailableVersion { get; set; }
        public string Source { get; set; }
    }

    public static class UpdateVersion
    {
        /// <summary>Accepts "2.1.0", "v2.1.0", "2.1.0.0", "v2.2.0-beta.1" (suffix ignored).</summary>
        public static bool TryParse(string text, out Version version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string t = text.Trim();
            if (t.StartsWith("v", StringComparison.OrdinalIgnoreCase)) t = t.Substring(1);
            int cut = t.IndexOfAny(new[] { '-', '+', ' ' });
            if (cut > 0) t = t.Substring(0, cut);
            if (!Version.TryParse(t, out Version v)) return false;
            version = new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
            return true;
        }

        public static int Compare(string a, string b)
        {
            TryParse(a, out Version va);
            TryParse(b, out Version vb);
            return (va ?? new Version(0, 0, 0, 0)).CompareTo(vb ?? new Version(0, 0, 0, 0));
        }

        public static string Normalize(string text)
        {
            return TryParse(text, out Version v)
                ? (v.Revision > 0 ? v.ToString(4) : v.ToString(3))
                : (text ?? string.Empty).Trim();
        }
    }

    public static class ChecksumFile
    {
        private static readonly Regex HexSha256 = new Regex("^[0-9A-Fa-f]{64}$", RegexOptions.CultureInvariant);

        /// <summary>
        /// Reads "sha256sum" formats ("HASH  name" / "HASH *name") and .sha256 files containing only the hash.
        /// Returns the hash (uppercase hex) of the requested file, or null.
        /// </summary>
        public static string FindHash(string content, string fileName)
        {
            if (string.IsNullOrWhiteSpace(content)) return null;
            string single = null;
            int hashLines = 0;
            foreach (string rawLine in content.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.Trim().TrimStart('﻿');
                if (line.Length < 64 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                string hash = line.Substring(0, 64);
                if (!HexSha256.IsMatch(hash)) continue;
                hashLines++;
                string rest = line.Substring(64).Trim().TrimStart('*').Trim();
                if (rest.Length == 0) { single = hash; continue; }
                if (string.Equals(Path.GetFileName(rest.Replace('/', '\\')), fileName, StringComparison.OrdinalIgnoreCase))
                    return hash.ToUpperInvariant();
            }
            return hashLines == 1 && single != null ? single.ToUpperInvariant() : null;
        }

        public static string ComputeFileSha256(string path)
        {
            using (var sha = SHA256.Create())
            using (FileStream fs = File.OpenRead(path))
            {
                byte[] h = sha.ComputeHash(fs);
                var sb = new StringBuilder(64);
                foreach (byte b in h) sb.Append(b.ToString("X2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        public static bool IsValidSha256(string hex)
        {
            return !string.IsNullOrEmpty(hex) && HexSha256.IsMatch(hex);
        }
    }

    /// <summary>Resolves which MSI package to install according to the self-update policy.</summary>
    public static class UpdateFeedResolver
    {
        private static readonly Regex RepoPattern = new Regex(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$", RegexOptions.CultureInvariant);

        public static UpdateCandidate Resolve(SelfUpdatePolicy policy, IUpdateTransport transport, CancellationToken ct)
        {
            switch (policy.SourceType)
            {
                case SelfUpdateSourceType.HttpsUrl:
                    return ResolveHttps(policy, transport, ct);
                case SelfUpdateSourceType.FileShare:
                    return ResolveFileShare(policy, transport, ct);
                default:
                    return ResolveGitHub(policy, transport, ct);
            }
        }

        public static string GetGitHubRepository(SelfUpdatePolicy policy)
        {
            string src = (policy.Source ?? string.Empty).Trim();
            if (src.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
                src = src.Substring("https://github.com/".Length).Trim('/');
            if (src.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                src = src.Substring(0, src.Length - 4);
            return RepoPattern.IsMatch(src) ? src : WarConstants.DefaultGitHubRepository;
        }

        private static UpdateCandidate ResolveGitHub(SelfUpdatePolicy policy, IUpdateTransport transport, CancellationToken ct)
        {
            string repo = GetGitHubRepository(policy);

            // 1) Manifest published as a release asset (github.com/.../releases/latest/download/...):
            //    does NOT consume the anonymous GitHub API quota of 60 req/h per IP — essential for fleets behind NAT.
            if (policy.Channel != SelfUpdateChannel.Prerelease || !string.IsNullOrWhiteSpace(policy.TargetVersion))
            {
                var paths = new List<string>();
                if (string.IsNullOrWhiteSpace(policy.TargetVersion))
                {
                    paths.Add("latest/download");
                }
                else
                {
                    string v = UpdateVersion.Normalize(policy.TargetVersion);
                    paths.Add("download/v" + v);
                    paths.Add("download/" + v);
                }

                foreach (string path in paths)
                {
                    string manifestUrl = $"https://github.com/{repo}/releases/{path}/{WarConstants.UpdateManifestAssetName}";
                    string text = TryGetText(transport, manifestUrl, policy.ProxyUrl, ct);
                    if (text == null) continue;
                    UpdateCandidate fromManifest = ParseManifest(text, manifestUrl);
                    fromManifest.Origin = $"GitHub {repo} (v{fromManifest.Version})";
                    return fromManifest;
                }
            }

            // 2) Fallback: Releases API (prereleases or older releases without a manifest)
            string api = "https://api.github.com/repos/" + repo + "/releases";
            object release;

            if (!string.IsNullOrWhiteSpace(policy.TargetVersion))
            {
                string v = UpdateVersion.Normalize(policy.TargetVersion);
                release = TryGetJson(transport, api + "/tags/v" + v, policy.ProxyUrl, ct)
                          ?? TryGetJson(transport, api + "/tags/" + v, policy.ProxyUrl, ct);
                if (release == null)
                    throw new InvalidOperationException($"Pinned version {v} not found in the Releases of {repo}.");
            }
            else if (policy.Channel == SelfUpdateChannel.Prerelease)
            {
                object list = MiniJson.Parse(transport.GetText(api + "?per_page=20", policy.ProxyUrl, ct));
                release = (list as List<object> ?? new List<object>())
                    .Where(r => !MiniJson.GetBool(r, "draft") && FindAsset(r, WarConstants.MsiAssetName) != null)
                    .OrderByDescending(r => UpdateVersion.TryParse(MiniJson.GetString(r, "tag_name"), out Version rv) ? rv : new Version(0, 0))
                    .FirstOrDefault();
                if (release == null)
                    throw new InvalidOperationException($"No release containing {WarConstants.MsiAssetName} found in {repo}.");
            }
            else
            {
                release = MiniJson.Parse(transport.GetText(api + "/latest", policy.ProxyUrl, ct));
            }

            string tag = MiniJson.GetString(release, "tag_name");
            if (!UpdateVersion.TryParse(tag, out _))
                throw new InvalidOperationException($"Invalid release tag in {repo}: '{tag}'.");

            string msiUrl = FindAsset(release, WarConstants.MsiAssetName);
            if (string.IsNullOrEmpty(msiUrl))
                throw new InvalidOperationException($"Release {tag} of {repo} does not contain the asset {WarConstants.MsiAssetName}.");

            string sumsUrl = FindAsset(release, WarConstants.ChecksumAssetName);
            string expected = null;
            if (!string.IsNullOrEmpty(sumsUrl))
                expected = ChecksumFile.FindHash(transport.GetText(sumsUrl, policy.ProxyUrl, ct), WarConstants.MsiAssetName);

            return new UpdateCandidate
            {
                Version = UpdateVersion.Normalize(tag),
                PackageLocation = msiUrl,
                ExpectedSha256 = expected,
                Origin = $"GitHub {repo} ({tag})"
            };
        }

        private static UpdateCandidate ResolveHttps(SelfUpdatePolicy policy, IUpdateTransport transport, CancellationToken ct)
        {
            string url = (policy.Source ?? string.Empty).Trim();
            EnsureHttps(url);

            string pathOnly = new Uri(url).AbsolutePath;
            if (pathOnly.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                UpdateCandidate fromManifest = ParseManifest(transport.GetText(url, policy.ProxyUrl, ct), url);
                fromManifest.Origin = "manifest " + url;
                return fromManifest;
            }

            return new UpdateCandidate
            {
                Version = null,
                PackageLocation = url,
                ExpectedSha256 = FindSiblingHash(url, transport, policy.ProxyUrl, ct),
                Origin = "URL " + url
            };
        }

        private static UpdateCandidate ResolveFileShare(SelfUpdatePolicy policy, IUpdateTransport transport, CancellationToken ct)
        {
            string path = Environment.ExpandEnvironmentVariables((policy.Source ?? string.Empty).Trim());
            if (string.IsNullOrEmpty(path) || !(path.StartsWith(@"\\", StringComparison.Ordinal) || Path.IsPathRooted(path)))
                throw new InvalidOperationException("Invalid file share source: provide a UNC path (\\\\server\\share\\WinAutoRepair.msi) or a folder.");
            if (!path.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
                path = Path.Combine(path, WarConstants.MsiAssetName);

            return new UpdateCandidate
            {
                Version = null,
                PackageLocation = path,
                ExpectedSha256 = FindSiblingHash(path, transport, policy.ProxyUrl, ct),
                Origin = "file share " + path
            };
        }

        /// <summary>
        /// Update manifest: { "version": "2.1.1", "url": "https://.../WinAutoRepair.msi", "sha256": "&lt;64 hex&gt;" }.
        /// "url" may be relative to the manifest itself.
        /// </summary>
        public static UpdateCandidate ParseManifest(string json, string manifestUrl)
        {
            object manifest = MiniJson.Parse(json);
            string version = MiniJson.GetString(manifest, "version");
            string pkgUrl = MiniJson.GetString(manifest, "url");
            string sha = (MiniJson.GetString(manifest, "sha256") ?? string.Empty).Trim().ToUpperInvariant();
            if (!UpdateVersion.TryParse(version, out _))
                throw new InvalidOperationException("Update manifest has no valid 'version'.");
            if (string.IsNullOrWhiteSpace(pkgUrl))
                throw new InvalidOperationException("Update manifest has no 'url'.");
            pkgUrl = new Uri(new Uri(manifestUrl), pkgUrl).ToString();
            EnsureHttps(pkgUrl);
            return new UpdateCandidate
            {
                Version = UpdateVersion.Normalize(version),
                PackageLocation = pkgUrl,
                ExpectedSha256 = ChecksumFile.IsValidSha256(sha) ? sha : null,
                Origin = "manifest " + manifestUrl
            };
        }

        private static string TryGetText(IUpdateTransport transport, string url, string proxy, CancellationToken ct)
        {
            try { return transport.GetText(url, proxy, ct); }
            catch (OperationCanceledException) { throw; }
            catch { return null; }
        }

        private static string FindSiblingHash(string location, IUpdateTransport transport, string proxy, CancellationToken ct)
        {
            string fileName = Path.GetFileName(location.Replace('/', '\\'));
            string sums = transport.TryReadSiblingText(location, WarConstants.ChecksumAssetName, proxy, ct);
            string hash = ChecksumFile.FindHash(sums, fileName);
            if (hash != null) return hash;
            string single = transport.TryReadSiblingText(location, fileName + ".sha256", proxy, ct);
            return ChecksumFile.FindHash(single, fileName);
        }

        private static object TryGetJson(IUpdateTransport transport, string url, string proxy, CancellationToken ct)
        {
            try { return MiniJson.Parse(transport.GetText(url, proxy, ct)); }
            catch (OperationCanceledException) { throw; }
            catch { return null; }
        }

        private static string FindAsset(object release, string name)
        {
            List<object> assets = MiniJson.GetArray(release, "assets");
            if (assets == null) return null;
            foreach (object a in assets)
            {
                if (string.Equals(MiniJson.GetString(a, "name"), name, StringComparison.OrdinalIgnoreCase))
                    return MiniJson.GetString(a, "browser_download_url");
            }
            return null;
        }

        public static void EnsureHttps(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri u) || !string.Equals(u.Scheme, "https", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Only HTTPS URLs are accepted for updates (received: '{url}').");
        }
    }

    public sealed class SelfUpdateManager
    {
        private const string K_Fingerprint = "SelfUpdateScheduleFingerprint";
        private const string K_Covered = "SelfUpdateLastCoveredUtc";
        private const string K_LastCheck = "SelfUpdateLastCheckUtc";
        private const string K_LastResult = "SelfUpdateLastResult";
        private const string K_LastDetail = "SelfUpdateLastDetail";
        private const string K_Available = "SelfUpdateAvailableVersion";
        private const string K_InProgress = "SelfUpdateInProgressVersion";
        private const string K_InProgressSince = "SelfUpdateInProgressSinceUtc";
        private const string K_FromVersion = "SelfUpdateFromVersion";
        private const string K_FailedVersion = "SelfUpdateFailedVersion";
        private const string K_FailedCount = "SelfUpdateFailedCount";
        private const string K_RetryAfter = "SelfUpdateRetryAfterUtc";
        private const string K_RetryCount = "SelfUpdateRetryCount";
        private const string K_Deferred = "SelfUpdateDeferredReason";
        public const string K_ManualRequest = "SelfUpdateManualRequest";

        private static readonly TimeSpan InstallWatchdog = TimeSpan.FromMinutes(45);
        private static readonly TimeSpan RetryBackoff = TimeSpan.FromMinutes(60);
        private const int MaxTransientRetries = 3;
        private const int MaxFailuresPerVersion = 2;

        private readonly IStateStore _state;
        private readonly ISystemInspector _inspector;
        private readonly IWarLogger _log;
        private readonly IUpdateTransport _transport;
        private readonly IUpdatePackageVerifier _verifier;
        private readonly IUpdateInstaller _installer;
        private readonly string _workRoot;
        private IInstallHandle _activeInstall;

        public string CurrentVersion { get; }

        public SelfUpdateManager(
            IStateStore state,
            ISystemInspector inspector,
            IWarLogger log,
            IUpdateTransport transport,
            IUpdatePackageVerifier verifier,
            IUpdateInstaller installer,
            string workRoot = null,
            string currentVersion = null)
        {
            _state = state;
            _inspector = inspector;
            _log = log;
            _transport = transport;
            _verifier = verifier;
            _installer = installer;
            _workRoot = workRoot ?? Environment.ExpandEnvironmentVariables(WarConstants.ProductDataDir);
            CurrentVersion = currentVersion ?? WarConstants.Version;
        }

        public static void RequestManualRun(IStateStore state)
        {
            state.SetInt(K_ManualRequest, 1);
        }

        /// <summary>Called at service start: confirms (or fails) an update triggered by the previous version.</summary>
        public void ReconcileAfterStart()
        {
            string target = _state.GetString(K_InProgress, "");
            if (string.IsNullOrEmpty(target)) return;

            string from = _state.GetString(K_FromVersion, "?");
            if (UpdateVersion.Compare(CurrentVersion, target) >= 0)
            {
                string msg = $"Self-update completed: {from} -> {CurrentVersion}.";
                _log.Write("SelfUpdate", msg);
                _log.WriteEvent(1031, "WinAutoRepair: " + msg, EventLogEntryType.Information);
                SetResult("Updated", msg);
                _state.DeleteValue(K_FailedVersion);
                _state.DeleteValue(K_FailedCount);
                _state.DeleteValue(K_Available);
                ClearInProgress();
                CleanupDownloads();
                return;
            }

            FailInstall(target, ReadMsiexecStatus() ?? "the service restarted on the previous version (Windows Installer rolled back the installation)");
        }

        /// <summary>Monitors the msiexec process started by this instance (e.g. 1618 = another installation in progress).</summary>
        public void Poll()
        {
            string target = _state.GetString(K_InProgress, "");
            if (string.IsNullOrEmpty(target)) { _activeInstall = null; return; }

            if (_activeInstall != null && _activeInstall.HasExited)
            {
                int code = _activeInstall.ExitCode;
                _activeInstall = null;
                if (code == 1618)
                {
                    // Another MSI installation in progress (Windows Update, Intune...): retry later without penalizing the version
                    _log.Write("SelfUpdate", "Windows Installer busy (1618). Retrying self-update in 30 minutes.", WarLogSeverity.Warning);
                    _state.SetUtcDate(K_RetryAfter, _inspector.UtcNow.AddMinutes(30));
                    SetResult("Deferred", "Windows Installer busy with another installation (1618).");
                    ClearInProgress();
                    return;
                }
                if (code != 0 && code != 3010 && code != 1641)
                {
                    FailInstall(target, $"msiexec exited with code {code}");
                    return;
                }
            }

            DateTime? since = _state.GetUtcDate(K_InProgressSince);
            if (since.HasValue && _inspector.UtcNow - since.Value > InstallWatchdog)
                FailInstall(target, "45-minute timeout without confirmation of the new version");
        }

        public bool IsInstallInProgress(out string targetVersion)
        {
            targetVersion = _state.GetString(K_InProgress, "");
            return !string.IsNullOrEmpty(targetVersion);
        }

        public SelfUpdatePlan Evaluate(EffectivePolicy policy, bool maintenanceBusy)
        {
            if (IsInstallInProgress(out _)) return null;

            DateTime utcNow = _inspector.UtcNow;
            DateTime localNow = _inspector.LocalNow;

            if (_state.GetInt(K_ManualRequest, 0) == 1)
                return maintenanceBusy ? null : new SelfUpdatePlan { Reason = "Manual", Manual = true };

            SelfUpdatePolicy su = policy.SelfUpdate;
            if (!su.Enabled) return null;

            string fp = "SU|" + EffectivePolicy.ComputeScheduleFingerprint(su.Schedule);
            string prev = _state.GetString(K_Fingerprint, "");
            if (!string.Equals(fp, prev, StringComparison.Ordinal))
            {
                // Same behavior as maintenance: changing the schedule does not trigger an immediate retroactive run
                DateTime? baseline = ScheduleCalculator.GetLastOccurrence(su.Schedule, localNow);
                if (baseline.HasValue) AdvanceCovered(baseline.Value.ToUniversalTime());
                _state.SetString(K_Fingerprint, fp);
                _log.Write("SelfUpdate", $"Self-update schedule: {ScheduleCalculator.DescribeSchedule(su.Schedule)} (mode {su.Mode}, source {DescribeSource(su)}).");
            }

            DateTime? lastOccLocal = ScheduleCalculator.GetLastOccurrence(su.Schedule, localNow);
            if (!lastOccLocal.HasValue) return null;
            DateTime lastOccUtc = lastOccLocal.Value.ToUniversalTime();

            DateTime? covered = _state.GetUtcDate(K_Covered);
            if (covered.HasValue && covered.Value >= lastOccUtc) return null;

            DateTime? retryAfter = _state.GetUtcDate(K_RetryAfter);
            if (retryAfter.HasValue && retryAfter.Value > utcNow) return null;

            int jitter = ScheduleCalculator.GetDeterministicJitterMinutes(_inspector.MachineName, lastOccLocal.Value, su.Schedule.RandomJitterMinutes);
            DateTime dueLocal = lastOccLocal.Value.AddMinutes(jitter);
            if (localNow < dueLocal) return null;

            bool onTime = (localNow - dueLocal).TotalMinutes <= 60.0;
            if (!onTime && !su.CatchUpIfMissed)
            {
                _log.Write("SelfUpdate", $"Self-update window of {lastOccLocal.Value:yyyy-MM-dd HH:mm} missed and catch-up disabled. Waiting for the next one.", WarLogSeverity.Warning);
                AdvanceCovered(lastOccUtc);
                return null;
            }

            if (!onTime)
            {
                DateTime readyAt = _inspector.BootTimeUtc.AddMinutes(EngineDefaults.BootDelayMinutes);
                if (utcNow < readyAt) return null;
            }

            if (maintenanceBusy) return null;

            if (su.RespectSafeguards)
            {
                string power = PowerGate.Evaluate(policy.Safeguards, _inspector.GetPowerStatus());
                if (power != null) { RecordDeferral(power); return null; }
            }
            if (su.DeferOnMeteredNetwork && _inspector.IsMeteredNetwork())
            {
                RecordDeferral("metered network (limited/cellular connection) — waiting for an unmetered network");
                return null;
            }

            return new SelfUpdatePlan { Reason = onTime ? "Scheduled" : "CatchUp", OccurrenceUtc = lastOccUtc };
        }

        public SelfUpdateResult Run(EffectivePolicy policy, SelfUpdatePlan plan, bool checkOnly, CancellationToken ct)
        {
            SelfUpdatePolicy su = policy.SelfUpdate;
            var result = new SelfUpdateResult { CurrentVersion = CurrentVersion, Source = DescribeSource(su) };
            bool manual = plan?.Manual == true;

            if (manual) _state.DeleteValue(K_ManualRequest);
            _state.DeleteValue(K_Deferred);
            _state.SetUtcDate(K_LastCheck, _inspector.UtcNow);
            _log.Write("SelfUpdate", $"Checking for agent update (reason: {plan?.Reason ?? "Manual"}, current version {CurrentVersion}, source {result.Source}).");

            string pkgPath = null;
            try
            {
                UpdateCandidate candidate = UpdateFeedResolver.Resolve(su, _transport, ct);
                result.Source = candidate.Origin;

                if (candidate.Version != null && !IsAcceptable(candidate.Version, su, result))
                    return Finish(result, plan, "UpToDate");

                string updatesDir = Path.Combine(_workRoot, "Updates");
                _installer.PrepareSecureDirectory(updatesDir);
                string stamp = candidate.Version ?? _inspector.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                pkgPath = Path.Combine(updatesDir, $"WinAutoRepair-{stamp}.msi");
                if (File.Exists(pkgPath)) File.Delete(pkgPath);

                _transport.DownloadFile(candidate.PackageLocation, pkgPath, su.ProxyUrl, WarConstants.MaxUpdatePackageBytes, ct);
                ct.ThrowIfCancellationRequested();

                // ---- Integrity: SHA-256 and/or Authenticode --------------------------------
                string actual = ChecksumFile.ComputeFileSha256(pkgPath);
                string expected = ChecksumFile.IsValidSha256(su.ExpectedSha256) ? su.ExpectedSha256 : candidate.ExpectedSha256;
                if (!string.IsNullOrEmpty(expected) && !string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                    throw new SecurityException($"SHA-256 mismatch (expected {expected}, got {actual}).");

                SignatureInfo sig = null;
                // A pinned thumbprint implies a mandatory signature, even with a valid hash.
                bool signatureMandatory = su.RequireSignature || !string.IsNullOrEmpty(su.SignerThumbprint);
                if (signatureMandatory || string.IsNullOrEmpty(expected))
                {
                    sig = _verifier.VerifySignature(pkgPath) ?? new SignatureInfo { IsValid = false, Error = "verification unavailable" };
                    if (signatureMandatory && !sig.IsValid)
                        throw new SecurityException("Authenticode signature invalid or missing: " + (sig.Error ?? "unknown"));
                    if (!string.IsNullOrEmpty(su.SignerThumbprint) &&
                        !string.Equals(su.SignerThumbprint, sig.Thumbprint ?? "", StringComparison.OrdinalIgnoreCase))
                        throw new SecurityException($"signer certificate ({sig.Thumbprint ?? "none"}) does not match the required thumbprint.");
                    if (string.IsNullOrEmpty(expected) && !sig.IsValid)
                        throw new SecurityException("no integrity evidence: publish SHA256SUMS.txt (or a .sha256 file) next to the MSI, use a manifest with the SHA-256, or sign the package and set the signer thumbprint.");
                }

                // ---- Package identity ----------------------------------------------------
                MsiPackageInfo info = _verifier.ReadMsi(pkgPath);
                if (info == null || !string.Equals(NormalizeGuid(info.UpgradeCode), NormalizeGuid(WarConstants.MsiUpgradeCode), StringComparison.OrdinalIgnoreCase))
                    throw new SecurityException($"the package is not WinAutoRepair (UpgradeCode {info?.UpgradeCode ?? "missing"}).");
                if (!string.Equals((info.ProductName ?? string.Empty).Trim(), WarConstants.ProductName, StringComparison.OrdinalIgnoreCase))
                    throw new SecurityException($"the package is not WinAutoRepair (ProductName '{info.ProductName}').");
                if (!UpdateVersion.TryParse(info.ProductVersion, out _))
                    throw new InvalidOperationException($"Invalid ProductVersion in the MSI: '{info.ProductVersion}'.");
                if (candidate.Version != null && UpdateVersion.Compare(info.ProductVersion, candidate.Version) != 0)
                    throw new SecurityException($"MSI ProductVersion ({info.ProductVersion}) differs from the advertised version ({candidate.Version}).");

                string pkgVersion = UpdateVersion.Normalize(info.ProductVersion);
                if (!IsAcceptable(pkgVersion, su, result))
                {
                    TryDelete(pkgPath);
                    return Finish(result, plan, "UpToDate");
                }

                if (!manual &&
                    string.Equals(_state.GetString(K_FailedVersion, ""), pkgVersion, StringComparison.OrdinalIgnoreCase) &&
                    _state.GetInt(K_FailedCount, 0) >= MaxFailuresPerVersion)
                {
                    TryDelete(pkgPath);
                    result.AvailableVersion = pkgVersion;
                    result.Detail = $"Version {pkgVersion} failed {MaxFailuresPerVersion} times on this device; skipped until a newer version is released (or run 'WinAutoRepair.exe update --now').";
                    _log.Write("SelfUpdate", result.Detail, WarLogSeverity.Warning);
                    return Finish(result, plan, "Skipped");
                }

                result.AvailableVersion = pkgVersion;
                _state.SetString(K_Available, pkgVersion);
                string integrity = !string.IsNullOrEmpty(expected) ? "SHA-256 verified" : "valid Authenticode signature";
                if (sig != null && sig.IsValid && !string.IsNullOrEmpty(expected)) integrity += " + valid signature";

                if (checkOnly || su.Mode == SelfUpdateMode.NotifyOnly)
                {
                    result.Detail = $"Update available: {CurrentVersion} -> {pkgVersion} ({candidate.Origin}; {integrity}).";
                    _log.Write("SelfUpdate", result.Detail, WarLogSeverity.Warning);
                    _log.WriteEvent(1030, "WinAutoRepair: " + result.Detail, EventLogEntryType.Information);
                    TryDelete(pkgPath);
                    return Finish(result, plan, "UpdateAvailable", coverOccurrence: !checkOnly);
                }

                // ---- Installation ---------------------------------------------------------------
                _state.SetString(K_InProgress, pkgVersion);
                _state.SetString(K_FromVersion, CurrentVersion);
                _state.SetUtcDate(K_InProgressSince, _inspector.UtcNow);
                _state.DeleteValue(K_RetryAfter);
                _state.DeleteValue(K_RetryCount);
                // The window is NOT marked as covered here: after the restart, the new version confirms "UpToDate" and covers it;
                // if the MSI fails, FailInstall schedules a retry (max. 2 per version).

                string msiLog = Path.Combine(_log.LogDirectory ?? updatesDir, WarConstants.SelfUpdateMsiLogFileName);
                result.Detail = $"Installing {pkgVersion} ({candidate.Origin}; {integrity}). The service will be restarted by Windows Installer.";
                _log.Write("SelfUpdate", result.Detail);
                _log.WriteEvent(1032, "WinAutoRepair: " + result.Detail, EventLogEntryType.Information);
                SetResult("Installing", result.Detail);

                _activeInstall = _installer.LaunchInstall(pkgPath, msiLog);
                result.Outcome = "InstallStarted";
                return result;
            }
            catch (OperationCanceledException)
            {
                TryDelete(pkgPath);
                result.Outcome = "Deferred";
                result.Detail = "Update check canceled (service stop or shutdown).";
                return result;
            }
            catch (SecurityException sex)
            {
                // Trust failure: do not retry until the next scheduled window
                TryDelete(pkgPath);
                result.Detail = "Update package REJECTED: " + sex.Message;
                _log.Write("SelfUpdate", result.Detail, WarLogSeverity.Error);
                _log.WriteEvent(1034, "WinAutoRepair: " + result.Detail, EventLogEntryType.Error);
                return Finish(result, plan, "Failed");
            }
            catch (Exception ex)
            {
                // Transient failure (network, proxy, GitHub outage...): up to 3 retries, every 60 min
                TryDelete(pkgPath);
                ClearInProgressIfLaunchFailed();
                int retries = _state.GetInt(K_RetryCount, 0) + 1;
                result.Detail = $"Failed to check/download the update: {ex.Message}";
                if (!manual && retries < MaxTransientRetries)
                {
                    _state.SetInt(K_RetryCount, retries);
                    _state.SetUtcDate(K_RetryAfter, _inspector.UtcNow.Add(RetryBackoff));
                    result.Detail += $" Retrying in {RetryBackoff.TotalMinutes:0} min ({retries}/{MaxTransientRetries - 1}).";
                    _log.Write("SelfUpdate", result.Detail, WarLogSeverity.Warning);
                    SetResult("Failed", result.Detail);
                    result.Outcome = "Failed";
                    return result;
                }
                _log.Write("SelfUpdate", result.Detail, WarLogSeverity.Error);
                _log.WriteEvent(1033, "WinAutoRepair: " + result.Detail, EventLogEntryType.Warning);
                return Finish(result, plan, "Failed");
            }
        }

        public static string DescribeSource(SelfUpdatePolicy su)
        {
            switch (su.SourceType)
            {
                case SelfUpdateSourceType.HttpsUrl: return "HTTPS " + su.Source;
                case SelfUpdateSourceType.FileShare: return "UNC " + su.Source;
                default:
                    return $"GitHub {UpdateFeedResolver.GetGitHubRepository(su)} ({(su.Channel == SelfUpdateChannel.Prerelease ? "prerelease" : "stable")}"
                           + (string.IsNullOrWhiteSpace(su.TargetVersion) ? ")" : $", pinned to {UpdateVersion.Normalize(su.TargetVersion)})");
            }
        }

        public void FillStatus(AgentStatusReport report, EffectivePolicy policy)
        {
            string fmt(DateTime? utc) => utc.HasValue ? utc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "-";
            SelfUpdatePolicy su = policy.SelfUpdate;
            report.SelfUpdateEnabled = su.Enabled;
            report.SelfUpdateMode = su.Enabled ? su.Mode.ToString() : "-";
            report.SelfUpdateSource = su.Enabled ? DescribeSource(su) : "-";
            report.SelfUpdateSchedule = su.Enabled ? ScheduleCalculator.DescribeSchedule(su.Schedule) : "-";
            DateTime? next = su.Enabled ? ScheduleCalculator.GetNextOccurrence(su.Schedule, _inspector.LocalNow) : null;
            if (next.HasValue)
                next = next.Value.AddMinutes(ScheduleCalculator.GetDeterministicJitterMinutes(_inspector.MachineName, next.Value, su.Schedule.RandomJitterMinutes));
            report.SelfUpdateNextCheck = next.HasValue ? next.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "-";
            report.SelfUpdateLastCheck = fmt(_state.GetUtcDate(K_LastCheck));
            report.SelfUpdateLastResult = _state.GetString(K_LastResult, "-");
            report.SelfUpdateLastDetail = _state.GetString(K_LastDetail, "-");
            report.SelfUpdateAvailableVersion = _state.GetString(K_Available, "-");
            report.SelfUpdateInProgress = _state.GetString(K_InProgress, "-");
            report.SelfUpdateDeferredReason = _state.GetString(K_Deferred, "-");
        }

        // ------------------------------------------------------------------------------------

        private bool IsAcceptable(string version, SelfUpdatePolicy su, SelfUpdateResult result)
        {
            if (!string.IsNullOrWhiteSpace(su.TargetVersion) && UpdateVersion.Compare(version, su.TargetVersion) != 0)
            {
                result.Detail = $"Version pinned in policy ({UpdateVersion.Normalize(su.TargetVersion)}) differs from the one found ({version}).";
                return false;
            }
            if (UpdateVersion.Compare(version, CurrentVersion) <= 0)
            {
                result.AvailableVersion = version;
                result.Detail = UpdateVersion.Compare(version, CurrentVersion) < 0
                    ? $"Source version ({version}) is older than the installed one ({CurrentVersion}); downgrade is not supported by the MSI."
                    : $"Agent is already on the latest version ({CurrentVersion}).";
                return false;
            }
            return true;
        }

        private SelfUpdateResult Finish(SelfUpdateResult result, SelfUpdatePlan plan, string outcome, bool coverOccurrence = true)
        {
            result.Outcome = outcome;
            if (outcome == "UpToDate")
            {
                _log.Write("SelfUpdate", result.Detail);
                _state.DeleteValue(K_Available);
            }
            SetResult(outcome, result.Detail);
            _state.DeleteValue(K_RetryAfter);
            _state.DeleteValue(K_RetryCount);
            if (coverOccurrence && plan?.OccurrenceUtc != null) AdvanceCovered(plan.OccurrenceUtc.Value);
            return result;
        }

        private void FailInstall(string target, string why)
        {
            int count = string.Equals(_state.GetString(K_FailedVersion, ""), target, StringComparison.OrdinalIgnoreCase)
                ? _state.GetInt(K_FailedCount, 0) + 1
                : 1;
            _state.SetString(K_FailedVersion, target);
            _state.SetInt(K_FailedCount, count);
            string msg = $"Self-update to {target} failed ({why}). Running version: {CurrentVersion}. Log: {WarConstants.SelfUpdateMsiLogFileName}.";
            _log.Write("SelfUpdate", msg, WarLogSeverity.Error);
            _log.WriteEvent(1033, "WinAutoRepair: " + msg, EventLogEntryType.Error);
            SetResult("Failed", msg);
            _state.SetUtcDate(K_RetryAfter, _inspector.UtcNow.Add(RetryBackoff));
            ClearInProgress();
        }

        private void ClearInProgressIfLaunchFailed()
        {
            if (_activeInstall == null) ClearInProgress();
        }

        private void ClearInProgress()
        {
            _state.DeleteValue(K_InProgress);
            _state.DeleteValue(K_InProgressSince);
            _state.DeleteValue(K_FromVersion);
            _activeInstall = null;
        }

        private void SetResult(string result, string detail)
        {
            _state.SetString(K_LastResult, result);
            _state.SetString(K_LastDetail, string.IsNullOrEmpty(detail) ? "-" : detail);
        }

        private void RecordDeferral(string reason)
        {
            string prev = _state.GetString(K_Deferred, "");
            _state.SetString(K_Deferred, $"{_inspector.LocalNow:yyyy-MM-dd HH:mm} - {reason}");
            if (!prev.EndsWith(reason, StringComparison.Ordinal))
                _log.Write("SelfUpdate", $"Self-update deferred: {reason}.");
        }

        private void AdvanceCovered(DateTime occurrenceUtc)
        {
            DateTime target = occurrenceUtc.ToUniversalTime();
            DateTime? prev = _state.GetUtcDate(K_Covered);
            if (!prev.HasValue || target > prev.Value)
                _state.SetUtcDate(K_Covered, target);
        }

        private string ReadMsiexecStatus()
        {
            try
            {
                string path = Path.Combine(_log.LogDirectory ?? "", WarConstants.SelfUpdateMsiLogFileName);
                if (!File.Exists(path)) return null;
                byte[] raw = File.ReadAllBytes(path);
                string text = raw.Length > 1 && raw[0] == 0xFF && raw[1] == 0xFE ? Encoding.Unicode.GetString(raw) : Encoding.Default.GetString(raw);
                Match m = Regex.Match(text, @"(?:success or error status|status de sucesso ou erro|estado de êxito o error)\D{0,4}(\d+)", RegexOptions.IgnoreCase | RegexOptions.RightToLeft);
                return m.Success ? $"Windows Installer returned {m.Groups[1].Value}" : null;
            }
            catch
            {
                return null;
            }
        }

        private void CleanupDownloads()
        {
            try
            {
                string dir = Path.Combine(_workRoot, "Updates");
                if (!Directory.Exists(dir)) return;
                foreach (string f in Directory.GetFiles(dir, "*.msi")) TryDelete(f);
            }
            catch { }
        }

        private static void TryDelete(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static string NormalizeGuid(string g)
        {
            return (g ?? string.Empty).Trim().Trim('{', '}').ToUpperInvariant();
        }

        private sealed class SecurityException : Exception
        {
            public SecurityException(string message) : base(message) { }
        }
    }
}
