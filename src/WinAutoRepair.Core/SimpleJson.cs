using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace WinAutoRepair.Core
{
    /// <summary>
    /// Lightweight RFC-8259 JSON serializer with no external dependencies, for .NET Framework 4.8 and modern .NET.
    /// </summary>
    public static class SimpleJson
    {
        public static string Serialize(object value, bool indented = true)
        {
            var sb = new StringBuilder(1024);
            WriteValue(sb, value, indented, 0);
            return sb.ToString();
        }

        private static void WriteValue(StringBuilder sb, object value, bool indented, int depth)
        {
            if (value == null)
            {
                sb.Append("null");
                return;
            }

            if (value is string s)
            {
                WriteString(sb, s);
                return;
            }

            if (value is bool b)
            {
                sb.Append(b ? "true" : "false");
                return;
            }

            if (value is DateTime dt)
            {
                WriteString(sb, dt.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture));
                return;
            }

            if (value is Enum)
            {
                WriteString(sb, value.ToString());
                return;
            }

            if (value is int || value is long || value is short || value is byte ||
                value is uint || value is ulong || value is ushort || value is sbyte)
            {
                sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                return;
            }

            if (value is double d)
            {
                if (double.IsNaN(d) || double.IsInfinity(d)) sb.Append("null");
                else sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                return;
            }

            if (value is float f)
            {
                if (float.IsNaN(f) || float.IsInfinity(f)) sb.Append("null");
                else sb.Append(f.ToString("R", CultureInfo.InvariantCulture));
                return;
            }

            if (value is decimal dec)
            {
                sb.Append(dec.ToString(CultureInfo.InvariantCulture));
                return;
            }

            if (value is IDictionary dict)
            {
                WriteDictionary(sb, dict, indented, depth);
                return;
            }

            if (value is IEnumerable enumerable)
            {
                WriteArray(sb, enumerable, indented, depth);
                return;
            }

            WriteObject(sb, value, indented, depth);
        }

        private static void WriteString(StringBuilder sb, string text)
        {
            sb.Append('"');
            foreach (char c in text)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ')
                            sb.AppendFormat(CultureInfo.InvariantCulture, "\\u{0:x4}", (int)c);
                        else
                            sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        private static void WriteDictionary(StringBuilder sb, IDictionary dict, bool indented, int depth)
        {
            sb.Append('{');
            bool first = true;
            foreach (DictionaryEntry entry in dict)
            {
                if (!first) sb.Append(',');
                if (indented)
                {
                    sb.AppendLine();
                    sb.Append(' ', (depth + 1) * 2);
                }
                WriteString(sb, Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty);
                sb.Append(indented ? ": " : ":");
                WriteValue(sb, entry.Value, indented, depth + 1);
                first = false;
            }
            if (!first && indented)
            {
                sb.AppendLine();
                sb.Append(' ', depth * 2);
            }
            sb.Append('}');
        }

        private static void WriteArray(StringBuilder sb, IEnumerable items, bool indented, int depth)
        {
            sb.Append('[');
            bool first = true;
            foreach (object item in items)
            {
                if (!first) sb.Append(',');
                if (indented)
                {
                    sb.AppendLine();
                    sb.Append(' ', (depth + 1) * 2);
                }
                WriteValue(sb, item, indented, depth + 1);
                first = false;
            }
            if (!first && indented)
            {
                sb.AppendLine();
                sb.Append(' ', depth * 2);
            }
            sb.Append(']');
        }

        private static void WriteObject(StringBuilder sb, object obj, bool indented, int depth)
        {
            PropertyInfo[] props = obj.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
            sb.Append('{');
            bool first = true;
            foreach (PropertyInfo p in props)
            {
                if (!p.CanRead || p.GetIndexParameters().Length > 0) continue;
                object val = p.GetValue(obj, null);
                if (!first) sb.Append(',');
                if (indented)
                {
                    sb.AppendLine();
                    sb.Append(' ', (depth + 1) * 2);
                }
                string name = char.ToLowerInvariant(p.Name[0]) + p.Name.Substring(1);
                WriteString(sb, name);
                sb.Append(indented ? ": " : ":");
                WriteValue(sb, val, indented, depth + 1);
                first = false;
            }
            if (!first && indented)
            {
                sb.AppendLine();
                sb.Append(' ', depth * 2);
            }
            sb.Append('}');
        }
    }
}
