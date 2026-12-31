using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using LibreMetaverse;

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>
    /// An object as text, field by field in declaration order: what a parser made of some bytes, written so that a golden file can hold it. Public fields and readable public
    /// properties, floats as round-trip text, byte arrays as hex, vectors and ids by their components. Nothing in it depends on the process (no addresses, no time, no order of a hash).
    /// </summary>
    internal static class ObjectDump
    {
        [ThreadStatic]
        private static Func<Type, IEnumerable<MemberInfo>> t_members;

        /// <summary>As <see cref="Of(object, string[])"/>, with the members of a type chosen by <paramref name="members"/> (the protobuf members of a contract, private ones too).</summary>
        public static string Of(object value, Func<Type, IEnumerable<MemberInfo>> members)
        {
            t_members = members;
            try
            {
                return Of(value);
            }
            finally
            {
                t_members = null;
            }
        }

        public static string Of(object value, params string[] skipMembers)
        {
            StringBuilder text = new StringBuilder();
            Write(text, value, 0, new HashSet<string>(skipMembers));
            return text.ToString();
        }

        public static string Hex(byte[] bytes, int length)
        {
            StringBuilder text = new StringBuilder();
            for (int i = 0; i < length; i += 32)
            {
                text.Append(i.ToString("x4", CultureInfo.InvariantCulture)).Append(':');
                for (int j = i; j < Math.Min(length, i + 32); j++)
                {
                    text.Append(' ').Append(bytes[j].ToString("x2", CultureInfo.InvariantCulture));
                }
                text.Append('\n');
            }
            return text.ToString();
        }

        public static string Float(double value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        private static void Write(StringBuilder text, object value, int depth, HashSet<string> skip)
        {
            string pad = new string(' ', depth * 2);
            if (value == null)
            {
                text.Append("null\n");
                return;
            }

            Type type = value.GetType();
            if (depth > 12)
            {
                text.Append("(too deep)\n");
            }
            else if (value is string s)
            {
                text.Append('"').Append(s.Replace("\\", "\\\\").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\0", "\\0")).Append("\"\n");
            }
            else if (value is byte[] bytes)
            {
                text.Append("byte[").Append(bytes.Length).Append("] ").Append(BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant()).Append('\n');
            }
            else if (value is float f)
            {
                text.Append("float ").Append(Float(f)).Append('\n');
            }
            else if (value is double d)
            {
                text.Append("double ").Append(Float(d)).Append('\n');
            }
            else if (value is bool || value is char || value is IConvertible && (type.IsPrimitive || type.IsEnum))
            {
                text.Append(type.IsEnum ? type.Name + "." : type.Name + " ").Append(Convert.ToString(value, CultureInfo.InvariantCulture)).Append('\n');
            }
            else if (value is UUID id)
            {
                text.Append("UUID ").Append(id.ToString()).Append('\n');
            }
            else if (value is Vector3 v3)
            {
                text.Append("Vector3 ").Append(Float(v3.X)).Append(' ').Append(Float(v3.Y)).Append(' ').Append(Float(v3.Z)).Append('\n');
            }
            else if (value is Vector4 v4)
            {
                text.Append("Vector4 ").Append(Float(v4.X)).Append(' ').Append(Float(v4.Y)).Append(' ').Append(Float(v4.Z)).Append(' ').Append(Float(v4.W)).Append('\n');
            }
            else if (value is Vector3d v3d)
            {
                text.Append("Vector3d ").Append(Float(v3d.X)).Append(' ').Append(Float(v3d.Y)).Append(' ').Append(Float(v3d.Z)).Append('\n');
            }
            else if (value is Quaternion q)
            {
                text.Append("Quaternion ").Append(Float(q.X)).Append(' ').Append(Float(q.Y)).Append(' ').Append(Float(q.Z)).Append(' ').Append(Float(q.W)).Append('\n');
            }
            else if (value is Color4 c)
            {
                text.Append("Color4 ").Append(Float(c.R)).Append(' ').Append(Float(c.G)).Append(' ').Append(Float(c.B)).Append(' ').Append(Float(c.A)).Append('\n');
            }
            else if (value is DateTime dt)
            {
                // A date read from the wire has no kind: ToUniversalTime would take it for this machine's local time, and the golden would hold only in the zone it was recorded in.
                DateTime utc = dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : dt;
                text.Append("DateTime ").Append(utc.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture)).Append('\n');
            }
            else if (value is Guid g)
            {
                text.Append("Guid ").Append(g.ToString()).Append('\n');
            }
            else if (value is Uri uri)
            {
                text.Append("Uri ").Append(uri.OriginalString).Append('\n');
            }
            else if (value is IDictionary dictionary)
            {
                List<string> keys = dictionary.Keys.Cast<object>().Select(k => Convert.ToString(k, CultureInfo.InvariantCulture)).OrderBy(k => k, StringComparer.Ordinal).ToList();
                text.Append(type.Name).Append('[').Append(dictionary.Count).Append("]\n");
                foreach (object key in dictionary.Keys.Cast<object>().OrderBy(k => Convert.ToString(k, CultureInfo.InvariantCulture), StringComparer.Ordinal))
                {
                    text.Append(pad).Append("  [").Append(Convert.ToString(key, CultureInfo.InvariantCulture)).Append("] = ");
                    Write(text, dictionary[key], depth + 2, skip);
                }
            }
            else if (value is IEnumerable enumerable && !(value is Delegate))
            {
                List<object> items = enumerable.Cast<object>().ToList();
                text.Append(type.Name).Append('[').Append(items.Count).Append("]\n");
                for (int i = 0; i < items.Count; i++)
                {
                    text.Append(pad).Append("  [").Append(i).Append("] = ");
                    Write(text, items[i], depth + 2, skip);
                }
            }
            else
            {
                text.Append(type.Name).Append('\n');
                foreach (MemberInfo member in Members(type))
                {
                    if (skip.Contains(member.Name))
                    {
                        continue;
                    }
                    object memberValue;
                    try
                    {
                        memberValue = member is FieldInfo field ? field.GetValue(value) : ((PropertyInfo)member).GetValue(value);
                    }
                    catch (TargetInvocationException e)
                    {
                        text.Append(pad).Append("  ").Append(member.Name).Append(" = (throws ").Append(e.InnerException.GetType().Name).Append(")\n");
                        continue;
                    }
                    text.Append(pad).Append("  ").Append(member.Name).Append(" = ");
                    Write(text, memberValue, depth + 1, skip);
                }
            }
        }

        private static IEnumerable<MemberInfo> Members(Type type)
        {
            if (t_members != null)
            {
                foreach (MemberInfo chosen in t_members(type))
                {
                    yield return chosen;
                }
                yield break;
            }
            foreach (FieldInfo field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                yield return field;
            }
            foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.CanRead && property.GetIndexParameters().Length == 0)
                {
                    yield return property;
                }
            }
        }
    }
}
