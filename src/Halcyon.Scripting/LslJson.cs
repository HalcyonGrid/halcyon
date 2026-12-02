/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;
using Halcyon.Scripting.Shared.ScriptBase;

namespace Halcyon.Scripting
{
    /// <summary>
    /// Raised for text that cannot be read as JSON, even forgivingly. Its message is JSON_INVALID, because
    /// llList2Json hands an exception's message to the script as its result.
    /// </summary>
    internal sealed class LslJsonException : Exception
    {
        public LslJsonException() : base(ScriptBaseClass.JSON_INVALID) { }
    }

    internal enum JsonKind
    {
        Null,
        Boolean,
        /// <summary>A number written without a fraction or exponent; <see cref="JsonNode.Int"/> is clamped to an LSL integer.</summary>
        Integer,
        /// <summary>A number written with a fraction or exponent; <see cref="JsonNode.Real"/> may be an infinity.</summary>
        Real,
        String,
        Array,
        Object,
    }

    /// <summary>One value of a JSON document, with where it was written when that text is itself strict JSON.</summary>
    internal sealed class JsonNode
    {
        public JsonKind Kind;
        public bool Bool;
        /// <summary>A string's value, or a number's text (always strict JSON number text).</summary>
        public string Text;
        public int Int;
        public double Real;
        public List<JsonNode> Items;
        /// <summary>An object's members in the order written; a repeated key stays, the last one is the one found.</summary>
        public List<KeyValuePair<string, JsonNode>> Members;

        // Where the node was written, when the text there is strict JSON as it stands.
        internal string Source;
        internal int Start;
        internal int End;

        /// <summary>A container whose written text is given back as it was (llList2Json embeds a bracketed string as given).</summary>
        internal bool Verbatim;

        public static JsonNode Null() => new JsonNode { Kind = JsonKind.Null };
        public static JsonNode Boolean(bool value) => new JsonNode { Kind = JsonKind.Boolean, Bool = value };
        public static JsonNode String(string value) => new JsonNode { Kind = JsonKind.String, Text = value ?? string.Empty };
        public static JsonNode NewArray() => new JsonNode { Kind = JsonKind.Array, Items = new List<JsonNode>() };
        public static JsonNode NewObject() => new JsonNode { Kind = JsonKind.Object, Members = new List<KeyValuePair<string, JsonNode>>() };

        public static JsonNode FromInt(int value) =>
            new JsonNode { Kind = JsonKind.Integer, Int = value, Real = value, Text = value.ToString(CultureInfo.InvariantCulture) };

        public bool IsContainer => Kind == JsonKind.Array || Kind == JsonKind.Object;

        /// <summary>The member of an object by key (the last one written), or null.</summary>
        public JsonNode Member(string key)
        {
            for (int i = Members.Count - 1; i >= 0; i--)
            {
                if (string.Equals(Members[i].Key, key, StringComparison.Ordinal))
                {
                    return Members[i].Value;
                }
            }
            return null;
        }

        /// <summary>Sets a member: the last one written with that key is replaced, otherwise the member is added.</summary>
        public void SetMember(string key, JsonNode value)
        {
            for (int i = Members.Count - 1; i >= 0; i--)
            {
                if (string.Equals(Members[i].Key, key, StringComparison.Ordinal))
                {
                    Members[i] = new KeyValuePair<string, JsonNode>(key, value);
                    return;
                }
            }
            Members.Add(new KeyValuePair<string, JsonNode>(key, value));
        }

        public bool RemoveMember(string key)
        {
            bool removed = false;
            for (int i = Members.Count - 1; i >= 0; i--)
            {
                if (string.Equals(Members[i].Key, key, StringComparison.Ordinal))
                {
                    Members.RemoveAt(i);
                    removed = true;
                }
            }
            return removed;
        }
    }

