using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace WinAutoRepair.Core
{
    /// <summary>
    /// Minimal JSON reader (RFC 8259) with no external dependencies, compatible with .NET Framework 4.8 and .NET 8+.
    /// Objects become Dictionary&lt;string, object&gt; (case-insensitive keys), arrays become List&lt;object&gt;,
    /// numbers become double, and true/false/null become bool/null.
    /// Used to read the GitHub Releases API and update manifests.
    /// </summary>
    public static class MiniJson
    {
        public static object Parse(string json)
        {
            if (json == null) throw new ArgumentNullException(nameof(json));
            int i = 0;
            object value = ReadValue(json, ref i, 0);
            SkipWs(json, ref i);
            if (i != json.Length) throw new FormatException($"Invalid JSON: trailing content at position {i}.");
            return value;
        }

        public static string GetString(object node, string key)
        {
            return node is Dictionary<string, object> d && d.TryGetValue(key, out object v) && v != null
                ? Convert.ToString(v, CultureInfo.InvariantCulture)
                : null;
        }

        public static bool GetBool(object node, string key)
        {
            return node is Dictionary<string, object> d && d.TryGetValue(key, out object v) && v is bool b && b;
        }

        public static List<object> GetArray(object node, string key)
        {
            return node is Dictionary<string, object> d && d.TryGetValue(key, out object v) ? v as List<object> : null;
        }

        private static object ReadValue(string s, ref int i, int depth)
        {
            if (depth > 64) throw new FormatException("Invalid JSON: maximum depth exceeded.");
            SkipWs(s, ref i);
            if (i >= s.Length) throw new FormatException("Invalid JSON: unexpected end of input.");

            char c = s[i];
            switch (c)
            {
                case '{': return ReadObject(s, ref i, depth);
                case '[': return ReadArray(s, ref i, depth);
                case '"': return ReadString(s, ref i);
                case 't': Expect(s, ref i, "true"); return true;
                case 'f': Expect(s, ref i, "false"); return false;
                case 'n': Expect(s, ref i, "null"); return null;
                default:
                    if (c == '-' || (c >= '0' && c <= '9')) return ReadNumber(s, ref i);
                    throw new FormatException($"Invalid JSON: unexpected character '{c}' at position {i}.");
            }
        }

        private static Dictionary<string, object> ReadObject(string s, ref int i, int depth)
        {
            var obj = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            i++; // {
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return obj; }

            while (true)
            {
                SkipWs(s, ref i);
                if (i >= s.Length || s[i] != '"') throw new FormatException($"Invalid JSON: expected key at position {i}.");
                string key = ReadString(s, ref i);
                SkipWs(s, ref i);
                if (i >= s.Length || s[i] != ':') throw new FormatException($"Invalid JSON: expected ':' at position {i}.");
                i++;
                obj[key] = ReadValue(s, ref i, depth + 1);
                SkipWs(s, ref i);
                if (i >= s.Length) throw new FormatException("Invalid JSON: unterminated object.");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == '}') { i++; return obj; }
                throw new FormatException($"Invalid JSON: expected ',' or '}}' at position {i}.");
            }
        }

        private static List<object> ReadArray(string s, ref int i, int depth)
        {
            var list = new List<object>();
            i++; // [
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return list; }

            while (true)
            {
                list.Add(ReadValue(s, ref i, depth + 1));
                SkipWs(s, ref i);
                if (i >= s.Length) throw new FormatException("Invalid JSON: unterminated array.");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == ']') { i++; return list; }
                throw new FormatException($"Invalid JSON: expected ',' or ']' at position {i}.");
            }
        }

        private static string ReadString(string s, ref int i)
        {
            var sb = new StringBuilder();
            i++; // "
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length) break;
                char e = s[i++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (i + 4 > s.Length) throw new FormatException("Invalid JSON: incomplete \\u escape.");
                        sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        i += 4;
                        break;
                    default:
                        throw new FormatException($"Invalid JSON: unknown escape '\\{e}'.");
                }
            }
            throw new FormatException("Invalid JSON: unterminated string.");
        }

        private static double ReadNumber(string s, ref int i)
        {
            int start = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            return double.Parse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private static void Expect(string s, ref int i, string literal)
        {
            if (string.CompareOrdinal(s, i, literal, 0, literal.Length) != 0)
                throw new FormatException($"Invalid JSON: expected '{literal}' at position {i}.");
            i += literal.Length;
        }

        private static void SkipWs(string s, ref int i)
        {
            while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n')) i++;
        }
    }
}
