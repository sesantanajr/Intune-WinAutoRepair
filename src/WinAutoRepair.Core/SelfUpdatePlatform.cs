using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Collections.Generic;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
#if NETFRAMEWORK
using System.Security.AccessControl;
using System.Security.Principal;
#endif

namespace WinAutoRepair.Core
{
    /// <summary>HTTPS transport (HttpClient, system TLS, the machine's WinHTTP proxy) and UNC/local file copy.</summary>
    public sealed class HttpUpdateTransport : IUpdateTransport
    {
        private const int MaxTextBytes = 4 * 1024 * 1024;

        public string GetText(string url, CancellationToken ct)
        {
            UpdateFeedResolver.EnsureHttps(url);
            using (HttpClient client = CreateClient())
            using (HttpResponseMessage resp = client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).GetAwaiter().GetResult())
            {
                EnsureSuccess(resp, url);
                using (Stream s = resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                using (var ms = new MemoryStream())
                {
                    CopyLimited(s, ms, MaxTextBytes, ct);
                    return Encoding.UTF8.GetString(ms.ToArray());
                }
            }
        }

        public void DownloadFile(string location, string destinationPath, long maxBytes, CancellationToken ct)
        {
            if (IsPath(location))
            {
                var fi = new FileInfo(location);
                if (!fi.Exists) throw new FileNotFoundException("Update package not found: " + location);
                if (fi.Length > maxBytes) throw new InvalidOperationException($"Package exceeds the limit of {maxBytes / (1024 * 1024)} MB.");
                using (FileStream src = File.OpenRead(location))
                using (FileStream dst = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    CopyLimited(src, dst, maxBytes, ct);
                }
                return;
            }

            UpdateFeedResolver.EnsureHttps(location);
            using (HttpClient client = CreateClient())
            using (HttpResponseMessage resp = client.GetAsync(location, HttpCompletionOption.ResponseHeadersRead, ct).GetAwaiter().GetResult())
            {
                EnsureSuccess(resp, location);
                long? len = resp.Content.Headers.ContentLength;
                if (len.HasValue && len.Value > maxBytes)
                    throw new InvalidOperationException($"Package exceeds the limit of {maxBytes / (1024 * 1024)} MB.");
                using (Stream s = resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                using (FileStream dst = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    CopyLimited(s, dst, maxBytes, ct);
                }
            }
        }

        public string TryReadSiblingText(string packageLocation, string siblingName, CancellationToken ct)
        {
            try
            {
                if (IsPath(packageLocation))
                {
                    string dir = Path.GetDirectoryName(packageLocation);
                    string p = Path.Combine(dir ?? "", siblingName);
                    if (!File.Exists(p) || new FileInfo(p).Length > MaxTextBytes) return null;
                    return File.ReadAllText(p);
                }
                return GetText(new Uri(new Uri(packageLocation), siblingName).ToString(), ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return null;
            }
        }

        private static bool IsPath(string location)
        {
            return !string.IsNullOrEmpty(location) &&
                   (location.StartsWith(@"\\", StringComparison.Ordinal) || (location.Length > 2 && location[1] == ':'));
        }

        private static HttpClient CreateClient()
        {
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 5,
                UseDefaultCredentials = false
            };
            // Services such as the Intune Management Extension use the WinHTTP proxy (netsh winhttp set proxy).
            // When none is set, fall back to the default proxy of the SYSTEM account (WPAD/automatic detection).
            IWebProxy proxy = WinHttpProxy.TryGetMachineProxy();
            if (proxy == null)
            {
#if NETFRAMEWORK
                proxy = WebRequest.DefaultWebProxy;
#else
                proxy = HttpClient.DefaultProxy;
#endif
                if (proxy != null) proxy.Credentials = CredentialCache.DefaultNetworkCredentials;
            }
            handler.Proxy = proxy;
            handler.UseProxy = proxy != null;

            var client = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromMinutes(5) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("WinAutoRepair/" + WarConstants.Version);
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json, application/json, application/octet-stream, */*");
            return client;
        }

        private static void EnsureSuccess(HttpResponseMessage resp, string url)
        {
            if (resp.RequestMessage?.RequestUri != null &&
                !string.Equals(resp.RequestMessage.RequestUri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Redirect to a non-HTTPS connection blocked.");
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException($"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase} for {url}");
        }

        private static void CopyLimited(Stream src, Stream dst, long maxBytes, CancellationToken ct)
        {
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                total += read;
                if (total > maxBytes) throw new InvalidOperationException($"Content exceeds the limit of {maxBytes / (1024 * 1024)} MB.");
                dst.Write(buffer, 0, read);
            }
        }
    }

    /// <summary>Reads MSI properties (msi.dll) and validates Authenticode (wintrust.dll).</summary>
    public sealed class WindowsPackageVerifier : IUpdatePackageVerifier
    {
        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiOpenDatabase(string szDatabasePath, IntPtr szPersist, out IntPtr phDatabase);

        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiDatabaseOpenView(IntPtr hDatabase, string szQuery, out IntPtr phView);

        [DllImport("msi.dll")]
        private static extern uint MsiViewExecute(IntPtr hView, IntPtr hRecord);

        [DllImport("msi.dll")]
        private static extern uint MsiViewFetch(IntPtr hView, out IntPtr hRecord);

        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiRecordGetString(IntPtr hRecord, uint iField, StringBuilder szValueBuf, ref uint pcchValueBuf);

        [DllImport("msi.dll")]
        private static extern uint MsiCloseHandle(IntPtr hAny);

        [StructLayout(LayoutKind.Sequential)]
        private struct WINTRUST_FILE_INFO
        {
            public uint cbStruct;
            public IntPtr pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WINTRUST_DATA
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public uint dwUIChoice;
            public uint fdwRevocationChecks;
            public uint dwUnionChoice;
            public IntPtr pFile;
            public uint dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, IntPtr pWVTData);

        private static readonly Guid WINTRUST_ACTION_GENERIC_VERIFY_V2 = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        public MsiPackageInfo ReadMsi(string msiPath)
        {
            IntPtr db = IntPtr.Zero, view = IntPtr.Zero;
            try
            {
                uint rc = MsiOpenDatabase(msiPath, IntPtr.Zero /* MSIDBOPEN_READONLY */, out db);
                if (rc != 0) throw new InvalidOperationException($"MsiOpenDatabase failed ({rc}) — file is not a valid MSI package.");
                rc = MsiDatabaseOpenView(db, "SELECT `Property`, `Value` FROM `Property`", out view);
                if (rc != 0) throw new InvalidOperationException($"MsiDatabaseOpenView failed ({rc}).");
                rc = MsiViewExecute(view, IntPtr.Zero);
                if (rc != 0) throw new InvalidOperationException($"MsiViewExecute failed ({rc}).");

                var info = new MsiPackageInfo();
                while (MsiViewFetch(view, out IntPtr rec) == 0)
                {
                    try
                    {
                        string name = GetField(rec, 1);
                        string value = GetField(rec, 2);
                        switch (name)
                        {
                            case "ProductName": info.ProductName = value; break;
                            case "ProductVersion": info.ProductVersion = value; break;
                            case "UpgradeCode": info.UpgradeCode = value; break;
                        }
                    }
                    finally
                    {
                        MsiCloseHandle(rec);
                    }
                }
                return info;
            }
            finally
            {
                if (view != IntPtr.Zero) MsiCloseHandle(view);
                if (db != IntPtr.Zero) MsiCloseHandle(db);
            }
        }

