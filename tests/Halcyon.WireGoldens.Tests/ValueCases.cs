using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Text;

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>
    /// The values Halcyon's handlers and clients put into a message, one case each, named after what they exercise. Every case is written as a request parameter and as a response
    /// value, in every form the code has (indented text, the bytes a client sends, the bytes a server sends), and recorded in Golden/library/. Structs are in an ordered collection
    /// so that the member order is recorded too; Halcyon's own messages are built in Hashtables (<see cref="MessageGoldenTests"/> sorts those).
    /// </summary>
    internal static class ValueCases
    {
        public static readonly DateTime When = new DateTime(2024, 3, 9, 7, 5, 3, DateTimeKind.Utc);

        public static OrderedDictionary Struct(params object[] namesAndValues)
        {
            OrderedDictionary table = new OrderedDictionary();
            for (int i = 0; i < namesAndValues.Length; i += 2)
            {
                table[(string)namesAndValues[i]] = namesAndValues[i + 1];
            }
            return table;
        }

        public static ArrayList Array(params object[] items)
        {
            return new ArrayList(items);
        }

        public static IEnumerable<KeyValuePair<string, Func<object>>> All()
        {
            // strings
            yield return Case("string-simple", () => "hello");
            yield return Case("string-empty", () => "");
            yield return Case("string-null", () => null);
            yield return Case("string-unicode", () => "caf\u00e9 \u2603 \U0001F600 \u65e5\u672c\u8a9e \u0627\u0644\u0639\u0631\u0628\u064a\u0629 \u00fc\u00df \u0e01 \ud55c");
            yield return Case("string-escapes", () => "a & b < c > d \" e ' f &amp; &#65; ]]> <![CDATA[x]]>");
            yield return Case("string-markup", () => "<methodCall><methodName>x</methodName></methodCall>");
            yield return Case("string-whitespace", () => "  leading\ttab\nline\r\ncrlf\rcr  trailing  ");
            yield return Case("string-only-spaces", () => "   ");
            yield return Case("string-control-chars", () => Chars(7, 1, 0x1b, 0x7f, 0x85, 0x2028, 0x2029, 0xa0, 0xfeff, 0xffff));
            yield return Case("string-lone-surrogate", () => "a\ud800b");
            yield return Case("string-long", () => new string('x', 100000));
            yield return Case("string-uuid", () => "d1a70e5b-6b6c-4a8e-9a43-5f4e6b0c9f10");

            // integers
            yield return Case("int-zero", () => 0);
            yield return Case("int-small", () => 42);
            yield return Case("int-negative", () => -7);
            yield return Case("int-max", () => int.MaxValue);
            yield return Case("int-min", () => int.MinValue);
            // types the writer has no tag for (the 3.2 writer wrote an empty value for each)
            yield return Case("large-integer-long", () => 5000000000L);
            yield return Case("large-integer-ulong-region-handle", () => 1099511627776000UL);
            yield return Case("integer-uint", () => 4000000000u);
            yield return Case("integer-short", () => (short)12);
            yield return Case("integer-byte", () => (byte)200);
            yield return Case("float-single", () => 1.5f);
            yield return Case("decimal", () => 12.5m);
            yield return Case("guid", () => new Guid("d1a70e5b-6b6c-4a8e-9a43-5f4e6b0c9f10"));
            yield return Case("enum", () => DayOfWeek.Friday);
            yield return Case("char", () => 'x');

            // double
            yield return Case("double-fraction", () => 3.25d);
            yield return Case("double-whole", () => 1.0d);
            yield return Case("double-tenth", () => 0.1d);
            yield return Case("double-third", () => 1.0d / 3.0d);
            yield return Case("double-negative-zero", () => -0.0d);
            yield return Case("double-large", () => 1e21d);
            yield return Case("double-small", () => 1.5e-9d);
            yield return Case("double-max", () => double.MaxValue);
            yield return Case("double-epsilon", () => double.Epsilon);
            yield return Case("double-nan", () => double.NaN);
            yield return Case("double-infinity", () => double.PositiveInfinity);
            yield return Case("double-precise", () => 123456789.123456789d);

            // boolean
            yield return Case("boolean-true", () => true);
            yield return Case("boolean-false", () => false);

            // date
            yield return Case("date-utc", () => When);
            yield return Case("date-local-kind", () => new DateTime(2024, 3, 9, 7, 5, 3, DateTimeKind.Local));
            yield return Case("date-unspecified-kind", () => new DateTime(2024, 3, 9, 7, 5, 3, DateTimeKind.Unspecified));
            yield return Case("date-milliseconds", () => new DateTime(2024, 12, 31, 23, 59, 59, 999, DateTimeKind.Utc));
            yield return Case("date-min", () => DateTime.MinValue);
            yield return Case("date-max", () => DateTime.MaxValue);
            yield return Case("date-epoch", () => new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            yield return Case("date-offset", () => new DateTimeOffset(2024, 3, 9, 7, 5, 3, TimeSpan.FromHours(2)));

            // base64
            yield return Case("base64-empty", () => new byte[0]);
            yield return Case("base64-five-bytes", () => new byte[] { 0, 1, 2, 250, 255 });
            yield return Case("base64-padding-one", () => new byte[] { 1, 2, 3, 4 });
            yield return Case("base64-padding-two", () => new byte[] { 1, 2, 3, 4, 5 });
            yield return Case("base64-3000-bytes", () => Sequence(3000));

            // arrays
            yield return Case("array-empty", () => new ArrayList());
            yield return Case("array-mixed", () => Array(1, "two", false, 4.5d, When, new byte[] { 9 }));
            yield return Case("array-of-arrays", () => Array(Array(1, 2), new ArrayList(), Array(Array("deep"))));
            yield return Case("array-with-null", () => Array("a", null, "b"));
            yield return Case("array-of-structs", () => Array(Struct("k", 1), Struct("k", 2), new OrderedDictionary()));
            yield return Case("array-generic-list-object", () => new List<object> { 1, "x" });
            yield return Case("array-generic-list-string", () => new List<string> { "a", "b" });
            yield return Case("array-generic-list-int", () => new List<int> { 1, 2, 3 });
            yield return Case("array-object-array", () => new object[] { 1, "x", null });
            yield return Case("array-string-array", () => new[] { "a", "b" });
            yield return Case("array-int-array", () => new[] { 1, 2 });
            yield return Case("array-many", () => Many(500));

            // structs
            yield return Case("struct-empty", () => new OrderedDictionary());
            yield return Case("struct-empty-hashtable", () => new Hashtable());
            yield return Case("struct-ordered", () => Struct("zeta", 1, "alpha", "two", "mid", true, "AAA", 4.5d));
            yield return Case("struct-nested", () => Struct("outer", Struct("inner", Struct("leaf", "x"), "list", Array(1, 2)), "tail", 7));
            yield return Case("struct-with-null", () => Struct("a", null, "b", "x"));
            yield return Case("struct-names-need-escaping", () => Struct("a&b", 1, "c<d>", 2, "e\"f", 3, "caf\u00e9", 4, "", 5, " spaced name ", 6));
            yield return Case("struct-generic-dictionary", () => new Dictionary<string, object> { { "z", 1 }, { "a", "x" }, { "m", Array(true) } });
            yield return Case("struct-generic-dictionary-string", () => new Dictionary<string, string> { { "k1", "v1" }, { "k2", "v2" } });
            yield return Case("struct-non-string-key", () => new Hashtable { { 1, "one" } });
            yield return Case("struct-uuid-key", () => new Hashtable { { Guid.Empty, "zero" } });
            yield return Case("struct-single-member-hashtable", () => new Hashtable { { "only", "one" } });
            yield return Case("struct-member-types", () => Struct("s", "text", "i", 42, "neg", -7, "b", true, "d", 3.25d, "t", When, "bin", new byte[] { 0, 1, 2, 250, 255 }, "n", Struct("name", "Test & <Resident>", "list", Array(1, "two", false))));
            yield return Case("struct-big", () => BigStruct(300));
        }

        private static KeyValuePair<string, Func<object>> Case(string name, Func<object> make)
        {
            return new KeyValuePair<string, Func<object>>(name, make);
        }

        /// <summary>The text of the given UTF-16 code units, each between letters.</summary>
        private static string Chars(params int[] units)
        {
            StringBuilder text = new StringBuilder("start");
            foreach (int unit in units)
            {
                text.Append((char)unit).Append('.');
            }
            return text.ToString();
        }

        private static byte[] Sequence(int count)
        {
            byte[] bytes = new byte[count];
            for (int i = 0; i < count; i++)
            {
                bytes[i] = (byte)(i * 7);
            }
            return bytes;
        }

        private static ArrayList Many(int count)
        {
            ArrayList list = new ArrayList();
            for (int i = 0; i < count; i++)
            {
                list.Add(i);
            }
            return list;
        }

        private static OrderedDictionary BigStruct(int count)
        {
            OrderedDictionary table = new OrderedDictionary();
            for (int i = 0; i < count; i++)
            {
                table["member" + i] = "value " + i;
            }
            return table;
        }
    }
}
