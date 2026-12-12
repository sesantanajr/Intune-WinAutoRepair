using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace WinAutoRepair.Core
{
    public enum WarLogSeverity
    {
        Info = 1,
        Warning = 2,
        Error = 3,
        Verbose = 4
    }

    public static class FormatUtils
    {
        public static string FormatBytes(long bytes)
        {
            double b = Math.Max(0, bytes);
            if (b >= 1024d * 1024 * 1024)
                return string.Format(CultureInfo.InvariantCulture, "{0:0.00} GB", b / (1024d * 1024 * 1024));
            if (b >= 1024d * 1024)
                return string.Format(CultureInfo.InvariantCulture, "{0:0.0} MB", b / (1024d * 1024));
            if (b >= 1024d)
                return string.Format(CultureInfo.InvariantCulture, "{0:0} KB", b / 1024d);
            return string.Format(CultureInfo.InvariantCulture, "{0} bytes", (long)b);
        }

        public static string FormatDuration(TimeSpan span)
        {
            if (span < TimeSpan.Zero) span = TimeSpan.Zero;
            if (span.TotalHours >= 1)
                return string.Format(CultureInfo.InvariantCulture, "{0}h{1:00}m{2:00}s", (int)Math.Floor(span.TotalHours), span.Minutes, span.Seconds);
            if (span.TotalMinutes >= 1)
                return string.Format(CultureInfo.InvariantCulture, "{0}m{1:00}s", span.Minutes, span.Seconds);
            return string.Format(CultureInfo.InvariantCulture, "{0}s", Math.Max(0, (int)Math.Round(span.TotalSeconds)));
        }

        public static string ToIsoUtc(DateTime dt)
        {
            return dt.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
        }

        public static DateTime? ParseIsoUtc(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime parsed))
                return parsed.ToUniversalTime();
            return null;
        }
    }

    public interface IWarLogger
    {
        string LogDirectory { get; }
        string MainLogPath { get; }
        void Configure(bool verbose, bool readOnly = false);
        bool Verbose { get; }
        void Write(string component, string message, WarLogSeverity severity = WarLogSeverity.Info);
        void WriteEvent(int eventId, string message, EventLogEntryType type = EventLogEntryType.Information);
    }

    public sealed class CmTraceLogger : IWarLogger
    {
        private static readonly UTF8Encoding Utf8WithBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        private readonly object _sync = new object();
        private readonly bool _echoConsole;

        private bool _verbose;
        private bool _readOnly;

        public bool Verbose => _verbose;

        public string LogDirectory { get; private set; } = WarConstants.DefaultImeLogsDir;
        public string MainLogPath => Path.Combine(LogDirectory, WarConstants.MainLogFileName);

        private readonly string _directoryOverride;

        /// <param name="echoConsole">Also write to the console (interactive commands).</param>
        /// <param name="logDirectory">Optional folder instead of the Intune Management Extension logs folder (tests).</param>
        public CmTraceLogger(bool echoConsole = false, string logDirectory = null)
        {
            _echoConsole = echoConsole;
            _directoryOverride = logDirectory;
        }

        public void Configure(bool verbose, bool readOnly = false)
        {
            lock (_sync)
            {
                _verbose = verbose;
                _readOnly = readOnly;
                string targetDir = string.IsNullOrWhiteSpace(_directoryOverride) ? WarConstants.DefaultImeLogsDir : _directoryOverride;

                if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) &&
                    targetDir.StartsWith("C:\\", StringComparison.OrdinalIgnoreCase))
                {
                    targetDir = Path.Combine(Path.GetTempPath(), "WinAutoRepairLogs");
                }

                if (!readOnly)
                {
                    try
                    {
                        Directory.CreateDirectory(targetDir);
                    }
                    catch
                    {
                        targetDir = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                            "WinAutoRepair",
                            "Logs");
                        try { Directory.CreateDirectory(targetDir); } catch { }
                    }
                }

                LogDirectory = targetDir;
                if (!readOnly)
                    RotateIfNeeded();
            }
        }

        public void Write(string component, string message, WarLogSeverity severity = WarLogSeverity.Info)
        {
            if (severity == WarLogSeverity.Verbose && !_verbose)
                return;

            string comp = string.IsNullOrWhiteSpace(component) ? "Agent" : component;
            string msg = message ?? string.Empty;
            DateTime now = DateTime.Now;

            if (_echoConsole)
            {
                ConsoleColor prev = Console.ForegroundColor;
                try
                {
                    Console.ForegroundColor = severity switch
                    {
                        WarLogSeverity.Warning => ConsoleColor.Yellow,
                        WarLogSeverity.Error => ConsoleColor.Red,
                        WarLogSeverity.Verbose => ConsoleColor.DarkGray,
                        _ => ConsoleColor.Gray
                    };
                    Console.WriteLine("[{0:HH:mm:ss}] [{1}] {2}", now, comp, msg);
                }
                finally
                {
                    Console.ForegroundColor = prev;
                }
            }

            if (_readOnly) return;

            int cmType = severity switch
            {
                WarLogSeverity.Warning => 2,
                WarLogSeverity.Error => 3,
                _ => 1
            };

            int biasMinutes = -(int)TimeZoneInfo.Local.GetUtcOffset(now).TotalMinutes;
            string biasText = biasMinutes >= 0
                ? "+" + biasMinutes.ToString(CultureInfo.InvariantCulture)
                : biasMinutes.ToString(CultureInfo.InvariantCulture);

            string safeMsg = msg.Replace("]LOG]!>", "]LOG]!_>");
            string line = string.Format(
                CultureInfo.InvariantCulture,
                "<![LOG[{0}]LOG]!><time=\"{1}{2}\" date=\"{3}\" component=\"{4}\" context=\"SYSTEM\" type=\"{5}\" thread=\"{6}\" file=\"WinAutoRepair.exe\">",
                safeMsg,
                now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture),
                biasText,
                now.ToString("MM-dd-yyyy", CultureInfo.InvariantCulture),
                comp,
                cmType,
                Thread.CurrentThread.ManagedThreadId);

            lock (_sync)
            {
                RotateIfNeeded();
                string path = MainLogPath;
                for (int attempt = 0; attempt < 15; attempt++)
                {
                    try
                    {
                        Directory.CreateDirectory(LogDirectory);
                        bool exists = File.Exists(path);
                        using (var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite))
                        {
                            if (!exists && fs.Length == 0)
                            {
                                byte[] bom = Utf8WithBom.GetPreamble();
                                fs.Write(bom, 0, bom.Length);
                            }
                            fs.Seek(0, SeekOrigin.End);
                            byte[] payload = Utf8NoBom.GetBytes(line + Environment.NewLine);
                            fs.Write(payload, 0, payload.Length);
                        }
                        break;
                    }
                    catch (IOException)
                    {
                        Thread.Sleep(25 + attempt * 10);
                    }
                    catch
                    {
                        break;
                    }
                }
            }
        }

        public void WriteEvent(int eventId, string message, EventLogEntryType type = EventLogEntryType.Information)
        {
            if (_readOnly) return;
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;

            try
            {
                if (!EventLog.SourceExists(WarConstants.EventSource))
                    EventLog.CreateEventSource(WarConstants.EventSource, WarConstants.EventLogName);

                string text = message ?? string.Empty;
                if (text.Length > 30000) text = text.Substring(0, 30000);
                EventLog.WriteEntry(WarConstants.EventSource, text, type, eventId);
            }
            catch
            {
                // Ignored when not elevated (interactive, non-admin)
            }
        }

        private void RotateIfNeeded()
        {
            try
            {
                string path = MainLogPath;
                var fi = new FileInfo(path);
                long maxBytes = WarConstants.MaxLogSizeMB * 1024L * 1024L;
                if (fi.Exists && fi.Length >= maxBytes)
                {
                    string archiveName = string.Format(
                        CultureInfo.InvariantCulture,
                        "WinAutoRepair-{0:yyyyMMdd-HHmmss}.log",
                        DateTime.Now);
                    string archivePath = Path.Combine(LogDirectory, archiveName);
                    if (File.Exists(archivePath)) File.Delete(archivePath);
                    File.Move(path, archivePath);
                }

                if (Directory.Exists(LogDirectory))
                {
                    var archives = new DirectoryInfo(LogDirectory)
                        .GetFiles("WinAutoRepair-????????-??????.log")
                        .OrderByDescending(f => f.Name)
                        .ToList();

                    int keep = WarConstants.MaxLogArchives;
                    for (int i = keep; i < archives.Count; i++)
                    {
                        try { archives[i].Delete(); } catch { }
                    }

                    // Simple rotation (.lo_) of the DISM/SFC logs when they exceed 2x MaxLogSizeMB
                    foreach (string aux in new[] { WarConstants.DismLogFileName, WarConstants.SfcLogFileName })
                    {
                        var auxInfo = new FileInfo(Path.Combine(LogDirectory, aux));
                        if (auxInfo.Exists && auxInfo.Length >= maxBytes * 2)
                        {
                            string bak = Path.ChangeExtension(auxInfo.FullName, ".lo_");
                            try
                            {
                                if (File.Exists(bak)) File.Delete(bak);
                                auxInfo.MoveTo(bak);
                            }
                            catch { }
                        }
                    }
                }
            }
            catch
            {
                // Best effort rotation
            }
        }
    }
}
