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
using System.Text;
using System.Text.Json;
using LibreMetaverse.StructuredData;
using OpenSim.Region.ScriptEngine.Shared.ScriptBase;

namespace InWorldz.Phlox.Engine
{
    /// <summary>
    /// Raised for text that is not JSON. Its message is JSON_INVALID, because llList2Json hands an
    /// exception's message to the script as its result.
    /// </summary>
    internal sealed class LslJsonException : Exception
    {
        public LslJsonException() : base(ScriptBaseClass.JSON_INVALID) { }
    }

    /// <summary>
    /// Reads JSON into OSD trees and writes OSD trees as JSON for the LSL JSON functions
    /// (llJson2List, llJsonGetValue, llJsonValueType, llJsonSetValue, llList2Json).
    /// </summary>
    /// <remarks>
    /// LitJson used to do this inside LibreMetaverse 1.x, with quirks scripts could observe. This is a
    /// breaking change on purpose: where LitJson differed from Second Life or was plainly wrong, the
    /// answer is now the sensible one. ADR scripting/0001 lists every difference; Fixtures/lsl-json-differences.txt
    /// pins each with its old result. The reader is System.Text.Json's; the writer is by hand because
    /// System.Text.Json's cannot write a quote as \" or 1.0 as 1.0.
    /// </remarks>
    internal static class LslJson
    {
        // LitJson recursed without limit; this keeps a hostile document from exhausting the stack
        // (the OSD tree is walked recursively by everything downstream) and is far deeper than any script writes.
        private const int MaxDepth = 1000;

        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        /// <summary>The OSD for a JSON string value. An empty string stays an empty string, distinct from null.</summary>
        public static OSD StringValue(string value)
        {
            return OSD.FromString(value ?? string.Empty);
        }

        /// <summary>
        /// Reads one JSON document (RFC 8259: no comments, no trailing commas, nothing after the value).
        /// Returns null if the text is empty or only white space.
        /// </summary>
        /// <exception cref="LslJsonException">The text is not JSON.</exception>
        public static OSD Parse(string json)
        {
            if (IsBlank(json))
            {
                return null;
            }

            byte[] bytes;
            try
            {
                bytes = StrictUtf8.GetBytes(json);
            }
            catch (EncoderFallbackException)
            {
                throw new LslJsonException(); // a lone surrogate cannot be written as UTF-8
            }

            var options = new JsonReaderOptions
            {
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = false,
                MaxDepth = MaxDepth,
            };
            var reader = new Utf8JsonReader(bytes, options);
            var open = new Stack<OSD>();
            OSD root = null;
            string key = null;

            try
            {
                while (reader.Read())
                {
                    OSD value;
                    switch (reader.TokenType)
                    {
                    case JsonTokenType.PropertyName:
                        key = reader.GetString();
                        continue;
                    case JsonTokenType.EndObject:
                    case JsonTokenType.EndArray:
                        open.Pop();
                        continue;
                    case JsonTokenType.StartObject:
                        value = new OSDMap();
                        break;
                    case JsonTokenType.StartArray:
                        value = new OSDArray();
                        break;
                    case JsonTokenType.String:
                        value = StringValue(reader.GetString());
                        break;
                    case JsonTokenType.Number:
                        value = NumberValue(Encoding.ASCII.GetString(reader.ValueSpan));
                        break;
                    case JsonTokenType.True:
                        value = OSD.FromBoolean(true);
                        break;
                    case JsonTokenType.False:
                        value = OSD.FromBoolean(false);
                        break;
                    case JsonTokenType.Null:
                        value = new OSD();
                        break;
                    default:
                        throw new LslJsonException();
                    }

                    if (open.Count == 0)
                    {
                        root = value;
                    }
                    else if (open.Peek() is OSDArray array)
                    {
                        array.Add(value);
                    }
                    else
                    {
                        ((OSDMap)open.Peek())[key] = value; // a repeated key keeps its first place and its last value
                    }

                    if (value is OSDMap || value is OSDArray)
                    {
                        open.Push(value);
                    }
                }

                if (root != null)
                {
                    return root; // the reader has checked that nothing but white space follows
                }
            }
            catch (JsonException)
            {
                throw new LslJsonException();
            }
            catch (InvalidOperationException)
            {
                throw new LslJsonException(); // an escape that is not valid UTF-16 (a lone \ud83d)
            }

            throw new LslJsonException();
        }

        // JSON white space: space, \t, \n and \r.
        private static bool IsBlank(string json)
        {
            foreach (char c in json)
            {
                if (c != ' ' && c != '\t' && c != '\n' && c != '\r')
                {
                    return false;
                }
            }
            return true;
        }

        // A number without a fraction or exponent that fits an int is an integer; everything else is a double
        // (LSL has no 64-bit integer, so 2147483648 is a float, not a byte array as LitJson's long became).
        private static OSD NumberValue(string text)
        {
            if (text.IndexOfAny(new[] { '.', 'e', 'E' }) < 0
                && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int integer))
            {
                return OSD.FromInteger(integer);
            }
            double real = double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
            if (double.IsInfinity(real))
            {
                throw new LslJsonException(); // 1e400 is not a number an LSL float can hold
            }
            return OSD.FromReal(real);
        }

        /// <summary>
        /// Writes an OSD tree as compact JSON: every member is written (a false, 0 or "" is not left out),
        /// reals always carry a '.' or an exponent, and a real that is not a finite number is written as null.
        /// </summary>
        public static string Serialize(OSD osd)
        {
            var sb = new StringBuilder();
            Write(sb, osd);
            return sb.ToString();
        }

        private static void Write(StringBuilder sb, OSD osd)
        {
            switch (osd.Type)
            {
            case OSDType.Boolean:
                sb.Append(osd.AsBoolean() ? "true" : "false");
                break;
            case OSDType.Integer:
                sb.Append(osd.AsInteger().ToString(CultureInfo.InvariantCulture));
                break;
            case OSDType.Real:
            {
                double real = osd.AsReal();
                if (double.IsNaN(real) || double.IsInfinity(real))
                {
                    sb.Append("null");
                    break;
                }
                string text = real.ToString(CultureInfo.InvariantCulture);
                sb.Append(text);
                if (text.IndexOf('.') == -1 && text.IndexOf('E') == -1)
                {
                    sb.Append(".0");
                }
                break;
            }
            case OSDType.String:
            case OSDType.UUID:
            case OSDType.Date:
            case OSDType.URI:
                WriteString(sb, osd.AsString());
                break;
            case OSDType.Array:
            {
                sb.Append('[');
                bool first = true;
                foreach (OSD item in (OSDArray)osd)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    Write(sb, item);
                }
                sb.Append(']');
                break;
            }
            case OSDType.Map:
            {
                sb.Append('{');
                bool first = true;
                foreach (KeyValuePair<string, OSD> member in (OSDMap)osd)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteString(sb, member.Key);
                    sb.Append(':');
                    Write(sb, member.Value);
                }
                sb.Append('}');
                break;
            }
            default:
                sb.Append("null");
                break;
            }
        }

        // \" \\ \n \r \t \f \b and other control characters are escaped; everything else (non-ASCII too) is written as it is,
        // except that a surrogate with no partner becomes U+FFFD so the text stays valid.
        private static void WriteString(StringBuilder sb, string value)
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
                    sb.Append('\uFFFD'); // a lone half: what UTF-8, and so the wire, would have made of it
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
    }
}