    /// <summary>
    /// Reads JSON for the LSL JSON functions (llJson2List, llJsonGetValue, llJsonValueType, llJsonSetValue, llList2Json)
    /// and writes it. The reader is forgiving, the writer is strict (ADR scripting/0001, amended 2026-11-23): input
    /// that Second Life accepts is accepted wherever the reading is unambiguous, and everything Halcyon writes is
    /// well-formed JSON.
    /// </summary>
    /// <remarks>
    /// What the reader accepts beyond RFC 8259: single-quoted strings, raw control characters inside a string, a number
    /// written <c>.5</c>, <c>5.</c> or <c>1.e5</c>, integers of any size (an LSL integer is 32 bits, so the value is clamped
    /// and the text kept), a number too big for a float (it is an infinity), and a vertical tab or form feed as white space.
    /// What it does not accept, because the reading would be a guess: comments, trailing commas, missing values, text after
    /// the document, an unknown escape (<c>\q</c>), a short or non-hex <c>\u</c>, half of a surrogate pair, <c>1e+</c>,
    /// <c>01</c>, <c>+1</c>, <c>NaN</c>, <c>0x10</c>. A <c>\uXXXX</c> is decoded: Second Life leaves its text undecoded.
    /// </remarks>
    internal static class LslJson
    {
        // The depth any downstream walk of the tree can safely recurse to (a hostile document cannot exhaust the stack).
        private const int MaxDepth = 1000;

        /// <summary>The OSD-free string value; an empty string stays an empty string, distinct from null.</summary>
        public static JsonNode StringValue(string value)
        {
            return JsonNode.String(value);
        }

        // ---- reading ----

        /// <summary>
        /// Reads one JSON document. Returns null if the text is empty or only white space.
        /// </summary>
        /// <exception cref="LslJsonException">The text cannot be read as JSON.</exception>
        public static JsonNode Parse(string json)
        {
            var reader = new Reader(json);
            reader.SkipSpace();
            if (reader.AtEnd)
            {
                return null;
            }
            JsonNode root = reader.ReadValue(0);
            reader.SkipSpace();
            if (!reader.AtEnd)
            {
                throw new LslJsonException(); // text after the document
            }
            return root;
        }

        /// <summary>True for the white space the reader skips between tokens: JSON's four and, as Second Life does, vertical tab and form feed.</summary>
        internal static bool IsSpace(char c)
        {
            return c == ' ' || c == '\t' || c == '\n' || c == '\r' || c == '\v' || c == '\f';
        }

        /// <summary>The text without the white space the reader skips at either end.</summary>
        internal static string Trim(string text)
        {
            int start = 0;
            int end = text.Length;
            while (start < end && IsSpace(text[start])) start++;
            while (end > start && IsSpace(text[end - 1])) end--;
            return text.Substring(start, end - start);
        }

        private sealed class Reader
        {
            private readonly string s;
            private int pos;
            // Counts the forgiving reads made so far; a node whose count did not change while it was read is strict JSON as written.
            private int lenient;

            public Reader(string text)
            {
                s = text;
            }

            public bool AtEnd => pos >= s.Length;

            public void SkipSpace()
            {
                while (pos < s.Length)
                {
                    char c = s[pos];
                    if (c == ' ' || c == '\t' || c == '\n' || c == '\r')
                    {
                        pos++;
                    }
                    else if (c == '\v' || c == '\f')
                    {
                        lenient++;
                        pos++;
                    }
                    else
                    {
                        break;
                    }
                }
            }

            public JsonNode ReadValue(int depth)
            {
                if (pos >= s.Length)
                {
                    throw new LslJsonException();
                }
                int start = pos;
                int before = lenient;
                JsonNode node;
                char c = s[pos];
                switch (c)
                {
                case '{':
                    node = ReadObject(depth);
                    break;
                case '[':
                    node = ReadArray(depth);
                    break;
                case '"':
                case '\'':
                    node = JsonNode.String(ReadString());
                    break;
                case 't':
                    ReadWord("true");
                    node = JsonNode.Boolean(true);
                    break;
                case 'f':
                    ReadWord("false");
                    node = JsonNode.Boolean(false);
                    break;
                case 'n':
                    ReadWord("null");
                    node = JsonNode.Null();
                    break;
                default:
                    if (c == '-' || c == '.' || (c >= '0' && c <= '9'))
                    {
                        node = ReadNumber();
                        break;
                    }
                    throw new LslJsonException();
                }

                if (lenient == before)
                {
                    node.Source = s;
                    node.Start = start;
                    node.End = pos;
                }
                return node;
            }

