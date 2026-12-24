using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace WinAutoRepair.Core
{
    /// <summary>
    /// The result messages of sfc.exe. It prints them in the display language of Windows, with the same message numbers in
    /// every language, so the texts are read from the language files of the device instead of being guessed.
    /// </summary>
    public sealed class SfcMessageCatalog
    {
        public static readonly SfcMessageCatalog Empty = new SfcMessageCatalog(new List<IReadOnlyDictionary<uint, string>>());

        /// <summary>Message number and result, the most specific text first.</summary>
        private static readonly KeyValuePair<uint, string>[] Results =
        {
            Result(0x40001015, "StoreCorrupt"),    // no violations, but the component metadata is corrupted: run DISM
            Result(0x40001003, "PendingReboot"),   // repair queue full: restart and run again
            Result(0x4000100D, "PendingReboot"),   // a system repair is waiting for a restart
            Result(0x40001013, "Busy"),            // another servicing or repair operation is running
            Result(0x40001009, "Unrepaired"),
            Result(0x40001004, "Unrepaired"),      // repair limit reached: run again for the remaining files
            Result(0x40001008, "Repaired"),
            Result(0x4000100B, "CorruptionFound"),
            Result(0x4000100A, "NoViolations"),
            Result(0x40001007, "Failed"),          // could not perform the requested operation
            Result(0x4000100E, "Failed"),          // could not start the repair service
            Result(0x40001005, "Failed"),          // not an administrator
            Result(0x40001006, "Failed")           // action not supported
        };

        /// <summary>The repairs take effect after the next restart (printed after the result).</summary>
        private static readonly uint[] RestartNeeded = { 0x40001002, 0x40001003, 0x4000100D };

        private readonly IReadOnlyList<IReadOnlyDictionary<uint, string>> _languages;

        private SfcMessageCatalog(IReadOnlyList<IReadOnlyDictionary<uint, string>> languages)
        {
            _languages = languages;
        }

        public static SfcMessageCatalog FromMessages(IReadOnlyDictionary<uint, string> messages)
            => new SfcMessageCatalog(new[] { ToComparable(messages) });

        /// <summary>Reads the messages of every language installed in System32.</summary>
        public static SfcMessageCatalog LoadInstalled()
        {
            var languages = new List<IReadOnlyDictionary<uint, string>>();
            if (!WindowsSystemInspector.IsWindows) return Empty;
            try
            {
                foreach (string folder in Directory.GetDirectories(SystemPaths.System32))
                {
                    string file = Path.Combine(folder, "sfc.exe.mui");
                    if (File.Exists(file)) languages.Add(ToComparable(ReadMessages(file)));
                }
            }
            catch { } // the CBS.log lines and the English texts still classify the result
            return new SfcMessageCatalog(languages);
        }

        /// <summary>The result that sfc.exe printed, or null when no known message is in its output.</summary>
        public string Find(IReadOnlyList<string> consoleOutput)
        {
            string text = Compact(consoleOutput);
            return Results.Where(r => Contains(text, r.Key)).Select(r => r.Value).FirstOrDefault();
        }

        public bool SaysRestartIsNeeded(IReadOnlyList<string> consoleOutput)
        {
            string text = Compact(consoleOutput);
            return RestartNeeded.Any(id => Contains(text, id));
        }

        private bool Contains(string text, uint id)
            => _languages.Any(l => l.TryGetValue(id, out string message) && text.IndexOf(message, StringComparison.Ordinal) >= 0);

        private static KeyValuePair<uint, string> Result(uint id, string code) => new KeyValuePair<uint, string>(id, code);

        /// <summary>
        /// The text before the first insert ("%windir%", "%1"), without white space: sfc.exe wraps its lines, and the output
        /// is read line by line.
        /// </summary>
        private static IReadOnlyDictionary<uint, string> ToComparable(IReadOnlyDictionary<uint, string> messages)
        {
            var comparable = new Dictionary<uint, string>();
            foreach (KeyValuePair<uint, string> m in messages)
            {
                int insert = m.Value.IndexOf('%');
                string text = Compact(new[] { insert >= 0 ? m.Value.Substring(0, insert) : m.Value });
                if (text.Length > 0) comparable[m.Key] = text;
            }
            return comparable;
        }

        private static string Compact(IEnumerable<string> lines)
            => new string((lines ?? new string[0]).SelectMany(l => l).Where(c => !char.IsWhiteSpace(c)).ToArray());

        private static Dictionary<uint, string> ReadMessages(string muiFile)
        {
            var messages = new Dictionary<uint, string>();
            IntPtr module = LoadLibraryEx(muiFile, IntPtr.Zero, LOAD_LIBRARY_AS_DATAFILE | LOAD_LIBRARY_AS_IMAGE_RESOURCE);
            if (module == IntPtr.Zero) return messages;
            try
            {
                foreach (uint id in Results.Select(r => r.Key).Union(RestartNeeded))
                {
                    var buffer = new char[4096];
                    uint length = FormatMessage(FORMAT_MESSAGE_FROM_HMODULE | FORMAT_MESSAGE_IGNORE_INSERTS, module, id, 0, buffer, (uint)buffer.Length, IntPtr.Zero);
                    if (length > 0) messages[id] = new string(buffer, 0, (int)length);
                }
            }
            finally
            {
                FreeLibrary(module);
            }
            return messages;
        }

        private const uint LOAD_LIBRARY_AS_DATAFILE = 0x2;
        private const uint LOAD_LIBRARY_AS_IMAGE_RESOURCE = 0x20;
        private const uint FORMAT_MESSAGE_IGNORE_INSERTS = 0x200;
        private const uint FORMAT_MESSAGE_FROM_HMODULE = 0x800;

        [DllImport("kernel32.dll", EntryPoint = "LoadLibraryExW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string lpLibFileName, IntPtr hFile, uint dwFlags);

        [DllImport("kernel32.dll")]
        private static extern bool FreeLibrary(IntPtr hLibModule);

        [DllImport("kernel32.dll", EntryPoint = "FormatMessageW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint FormatMessage(uint dwFlags, IntPtr lpSource, uint dwMessageId, uint dwLanguageId, [Out] char[] lpBuffer, uint nSize, IntPtr arguments);
    }

    public static class SfcClassifier
    {
        /// <summary>
        /// Classifies an SFC run: first by the message that sfc.exe printed, in any installed language, then by the CBS.log
        /// [SR] lines (always English), then by the known English and Portuguese texts. A result that nothing recognizes stays
        /// "Unknown": it is never reported as a clean system.
        /// </summary>
        public static string Classify(IReadOnlyList<string> consoleOutput, IReadOnlyList<string> cbsSrLines, SfcMessageCatalog messages = null)
        {
            string printed = messages?.Find(consoleOutput);
            if (printed != null) return printed;

            string sr = string.Join("\n", cbsSrLines ?? new string[0]);
            if (Matches(sr, @"Cannot repair member file|Could not reproject corrupted file|Cannot repair corrupted file|could not be repaired"))
                return "Unrepaired";
            if (Matches(sr, @"Repairing corrupted file|Repaired file|Repairing [1-9]\d* components"))
                return "Repaired";

            string text = string.Join(" ", consoleOutput ?? new string[0]);
            foreach (KeyValuePair<string, string> known in KnownTexts)
                if (Matches(text, known.Key)) return known.Value;
            return "Unknown";
        }

        /// <summary>Windows 11 texts in English and Portuguese, the most specific first.</summary>
        private static readonly KeyValuePair<string, string>[] KnownTexts =
        {
            Text(@"component metadata is corrupted|metadados do componente est[ãa]o corrompidos", "StoreCorrupt"),
            Text(@"unable to fix some|n[ãa]o (conseguiu|p[ôo]de|foi poss[íi]vel) (corrigir|reparar) alguns", "Unrepaired"),
            Text(@"successfully repaired|reparou com [êe]xito|reparou-os com [êe]xito|reparados com [êe]xito", "Repaired"),
            Text(@"system repair pending|reparo d[eo] sistema pendente", "PendingReboot"),
            Text(@"another servicing or repair operation|outro servi[çc]o ou opera[çc][ãa]o de reparo", "Busy"),
            Text(@"did not find any integrity violations|n[ãa]o encontrou nenhuma viola", "NoViolations"),
            Text(@"found integrity violations|encontrou viola[çc][õo]es de integridade", "CorruptionFound"),
            Text(@"could not (perform the requested operation|start the repair service)|n[ãa]o p[ôo]de (executar a oper|iniciar o servi[çc]o de reparo)", "Failed")
        };

        private static KeyValuePair<string, string> Text(string pattern, string code) => new KeyValuePair<string, string>(pattern, code);

        private static bool Matches(string text, string pattern)
            => Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
