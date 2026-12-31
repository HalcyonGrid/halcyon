using System;
using System.Collections;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>What Halcyon makes of the bytes it reads, as text: every value with the .NET type its handler will cast it to. Struct members are in name order (no order is promised).</summary>
    internal static class Dump
    {
        public static string Of(object value)
        {
            StringBuilder text = new StringBuilder();
            Write(text, value, 0);
            return text.ToString();
        }

        private static void Write(StringBuilder text, object value, int depth)
        {
            string pad = new string(' ', depth * 2);
            if (value == null)
            {
                text.Append(pad).Append("null\n");
            }
            else if (value is Hashtable table)
            {
                text.Append(pad).Append("Hashtable[").Append(table.Count).Append("]\n");
                foreach (string key in table.Keys.Cast<object>().Select(k => (string)k).OrderBy(k => k, StringComparer.Ordinal))
                {
                    text.Append(pad).Append("  ").Append(Quote(key)).Append(":\n");
                    Write(text, table[key], depth + 2);
                }
            }
            else if (value is ArrayList list)
            {
                text.Append(pad).Append("ArrayList[").Append(list.Count).Append("]\n");
                foreach (object item in list)
                {
                    Write(text, item, depth + 1);
                }
            }
            else if (value is byte[] bytes)
            {
                text.Append(pad).Append("Byte[").Append(bytes.Length).Append("] ").Append(BitConverter.ToString(bytes)).Append('\n');
            }
            else if (value is string s)
            {
                text.Append(pad).Append("String ").Append(s.Length > 400 ? Quote(s.Substring(0, 40)) + " ... length " + s.Length + " sha1 " + Hash(s) : Quote(s)).Append('\n');
            }
            else if (value is DateTime d)
            {
                text.Append(pad).Append("DateTime ").Append(d.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", CultureInfo.InvariantCulture)).Append(" kind=").Append(d.Kind).Append('\n');
            }
            else if (value is double dbl)
            {
                text.Append(pad).Append("Double ").Append(dbl.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
            }
            else if (value is IFormattable f)
            {
                text.Append(pad).Append(value.GetType().Name).Append(' ').Append(f.ToString(null, CultureInfo.InvariantCulture)).Append('\n');
            }
            else
            {
                text.Append(pad).Append(value.GetType().FullName).Append(' ').Append(value).Append('\n');
            }
        }

        private static string Hash(string s)
        {
            using (System.Security.Cryptography.SHA1 sha = System.Security.Cryptography.SHA1.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(s))).Replace("-", "").ToLowerInvariant();
            }
        }

        private static string Quote(string s)
        {
            StringBuilder q = new StringBuilder("\"");
            foreach (char c in s)
            {
                if (c < ' ' || c == '"' || c == '\\' || c > '~')
                {
                    q.Append("\\u").Append(((int)c).ToString("x4"));
                }
                else
                {
                    q.Append(c);
                }
            }
            return q.Append('"').ToString();
        }
    }
}