            private void ReadWord(string word)
            {
                if (string.CompareOrdinal(s, pos, word, 0, word.Length) != 0)
                {
                    throw new LslJsonException();
                }
                pos += word.Length;
                // 'truex' is not true followed by something: whatever follows is checked by the container or the end of the document.
            }

            private JsonNode ReadObject(int depth)
            {
                if (depth >= MaxDepth)
                {
                    throw new LslJsonException();
                }
                pos++; // {
                JsonNode obj = JsonNode.NewObject();
                SkipSpace();
                if (pos < s.Length && s[pos] == '}')
                {
                    pos++;
                    return obj;
                }
                while (true)
                {
                    SkipSpace();
                    if (pos >= s.Length || (s[pos] != '"' && s[pos] != '\''))
                    {
                        throw new LslJsonException(); // a key is a quoted string
                    }
                    string key = ReadString();
                    SkipSpace();
                    if (pos >= s.Length || s[pos] != ':')
                    {
                        throw new LslJsonException();
                    }
                    pos++;
                    SkipSpace();
                    JsonNode value = ReadValue(depth + 1);
                    obj.Members.Add(new KeyValuePair<string, JsonNode>(key, value));
                    SkipSpace();
                    if (pos >= s.Length)
                    {
                        throw new LslJsonException();
                    }
                    if (s[pos] == ',')
                    {
                        pos++;
                        continue;
                    }
                    if (s[pos] == '}')
                    {
                        pos++;
                        return obj;
                    }
                    throw new LslJsonException();
                }
            }

            private JsonNode ReadArray(int depth)
            {
                if (depth >= MaxDepth)
                {
                    throw new LslJsonException();
                }
                pos++; // [
                JsonNode array = JsonNode.NewArray();
                SkipSpace();
                if (pos < s.Length && s[pos] == ']')
                {
                    pos++;
                    return array;
                }
                while (true)
                {
                    SkipSpace();
                    array.Items.Add(ReadValue(depth + 1));
                    SkipSpace();
                    if (pos >= s.Length)
                    {
                        throw new LslJsonException();
                    }
                    if (s[pos] == ',')
                    {
                        pos++;
                        continue;
                    }
                    if (s[pos] == ']')
                    {
                        pos++;
                        return array;
                    }
                    throw new LslJsonException();
                }
            }

            private string ReadString()
            {
                char quote = s[pos];
                if (quote == '\'')
                {
                    lenient++;
                }
                pos++;
                var sb = new StringBuilder();
                while (true)
                {
                    if (pos >= s.Length)
                    {
                        throw new LslJsonException(); // unterminated
                    }
                    char c = s[pos++];
                    if (c == quote)
                    {
                        break;
                    }
                    if (c != '\\')
                    {
                        if (c < ' ')
                        {
                            lenient++; // a raw control character: not JSON, but there is no doubt what it is
                        }
                        sb.Append(c);
                        continue;
                    }
                    if (pos >= s.Length)
                    {
                        throw new LslJsonException();
                    }
                    char e = s[pos++];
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
                    case '\'':
                        if (quote != '\'')
                        {
                            throw new LslJsonException();
                        }
                        lenient++;
                        sb.Append('\'');
                        break;
                    case 'u':
                    {
                        if (pos + 4 > s.Length)
                        {
                            throw new LslJsonException();
                        }
                        int unit = 0;
                        for (int i = 0; i < 4; i++)
                        {
                            int digit = HexValue(s[pos + i]);
                            if (digit < 0)
                            {
                                throw new LslJsonException();
                            }
                            unit = unit * 16 + digit;
                        }
                        pos += 4;
                        sb.Append((char)unit);
                        break;
                    }
                    default:
                        throw new LslJsonException(); // an escape that has no meaning is not guessed at
                    }
                }

                string result = sb.ToString();
                for (int i = 0; i < result.Length; i++)
                {
                    char c = result[i];
                    if (char.IsHighSurrogate(c) && i + 1 < result.Length && char.IsLowSurrogate(result[i + 1]))
                    {
                        i++;
                    }
                    else if (char.IsSurrogate(c))
                    {
                        throw new LslJsonException(); // half of a pair: there is no character to decode it to
                    }
                }
                return result;
            }

