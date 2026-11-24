using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using LibreMetaverse;
using Halcyon.Phlox.Types;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The little notation of the LSL JSON fixture files (Fixtures/lsl-json*.txt) and the code that runs one line of it
    /// against the five functions. Read the header of a fixture for the format.
    /// </summary>
    internal static class LslJsonNotation
    {
        public static string RepositoryRoot()
        {
            DirectoryInfo dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Halcyon.slnx")))
                dir = dir.Parent;
            Assert.That(dir, Is.Not.Null);
            return dir.FullName;
        }

        /// <summary>The case lines of a fixture file (not the comments or blank lines) with their line numbers.</summary>
        public static IEnumerable<KeyValuePair<int, string>> FixtureLines(string fixture)
        {
            int number = 0;
            foreach (string line in File.ReadAllLines(Path.Combine(RepositoryRoot(), "tests/Halcyon.Scripting.Tests/Fixtures", fixture), Encoding.UTF8))
            {
                number++;
                if (line.Length == 0 || line[0] == '#')
                    continue;
                yield return new KeyValuePair<int, string>(number, line);
            }
        }

        // The first " => " outside a quoted string.
        public static int FindArrow(string line)
        {
            int i = 0;
            while (i < line.Length)
            {
                if (line[i] == '"')
                {
                    ReadQuoted(line, ref i);
                    continue;
                }
                if (string.CompareOrdinal(line, i, " => ", 0, 4) == 0)
                    return i;
                i++;
            }
            throw new FormatException("no ' => ' in " + line);
        }

        /// <summary>
        /// Runs the call part of a fixture line ("KIND input [specifiers] [value]") and returns the answer in the notation of the
        /// part after " => ". A list's floats are written as R (the float's own shortest text) or, with
        /// <paramref name="sixDecimals"/>, as the six-decimal text LSL gives for a float.
        /// </summary>
        public static string Run(LSLSystemAPI api, string call, bool sixDecimals = false)
        {
            int i = call.IndexOf(' ');
            string kind = call.Substring(0, i);
            i++;
            switch (kind)
            {
                case "J2L":
                {
                    string text = ReadQuoted(call, ref i);
                    return FormatList(api.llJson2List(text), sixDecimals);
                }
                case "GET":
                case "TYPE":
                {
                    string json = ReadQuoted(call, ref i);
                    LSLList spec = new LSLList(ReadSpec(call, ref i));
                    string result = kind == "GET" ? api.llJsonGetValue(json, spec) : api.llJsonValueType(json, spec);
                    return Quote(result);
                }
                case "SET":
                {
                    string json = ReadQuoted(call, ref i);
                    LSLList spec = new LSLList(ReadSpec(call, ref i));
                    i++;
                    string value = ReadQuoted(call, ref i);
                    return Quote(api.llJsonSetValue(json, spec, value));
                }
                case "L2J":
                {
                    string type = ReadQuoted(call, ref i);
                    i++;
                    LSLList items = new LSLList(ReadSpec(call, ref i));
                    return Quote(api.llList2Json(type, items));
                }
                default:
                    throw new FormatException("unknown kind " + kind);
            }
        }

        public static string ReadQuoted(string s, ref int i)
        {
            if (s[i] != '"')
                throw new FormatException("expected a quote at " + i + " in " + s);
            var sb = new StringBuilder();
            i++;
            while (s[i] != '"')
            {
                char c = s[i++];
                if (c != '\\')
                {
                    sb.Append(c);
                    continue;
                }
                char e = s[i++];
                if (e == 'u')
                {
                    sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                    i += 4;
                }
                else
                {
                    sb.Append(e);
                }
            }
            i++;
            return sb.ToString();
        }

        public static string Quote(string s)
        {
            if (s == null)
                return "<null>";
            var sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                if (c == '"') sb.Append("\\\"");
                else if (c == '\\') sb.Append("\\\\");
                else if (c >= ' ' && c <= '~') sb.Append(c);
                else sb.Append("\\u").Append(((int)c).ToString("x4"));
            }
            return sb.Append('"').ToString();
        }

        // [s"a",i0,f1.5,v<1, 2, 3>,r<0, 0, 0, 1>] -> the objects an LSL list holds. A k"..." (a key) is a string in a list here.
        public static object[] ReadSpec(string s, ref int i)
        {
            while (s[i] == ' ') i++;
            if (s[i] != '[')
                throw new FormatException("expected [ at " + i + " in " + s);
            i++;
            var items = new List<object>();
            while (s[i] != ']')
            {
                if (s[i] == ',') { i++; continue; }
                char tag = s[i++];
                switch (tag)
                {
                    case 's':
                    case 'k':
                        items.Add(ReadQuoted(s, ref i));
                        break;
                    case 'i':
                    case 'f':
                    {
                        int start = i;
                        while (s[i] != ',' && s[i] != ']') i++;
                        string token = s.Substring(start, i - start);
                        if (tag == 'i') items.Add(int.Parse(token, CultureInfo.InvariantCulture));
                        else items.Add(token == "nan" ? float.NaN : token == "inf" ? float.PositiveInfinity : token == "-inf" ? float.NegativeInfinity : float.Parse(token, CultureInfo.InvariantCulture));
                        break;
                    }
                    case 'v':
                    case 'r':
                    {
                        int end = s.IndexOf('>', i);
                        float[] n = s.Substring(i + 1, end - i - 1).Split(',').Select(p => float.Parse(p.Trim(), CultureInfo.InvariantCulture)).ToArray();
                        i = end + 1;
                        if (tag == 'v') items.Add(new Vector3(n[0], n[1], n[2]));
                        else items.Add(new Quaternion(n[0], n[1], n[2], n[3]));
                        break;
                    }
                    default:
                        throw new FormatException("unknown element tag " + tag + " in " + s);
                }
            }
            i++;
            return items.ToArray();
        }

        public static string FormatElement(object o, bool sixDecimals)
        {
            switch (o)
            {
                case string s: return "s" + Quote(s);
                case int n: return "i" + n.ToString(CultureInfo.InvariantCulture);
                case float f: return "f" + (sixDecimals ? SixDecimals(f) : f.ToString("R", CultureInfo.InvariantCulture));
                case Vector3 v: return "v" + v;
                case Quaternion q: return "r" + q;
                default: return o.GetType().Name + ":" + o;
            }
        }

        // The text LSL prints for a float in a list a script reads back (NaN and the infinities as Second Life prints them).
        private static string SixDecimals(float f)
        {
            if (float.IsNaN(f)) return "NaN";
            if (float.IsPositiveInfinity(f)) return "Infinity";
            if (float.IsNegativeInfinity(f)) return "-Infinity";
            return LslJson.SixDecimals(f);
        }

        public static string FormatList(LSLList list, bool sixDecimals)
        {
            return "[" + string.Join(", ", list.Data.Select(o => FormatElement(o, sixDecimals))) + "]";
        }
    }
}
