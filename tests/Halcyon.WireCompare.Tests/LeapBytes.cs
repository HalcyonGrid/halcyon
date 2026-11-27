using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// The LEAP wire as the viewer speaks it, built by hand and independently of the driver's own codec, for the tests and the fake viewer: binary LLSD with its header, written the way the viewer's binary formatter does
    /// (big-endian integers and reals, a date in host order, a map as a count, keyed values and a closing brace), and a small reader of the notation the driver writes, mirroring the grammar of the viewer's notation parser.
    /// Nothing here is the driver's code, so a test that goes through both checks the driver against the format as read, not against itself.
    /// </summary>
    internal static class LeapBytes
    {
        public static byte[] Header { get; } = Encoding.ASCII.GetBytes("<? LLSD/Binary ?>\n");

        public static byte[] Str(string text, char code = 's')
        {
            byte[] raw = Encoding.UTF8.GetBytes(text);
            byte[] b = new byte[5 + raw.Length];
            b[0] = (byte)code;
            BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(1), (uint)raw.Length);
            raw.CopyTo(b, 5);
            return b;
        }

        public static byte[] Int(int v)
        {
            byte[] b = new byte[5];
            b[0] = (byte)'i';
            BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(1), v);
            return b;
        }

        public static byte[] Real(double v)
        {
            byte[] b = new byte[9];
            b[0] = (byte)'r';
            BinaryPrimitives.WriteDoubleBigEndian(b.AsSpan(1), v);
            return b;
        }

        public static byte[] Cat(params byte[][] parts)
        {
            return parts.SelectMany(p => p).ToArray();
        }

        public static byte[] Map(params (string key, byte[] value)[] pairs)
        {
            List<byte> b = new List<byte> { (byte)'{' };
            byte[] count = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(count, (uint)pairs.Length);
            b.AddRange(count);
            foreach ((string key, byte[] value) in pairs)
            {
                b.AddRange(Str(key, 'k'));
                b.AddRange(value);
            }

            b.Add((byte)'}');
            return b.ToArray();
        }

        public static byte[] Array(params byte[][] items)
        {
            List<byte> b = new List<byte> { (byte)'[' };
            byte[] count = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(count, (uint)items.Length);
            b.AddRange(count);
            foreach (byte[] item in items)
                b.AddRange(item);
            b.Add((byte)']');
            return b.ToArray();
        }

        /// <summary>A Python-style value (null, bool, int, long as real, double, string, dictionary, list, array of values) as binary LLSD.</summary>
        public static byte[] Encode(object value)
        {
            switch (value)
            {
                case null: return new[] { (byte)'!' };
                case bool t: return new[] { (byte)(t ? '1' : '0') };
                case int i: return Int(i);
                case long l: return Real(l);
                case double d: return Real(d);
                case float f: return Real(f);
                case string s: return Str(s);
                case Guid g: return Cat(new[] { (byte)'u' }, g.ToByteArray(bigEndian: true));
                case IDictionary<string, object> map: return Map(map.Select(p => (p.Key, Encode(p.Value))).ToArray());
                case IEnumerable<object> list: return Array(list.Select(Encode).ToArray());
                default: throw new ArgumentException("no LLSD form for " + value.GetType().Name);
            }
        }

        /// <summary>One message the viewer writes to the child: <c>&lt;length&gt;:&lt;header&gt;&lt;binary LLSD&gt;</c>, the length counting the header.</summary>
        public static byte[] Frame(string pump, object data)
        {
            byte[] body = Cat(Header, Map(("pump", Str(pump)), ("data", Encode(data))));
            return Cat(Encoding.ASCII.GetBytes(body.Length.ToString(CultureInfo.InvariantCulture) + ":"), body);
        }

        public static string Hex(byte[] bytes)
        {
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }

        public static byte[] FromHex(string hex)
        {
            return Convert.FromHexString(hex.Replace(" ", string.Empty));
        }

        // ---- A reader of LLSD notation, mirroring the grammar of the viewer's notation parser (what the child writes) ----

        /// <summary>Reads a notation value: maps and arrays as dictionaries and lists, 'text', iN, rN, true, false and !. Anything else is an error, as it would be for the viewer's parser.</summary>
        public static object ParseNotation(byte[] data)
        {
            NotationReader reader = new NotationReader(data);
            object value = reader.Value();
            if (reader.Position != data.Length)
                throw new FormatException("trailing bytes after the value");
            return value;
        }

        /// <summary>One frame the child wrote: <c>&lt;length&gt;:&lt;notation&gt;</c> in <paramref name="buffer"/> from <paramref name="offset"/>; null when the frame is not all there yet.</summary>
        public static (Dictionary<string, object> message, int next)? TryReadChildFrame(byte[] buffer, int offset)
        {
            int colon = System.Array.IndexOf(buffer, (byte)':', offset);
            if (colon < 0)
                return null;
            int length = int.Parse(Encoding.ASCII.GetString(buffer, offset, colon - offset), CultureInfo.InvariantCulture);
            if (buffer.Length < colon + 1 + length)
                return null;
            byte[] body = buffer.AsSpan(colon + 1, length).ToArray();
            return ((Dictionary<string, object>)ParseNotation(body), colon + 1 + length);
        }

        private sealed class NotationReader
        {
            private readonly byte[] _data;

            public NotationReader(byte[] data)
            {
                _data = data;
            }

            public int Position { get; private set; }

            private int Peek => Position < _data.Length ? _data[Position] : -1;

            private byte Get()
            {
                if (Position >= _data.Length)
                    throw new FormatException("notation ended early");
                return _data[Position++];
            }

            private void Skip()
            {
                while (Peek is ' ' or '\t' or '\n' or '\r')
                    Position++;
            }

            private string Quoted()
            {
                byte delimiter = Get();
                List<byte> raw = new List<byte>();
                while (true)
                {
                    byte c = Get();
                    if (c == delimiter)
                        return Encoding.UTF8.GetString(raw.ToArray());
                    if (c == '\\')
                    {
                        byte e = Get();
                        if (e == 'x')
                        {
                            string hex = ((char)Get()).ToString() + (char)Get();
                            raw.Add(Convert.ToByte(hex, 16));
                        }
                        else
                        {
                            raw.Add(e switch { (byte)'n' => (byte)'\n', (byte)'t' => (byte)'\t', (byte)'r' => (byte)'\r', _ => e });
                        }
                    }
                    else
                    {
                        raw.Add(c);
                    }
                }
            }

            private string Run(string allowed)
            {
                int start = Position;
                while (Peek >= 0 && allowed.IndexOf((char)Peek) >= 0)
                    Position++;
                return Encoding.ASCII.GetString(_data, start, Position - start);
            }

            public object Value()
            {
                Skip();
                switch (Peek)
                {
                    case '{':
                    {
                        Get();
                        Dictionary<string, object> map = new Dictionary<string, object>();
                        while (true)
                        {
                            Skip();
                            if (Peek == '}')
                            {
                                Get();
                                return map;
                            }

                            if (Peek == ',')
                            {
                                Get();
                                continue;
                            }

                            string key = Quoted();
                            Skip();
                            if (Get() != ':')
                                throw new FormatException("map key without ':'");
                            map[key] = Value();
                        }
                    }

                    case '[':
                    {
                        Get();
                        List<object> list = new List<object>();
                        while (true)
                        {
                            Skip();
                            if (Peek == ']')
                            {
                                Get();
                                return list;
                            }

                            if (Peek == ',')
                            {
                                Get();
                                continue;
                            }

                            list.Add(Value());
                        }
                    }

                    case '!':
                        Get();
                        return null;
                    case 't':
                    case 'f':
                    {
                        string word = Run("truefals");
                        return word switch { "true" => true, "false" => false, _ => throw new FormatException("bad boolean") };
                    }

                    case 'i':
                        Get();
                        return int.Parse(Run("-0123456789"), CultureInfo.InvariantCulture);
                    case 'r':
                        Get();
                        return double.Parse(Run("-+.0123456789eE"), CultureInfo.InvariantCulture);
                    case '\'':
                    case '"':
                        return Quoted();
                    default:
                        throw new FormatException("unexpected character at " + Position.ToString(CultureInfo.InvariantCulture));
                }
            }
        }
    }
}