            private static int HexValue(char c)
            {
                if (c >= '0' && c <= '9') return c - '0';
                if (c >= 'a' && c <= 'f') return c - 'a' + 10;
                if (c >= 'A' && c <= 'F') return c - 'A' + 10;
                return -1;
            }

            private JsonNode ReadNumber()
            {
                int start = pos;
                bool negative = false;
                if (s[pos] == '-')
                {
                    negative = true;
                    pos++;
                }

                int intStart = pos;
                if (pos < s.Length && s[pos] == '0')
                {
                    pos++; // a leading zero stands alone
                }
                else
                {
                    while (pos < s.Length && s[pos] >= '0' && s[pos] <= '9') pos++;
                }
                string integerPart = s.Substring(intStart, pos - intStart);

                string fraction = null;
                if (pos < s.Length && s[pos] == '.')
                {
                    pos++;
                    int fracStart = pos;
                    while (pos < s.Length && s[pos] >= '0' && s[pos] <= '9') pos++;
                    fraction = s.Substring(fracStart, pos - fracStart);
                    if (integerPart.Length == 0 && fraction.Length == 0)
                    {
                        throw new LslJsonException(); // a lone point
                    }
                    if (integerPart.Length == 0 || fraction.Length == 0)
                    {
                        lenient++; // .5 and 5.
                    }
                }
                else if (integerPart.Length == 0)
                {
                    throw new LslJsonException(); // a lone minus
                }

                string exponent = null;
                if (pos < s.Length && (s[pos] == 'e' || s[pos] == 'E'))
                {
                    int expStart = pos;
                    pos++;
                    if (pos < s.Length && (s[pos] == '+' || s[pos] == '-')) pos++;
                    int digits = pos;
                    while (pos < s.Length && s[pos] >= '0' && s[pos] <= '9') pos++;
                    if (pos == digits)
                    {
                        throw new LslJsonException(); // 1e and 1e+ have no exponent to read
                    }
                    exponent = s.Substring(expStart, pos - expStart);
                }

                var node = new JsonNode();
                string text;
                if (fraction != null || exponent != null)
                {
                    text = (negative ? "-" : string.Empty)
                        + (integerPart.Length > 0 ? integerPart : "0")
                        + (fraction != null ? "." + (fraction.Length > 0 ? fraction : "0") : string.Empty)
                        + (exponent ?? string.Empty);
                    node.Kind = JsonKind.Real;
                    node.Text = text;
                    node.Real = double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
                    return node;
                }

                text = s.Substring(start, pos - start);
                node.Kind = JsonKind.Integer;
                node.Text = text;
                node.Int = ClampInteger(integerPart, negative);
                node.Real = double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
                return node;
            }