        private static string GetField(IntPtr rec, uint field)
        {
            uint len = 0;
            var sb = new StringBuilder(1);
            uint rc = MsiRecordGetString(rec, field, sb, ref len); // ERROR_MORE_DATA (234) reports the required size
            if (rc != 234 && rc != 0) return string.Empty;
            len++;
            sb = new StringBuilder((int)len);
            return MsiRecordGetString(rec, field, sb, ref len) == 0 ? sb.ToString() : string.Empty;
        }

        public SignatureInfo VerifySignature(string filePath)
        {
            var result = new SignatureInfo();
            IntPtr pPath = IntPtr.Zero, pFile = IntPtr.Zero, pData = IntPtr.Zero;
            try
            {
                pPath = Marshal.StringToCoTaskMemUni(filePath);
                var fileInfo = new WINTRUST_FILE_INFO
                {
                    cbStruct = (uint)Marshal.SizeOf(typeof(WINTRUST_FILE_INFO)),
                    pcwszFilePath = pPath
                };
                pFile = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WINTRUST_FILE_INFO)));
                Marshal.StructureToPtr(fileInfo, pFile, false);

                var data = new WINTRUST_DATA
                {
                    cbStruct = (uint)Marshal.SizeOf(typeof(WINTRUST_DATA)),
                    dwUIChoice = 2,            // WTD_UI_NONE
                    fdwRevocationChecks = 0,   // WTD_REVOKE_NONE (works offline; the chain must still be trusted)
                    dwUnionChoice = 1,         // WTD_CHOICE_FILE
                    pFile = pFile,
                    dwStateAction = 0,         // WTD_STATEACTION_IGNORE
                    dwProvFlags = 0x00000010   // WTD_REVOCATION_CHECK_NONE
                };
                pData = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WINTRUST_DATA)));
                Marshal.StructureToPtr(data, pData, false);

                Guid action = WINTRUST_ACTION_GENERIC_VERIFY_V2;
                int hr = WinVerifyTrust(IntPtr.Zero, ref action, pData);
                result.IsValid = hr == 0;
                if (hr != 0) result.Error = $"WinVerifyTrust 0x{hr:X8}";

                try
                {
#pragma warning disable SYSLIB0057 // no equivalent API exists yet in X509CertificateLoader for signed files
                    X509Certificate cert = X509Certificate.CreateFromSignedFile(filePath);
#pragma warning restore SYSLIB0057
                    result.Thumbprint = cert.GetCertHashString();
                }
                catch
                {
                    if (result.Error == null) result.Error = "no certificate";
                }
            }
            catch (Exception ex)
            {
                result.IsValid = false;
                result.Error = ex.Message;
            }
            finally
            {
                if (pData != IntPtr.Zero) Marshal.FreeHGlobal(pData);
                if (pFile != IntPtr.Zero) Marshal.FreeHGlobal(pFile);
                if (pPath != IntPtr.Zero) Marshal.FreeCoTaskMem(pPath);
            }
            return result;
        }
    }

    /// <summary>Prepares the protected folder and starts msiexec silently, detached from the service.</summary>
    public sealed class WindowsUpdateInstaller : IUpdateInstaller
    {
        private sealed class ProcessHandle : IInstallHandle
        {
            private readonly Process _p;
            public ProcessHandle(Process p) { _p = p; }
            public bool HasExited { get { try { return _p.HasExited; } catch { return true; } } }
            public int ExitCode { get { try { return _p.ExitCode; } catch { return -1; } } }
        }

        public void PrepareSecureDirectory(string directory)
        {
            // The folder lives under Program Files (writable only by SYSTEM and Administrators). Refuse a reparse point
            // in case the folder was replaced by a junction: the MSI must stay where it was validated.
            var di = new DirectoryInfo(directory);
            if (di.Exists && (di.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException($"{directory} is a junction or symbolic link; delete it and retry.");
            Directory.CreateDirectory(directory);
#if NETFRAMEWORK
            // SYSTEM and Administrators only: prevents a regular user from swapping the MSI between validation and installation
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            sec.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.SetOwner(admins);
            Directory.SetAccessControl(directory, sec);
#endif
        }

        public IInstallHandle LaunchInstall(string msiPath, string msiLogPath)
        {
            string msiexec = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "msiexec.exe");
            var psi = new ProcessStartInfo
            {
                FileName = msiexec,
                Arguments = $"/i \"{msiPath}\" /qn /norestart REBOOT=ReallySuppress MSIRESTARTMANAGERCONTROL=Disable /l*v \"{msiLogPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(msiPath) ?? Environment.SystemDirectory
            };
            Process p = Process.Start(psi);
            if (p == null) throw new InvalidOperationException("Failed to start msiexec.exe.");
            return new ProcessHandle(p);
        }
    }

    /// <summary>Reads the machine-wide WinHTTP proxy (netsh winhttp show proxy).</summary>
    public static class WinHttpProxy
    {
        private const uint WINHTTP_ACCESS_TYPE_NAMED_PROXY = 3;

        [StructLayout(LayoutKind.Sequential)]
        private struct WINHTTP_PROXY_INFO
        {
            public uint dwAccessType;
            public IntPtr lpszProxy;
            public IntPtr lpszProxyBypass;
        }

        [DllImport("winhttp.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WinHttpGetDefaultProxyConfiguration(ref WINHTTP_PROXY_INFO pProxyInfo);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalFree(IntPtr hMem);

        /// <summary>The configured WinHTTP proxy, or null when WinHTTP connects directly (or on error).</summary>
        public static IWebProxy TryGetMachineProxy()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return null;
            var info = new WINHTTP_PROXY_INFO();
            try
            {
                if (!WinHttpGetDefaultProxyConfiguration(ref info)) return null;
                if (info.dwAccessType != WINHTTP_ACCESS_TYPE_NAMED_PROXY || info.lpszProxy == IntPtr.Zero) return null;
                return Build(Marshal.PtrToStringUni(info.lpszProxy),
                             info.lpszProxyBypass == IntPtr.Zero ? null : Marshal.PtrToStringUni(info.lpszProxyBypass));
            }
            catch
            {
                return null;
            }
            finally
            {
                if (info.lpszProxy != IntPtr.Zero) GlobalFree(info.lpszProxy);
                if (info.lpszProxyBypass != IntPtr.Zero) GlobalFree(info.lpszProxyBypass);
            }
        }

        /// <summary>
        /// Builds a proxy from WinHTTP strings: "host:port" or "http=host:port;https=host:port", and a bypass list
        /// such as "&lt;local&gt;;*.contoso.com".
        /// </summary>
        public static WebProxy Build(string proxyList, string bypassList)
        {
            string address = SelectHttpsProxy(proxyList);
            if (address == null) return null;
            if (address.IndexOf("://", StringComparison.Ordinal) < 0) address = "http://" + address;
            if (!Uri.TryCreate(address, UriKind.Absolute, out Uri uri)) return null;

            var proxy = new WebProxy(uri) { UseDefaultCredentials = true };
            var patterns = new List<string>();
            foreach (string raw in (bypassList ?? string.Empty).Split(new[] { ';', ' ', ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string entry = raw.Trim();
                if (string.Equals(entry, "<local>", StringComparison.OrdinalIgnoreCase)) proxy.BypassProxyOnLocal = true;
                else patterns.Add(WildcardToRegex(entry));
            }
            proxy.BypassList = patterns.ToArray();
            return proxy;
        }

        internal static string SelectHttpsProxy(string proxyList)
        {
            if (string.IsNullOrWhiteSpace(proxyList)) return null;
            string any = null, http = null, https = null;
            foreach (string part in proxyList.Split(new[] { ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = part.IndexOf('=');
                if (eq < 0) { any = any ?? part.Trim(); continue; }
                string scheme = part.Substring(0, eq).Trim();
                string value = part.Substring(eq + 1).Trim();
                if (value.Length == 0) continue;
                if (string.Equals(scheme, "https", StringComparison.OrdinalIgnoreCase)) https = value;
                else if (string.Equals(scheme, "http", StringComparison.OrdinalIgnoreCase)) http = value;
            }
            return https ?? any ?? http;
        }

        // WebProxy matches bypass expressions against "scheme://host[:port]".
        private static string WildcardToRegex(string pattern)
        {
            string body = Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".");
            return @"^(?:[a-z][a-z0-9+.-]*://)?" + body + @"(?::\d+)?$";
        }
    }
}
