using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Rulix
{
    /// <summary>Writes the same object tree that MiniJson reads. Object keys are sorted, so equal data gives equal text.</summary>
    public static class JsonWriter
    {
        public static string Write(object value, ICollection<string> skipKeys = null)
        {
            var sb = new StringBuilder();
            Append(sb, value, skipKeys);
            return sb.ToString();
        }

        public static Dictionary<string, object> Obj(params object[] pairs)
        {
            var result = new Dictionary<string, object>();
            for (int i = 0; i + 1 < pairs.Length; i += 2) result[(string)pairs[i]] = pairs[i + 1];
            return result;
        }

        private static void Append(StringBuilder sb, object value, ICollection<string> skipKeys)
        {
            if (value == null) sb.Append("null");
            else if (value is string text) AppendString(sb, text);
            else if (value is bool flag) sb.Append(flag ? "true" : "false");
            else if (value is IDictionary<string, object> obj)
            {
                sb.Append('{');
                bool first = true;
                foreach (var key in obj.Keys.OrderBy(k => k, StringComparer.Ordinal))
                {
                    if (skipKeys != null && skipKeys.Contains(key)) continue;
                    if (!first) sb.Append(',');
                    first = false;
                    AppendString(sb, key);
                    sb.Append(':');
                    Append(sb, obj[key], skipKeys);
                }
                sb.Append('}');
            }
            else if (value is IEnumerable list)
            {
                sb.Append('[');
                bool first = true;
                foreach (var item in list)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    Append(sb, item, skipKeys);
                }
                sb.Append(']');
            }
            else
            {
                double number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                sb.Append(double.IsNaN(number) || double.IsInfinity(number) ? "0" : Val.FormatNumber(number));
            }
        }

        private static void AppendString(StringBuilder sb, string text)
        {
            sb.Append('"');
            foreach (char c in text)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