            // An LSL integer is 32 bits: a bigger one is the largest (or smallest) there is.
            private static int ClampInteger(string digits, bool negative)
            {
                if (digits.Length <= 10)
                {
                    long value = long.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);
                    if (negative)
                    {
                        value = -value;
                    }
                    if (value > int.MaxValue) return int.MaxValue;
                    if (value < int.MinValue) return int.MinValue;
                    return (int)value;
                }
                return negative ? int.MinValue : int.MaxValue;
            }
        }

        // ---- writing ----

        /// <summary>
        /// The text of a node as a script gets it back from llJsonGetValue or finds it embedded by llList2Json: a container or
        /// number written as strict JSON comes back exactly as it was written; one that was read forgivingly comes back as
        /// strict JSON.
        /// </summary>
        public static string Text(JsonNode node)
        {
            if (node.IsContainer && node.Source != null)
            {
                return node.Source.Substring(node.Start, node.End - node.Start);
            }
            return Serialize(node);
        }

        /// <summary>
        /// Writes a node as compact, strict JSON: every member is written (a false, 0 or "" is not left out), a number keeps the
        /// text it was written with, and a real that is not a finite number is null.
        /// </summary>
        public static string Serialize(JsonNode node)
        {
            var sb = new StringBuilder();
            Write(sb, node);
            return sb.ToString();
        }

        private static void Write(StringBuilder sb, JsonNode node)
        {
            switch (node.Kind)
            {
            case JsonKind.Boolean:
                sb.Append(node.Bool ? "true" : "false");
                break;
            case JsonKind.Integer:
                sb.Append(node.Text);
                break;
            case JsonKind.Real:
                sb.Append(node.Text);
                break;
            case JsonKind.String:
                if (node.Source != null)
                {
                    sb.Append(node.Source, node.Start, node.End - node.Start); // written as strict JSON, kept as written
                }
                else
                {
                    WriteString(sb, node.Text);
                }
                break;
            case JsonKind.Array:
                if (node.Verbatim && node.Source != null)
                {
                    sb.Append(node.Source, node.Start, node.End - node.Start);
                    break;
                }
                sb.Append('[');
                for (int i = 0; i < node.Items.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    Write(sb, node.Items[i]);
                }
                sb.Append(']');
                break;
            case JsonKind.Object:
                if (node.Verbatim && node.Source != null)
                {
                    sb.Append(node.Source, node.Start, node.End - node.Start);
                    break;
                }
                sb.Append('{');
                for (int i = 0; i < node.Members.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    WriteString(sb, node.Members[i].Key);
                    sb.Append(':');
                    Write(sb, node.Members[i].Value);
                }
                sb.Append('}');
                break;
            default:
                sb.Append("null");
                break;
            }
        }

        // \" \\ \/ \n \r \t \f \b and other control characters are escaped; everything else (non-ASCII too) is written as it is,
        // except that a surrogate with no partner becomes U+FFFD so the text stays valid. A slash is written \/ as Second Life does.
        internal static void WriteString(StringBuilder sb, string value)
        {
            sb.Append('"');
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                {
                    sb.Append(c).Append(value[++i]); // a real pair: one non-BMP character
                    continue;
                }
                if (char.IsSurrogate(c))
                {
                    sb.Append('�'); // a lone half: what UTF-8, and so the wire, would have made of it
                    continue;
                }
                switch (c)
                {
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\f': sb.Append("\\f"); break;
                case '\b': sb.Append("\\b"); break;
                case '"':
                case '\\':
                    sb.Append('\\').Append(c);
                    break;
                case '/':
                    sb.Append("\\/");
                    break;
                default:
                    if (c >= ' ')
                    {
                        sb.Append(c);
                    }
                    else
                    {
                        sb.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    }
                    break;
                }
            }
            sb.Append('"');
        }

        // ---- the text LSL gives for a float ----

        /// <summary>
        /// A float as six decimals, the way LSL prints one: the float's exact value rounded half to even (123456.789 is
        /// 123456.789062), so 1e+20 is 100000002004087734272.000000 and -0.0 is -0.000000. NaN and the infinities have no such
        /// text; the caller decides what to write for them.
        /// </summary>
        public static string SixDecimals(float value)
        {
            int bits = BitConverter.SingleToInt32Bits(value);
            bool negative = bits < 0;
            int exponent = (bits >> 23) & 0xFF;
            long mantissa = bits & 0x7FFFFF;
            if (exponent == 0)
            {
                exponent = 1; // subnormal
            }
            else
            {
                mantissa |= 0x800000;
            }
            exponent -= 150; // value = mantissa * 2^exponent

            BigInteger scaled; // value * 10^6, rounded half to even
            if (exponent >= 0)
            {
                scaled = (new BigInteger(mantissa) << exponent) * 1000000;
            }
            else
            {
                BigInteger numerator = new BigInteger(mantissa) * 1000000;
                BigInteger denominator = BigInteger.One << -exponent;
                scaled = BigInteger.DivRem(numerator, denominator, out BigInteger remainder);
                int compare = (remainder * 2).CompareTo(denominator);
                if (compare > 0 || (compare == 0 && !scaled.IsEven))
                {
                    scaled += 1;
                }
            }

            string digits = scaled.ToString(CultureInfo.InvariantCulture).PadLeft(7, '0');
            return (negative ? "-" : string.Empty) + digits.Substring(0, digits.Length - 6) + "." + digits.Substring(digits.Length - 6);
        }
    }
}
