using System;
using System.Buffers.Binary;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Halcyon.WireCompare.Leap
{
    /// <summary>The viewer sent LLSD the codec will not read, or the driver was asked to write a value the notation cannot carry. The message is fixed text, never the data.</summary>
    internal sealed class LlsdException : Exception
    {
        public LlsdException(string message)
            : base(message)
        {
        }
    }

    /// <summary>An LLSD map in the order its keys were added (the order the notation is written in). Keys are unique; setting an existing key replaces its value.</summary>
    internal sealed class LlsdMap : IEnumerable<KeyValuePair<string, object>>
    {
        private readonly List<KeyValuePair<string, object>> _items = new List<KeyValuePair<string, object>>();
        private readonly Dictionary<string, int> _index = new Dictionary<string, int>(StringComparer.Ordinal);

        public int Count => _items.Count;

        public object this[string key]
        {
            get => TryGetValue(key, out object v) ? v : null;
            set
            {
                // A hash index: the duplicate check of a map of n keys is linear overall, so one large frame cannot hold the driver for minutes.
                if (_index.TryGetValue(key, out int i))
                {
                    _items[i] = new KeyValuePair<string, object>(key, value);
                }
                else
                {
                    _index[key] = _items.Count;
                    _items.Add(new KeyValuePair<string, object>(key, value));
                }
            }
        }

        public bool TryGetValue(string key, out object value)
        {
            if (_index.TryGetValue(key, out int i))
            {
                value = _items[i].Value;
                return true;
            }

            value = null;
            return false;
        }

        public bool ContainsKey(string key)
        {
            return TryGetValue(key, out _);
        }

        public IEnumerator<KeyValuePair<string, object>> GetEnumerator()
        {
            return _items.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }
    }

    /// <summary>
    /// The LLSD the LEAP protocol carries (llcommon/llleap.cpp, llsdserialize.cpp in the viewer): **binary in**, with its <c>&lt;? LLSD/Binary ?&gt;</c> header, which is what the viewer writes to the child's standard input,
    /// and **notation out**, which is the only form the viewer's parser accepts from a child. Values are CLR objects: null, bool, int, double (a real, and a date as seconds), string (a URI too), <c>byte[]</c>,
    /// <see cref="Guid"/>, <see cref="LlsdMap"/> and <c>List&lt;object&gt;</c>. The reader is **bounded**, because the viewer is untrusted input to a tool that holds a capture's directory: a depth, a node count and a declared
    /// size are checked against the bytes there are before anything is allocated for them.
    /// </summary>
    internal static class Llsd
    {
        /// <summary>The deepest nesting of maps and arrays the reader follows.</summary>
        public const int MaxDepth = 32;

        /// <summary>The most values (maps, arrays and scalars together) one message may hold.</summary>
        public const int MaxNodes = 200_000;

        private static readonly byte[] BinaryHeader = Encoding.ASCII.GetBytes("<? llsd/binary ?>");

        /// <summary>Reads one binary LLSD value, with or without its header line. Anything else after the value is refused.</summary>
        public static object ParseBinary(ReadOnlySpan<byte> data)
        {
            int position = 0;
            if (data.Length >= 2 && data[0] == (byte)'<' && data[1] == (byte)'?')
            {
                int end = data.IndexOf((byte)'\n');
                if (end < 0 || !IsBinaryHeader(data.Slice(0, end)))
                    throw new LlsdException("The LLSD header is not the binary one.");
                position = end + 1;
            }

            int nodes = 0;
            object value = Read(data, ref position, 0, ref nodes);
            if (position != data.Length)
                throw new LlsdException("There are bytes after the LLSD value.");
            return value;
        }

        private static bool IsBinaryHeader(ReadOnlySpan<byte> line)
        {
            string text = Encoding.ASCII.GetString(line).Trim().ToLowerInvariant();
            return text == "<? llsd/binary ?>";
        }

        private static ReadOnlySpan<byte> Take(ReadOnlySpan<byte> data, ref int position, long count)
        {
            if (count < 0 || count > data.Length - position)
                throw new LlsdException("The LLSD is truncated or declares more bytes than there are.");
            ReadOnlySpan<byte> slice = data.Slice(position, (int)count);
            position += (int)count;
            return slice;
        }

        private static uint ReadCount(ReadOnlySpan<byte> data, ref int position)
        {
            return BinaryPrimitives.ReadUInt32BigEndian(Take(data, ref position, 4));
        }

        private static string ReadText(ReadOnlySpan<byte> data, ref int position)
        {
            uint length = ReadCount(data, ref position);
            return Encoding.UTF8.GetString(Take(data, ref position, length));
        }

        private static object Read(ReadOnlySpan<byte> data, ref int position, int depth, ref int nodes)
        {
            if (depth > MaxDepth)
                throw new LlsdException("The LLSD is nested deeper than the limit.");
            if (++nodes > MaxNodes)
                throw new LlsdException("The LLSD holds more values than the limit.");
            byte code = Take(data, ref position, 1)[0];
            switch ((char)code)
            {
                case '!':
                    return null;
                case '1':
                    return true;
                case '0':
                    return false;
                case 'i':
                    return BinaryPrimitives.ReadInt32BigEndian(Take(data, ref position, 4));
                case 'r':
                    return BinaryPrimitives.ReadDoubleBigEndian(Take(data, ref position, 8));
                case 'd':
                    // The viewer writes a date's seconds in host order, not network order.
                    return BinaryPrimitives.ReadDoubleLittleEndian(Take(data, ref position, 8));
                case 'u':
                    return ToGuid(Take(data, ref position, 16));
                case 's':
                case 'l':
                    return ReadText(data, ref position);
                case 'b':
                {
                    uint length = ReadCount(data, ref position);
                    return Take(data, ref position, length).ToArray();
                }

                case '{':
                {
                    uint count = ReadCount(data, ref position);
                    // Every entry is at least a key marker, a length and a value: a count beyond what the bytes could hold is a lie.
                    if (count > (uint)(data.Length - position) / 6)
                        throw new LlsdException("The LLSD map declares more entries than the bytes can hold.");
                    LlsdMap map = new LlsdMap();
                    for (uint i = 0; i < count; i++)
                    {
                        if (Take(data, ref position, 1)[0] != (byte)'k')
                            throw new LlsdException("A map key is expected.");
                        string key = ReadText(data, ref position);
                        map[key] = Read(data, ref position, depth + 1, ref nodes);
                    }

                    if (Take(data, ref position, 1)[0] != (byte)'}')
                        throw new LlsdException("A map is not closed.");
                    return map;
                }

                case '[':
                {
                    uint count = ReadCount(data, ref position);
                    if (count > (uint)(data.Length - position))
                        throw new LlsdException("The LLSD array declares more items than the bytes can hold.");
                    List<object> list = new List<object>((int)Math.Min(count, 1024));
                    for (uint i = 0; i < count; i++)
                        list.Add(Read(data, ref position, depth + 1, ref nodes));
                    if (Take(data, ref position, 1)[0] != (byte)']')
                        throw new LlsdException("An array is not closed.");
                    return list;
                }

                default:
                    throw new LlsdException("A byte that starts no LLSD value.");
            }
        }

        private static Guid ToGuid(ReadOnlySpan<byte> b)
        {
            // The 16 bytes are the id in network order, as its hyphenated text reads.
            return new Guid(b, bigEndian: true);
        }

        /// <summary>The value as LLSD notation (UTF-8). A number outside the 32-bit integers, a real that is not finite and a type the notation has no form for are refused.</summary>
        public static byte[] ToNotation(object value)
        {
            StringBuilder b = new StringBuilder();
            int nodes = 0;
            Write(b, value, 0, ref nodes);
            return Encoding.UTF8.GetBytes(b.ToString());
        }

        private static void Write(StringBuilder b, object value, int depth, ref int nodes)
        {
            if (depth > MaxDepth || ++nodes > MaxNodes)
                throw new LlsdException("The value is larger than the limits of the notation writer.");
            switch (value)
            {
                case null:
                    b.Append('!');
                    return;
                case bool t:
                    b.Append(t ? "true" : "false");
                    return;
                case int i:
                    b.Append('i').Append(i.ToString(CultureInfo.InvariantCulture));
                    return;
                case long l:
                    if (l < int.MinValue || l > int.MaxValue)
                        throw new LlsdException("An LLSD integer is 32-bit.");
                    b.Append('i').Append(l.ToString(CultureInfo.InvariantCulture));
                    return;
                case double d:
                    WriteReal(b, d);
                    return;
                case float f:
                    WriteReal(b, f);
                    return;
                case string s:
                    Quote(b, s);
                    return;
                case Guid g:
                    b.Append('u').Append(g.ToString("D", CultureInfo.InvariantCulture));
                    return;
                case LlsdMap map:
                    b.Append('{');
                    bool first = true;
                    foreach (KeyValuePair<string, object> p in map)
                    {
                        if (!first)
                            b.Append(',');
                        first = false;
                        Quote(b, p.Key);
                        b.Append(':');
                        Write(b, p.Value, depth + 1, ref nodes);
                    }

                    b.Append('}');
                    return;
                case List<object> list:
                    b.Append('[');
                    for (int k = 0; k < list.Count; k++)
                    {
                        if (k > 0)
                            b.Append(',');
                        Write(b, list[k], depth + 1, ref nodes);
                    }

                    b.Append(']');
                    return;
                default:
                    throw new LlsdException("There is no LLSD notation for this value.");
            }
        }

        private static void WriteReal(StringBuilder b, double d)
        {
            if (!double.IsFinite(d))
                throw new LlsdException("LLSD notation has no NaN or infinity.");
            string text = d.ToString("R", CultureInfo.InvariantCulture);
            // A whole number keeps a decimal point: it is a real, whatever the shortest form says.
            if (text.IndexOfAny(new[] { '.', 'E', 'e' }) < 0)
                text += ".0";
            b.Append('r').Append(text);
        }

        private static void Quote(StringBuilder b, string text)
        {
            b.Append('\'');
            foreach (char c in text)
            {
                if (c == '\'' || c == '\\')
                    b.Append('\\').Append(c);
                else if (c < 0x20 || c == 0x7F)
                    b.Append("\\x").Append(((int)c).ToString("x2", CultureInfo.InvariantCulture));
                else
                    b.Append(c);
            }

            b.Append('\'');
        }
    }
}
