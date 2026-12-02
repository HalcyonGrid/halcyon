using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.OfflineMessages
{
    /// <summary>
    /// Reading a request body: a size-limited read, a repair of the one thing <c>System.Text.Json</c> will not parse (a lone surrogate written as an
    /// escape), and strict readers for each field, so a request that is wrong in any way is the fixed <c>400</c> and never an exception. Nothing here
    /// builds JSON or XML by joining strings; the serialiser writes every reply.
    /// </summary>
    internal static class OfflineJson
    {
        /// <summary>
        /// Reads at most <paramref name="limit"/> bytes of a body; null when there is more. The host's request limit stops it first
        /// (<see cref="OfflineEndpoints.MaxBodyBytes"/>); this keeps the route safe whatever the host is set to.
        /// </summary>
        public static async Task<byte[]> ReadBodyAsync(Stream body, int limit, CancellationToken cancellationToken)
        {
            using (MemoryStream buffer = new MemoryStream())
            {
                byte[] chunk = new byte[8192];
                int read;
                while ((read = await body.ReadAsync(chunk.AsMemory(), cancellationToken)) > 0)
                {
                    if (buffer.Length + read > limit)
                        return null;
                    buffer.Write(chunk, 0, read);
                }
                return buffer.ToArray();
            }
        }

        /// <summary>
        /// Replaces every escaped surrogate that has no partner (<c>\ud800</c> not followed by a low surrogate, a low surrogate on its own) with
        /// <c>�</c>, which is what text cleaning would do to the string it makes. The parser rejects such a string, and one resident's odd message
        /// must not be a refused request. A pair (<c>😀</c>) is kept. Works on the bytes: an escape is ASCII, and <c>\\u</c> (an escaped
        /// backslash followed by the letter u) is not an escape.
        /// </summary>
        public static byte[] ReplaceLoneSurrogateEscapes(byte[] json)
        {
            byte[] result = null;
            for (int i = 0; i < json.Length; i++)
            {
                if (json[i] != (byte)'\\' || i + 1 >= json.Length)
                    continue;

                if (json[i + 1] != (byte)'u')
                {
                    i++;                                   // another escape: the backslash and the character it escapes
                    continue;
                }

                if (!TryHex4(json, i + 2, out int unit))
                {
                    i++;
                    continue;
                }

                if (unit >= 0xD800 && unit <= 0xDBFF)
                {
                    if (i + 11 < json.Length && json[i + 6] == (byte)'\\' && json[i + 7] == (byte)'u' && TryHex4(json, i + 8, out int next) && next >= 0xDC00 && next <= 0xDFFF)
                    {
                        i += 11;                           // a pair
                        continue;
                    }
                    result = Replace(json, result, i);
                }
                else if (unit >= 0xDC00 && unit <= 0xDFFF)
                {
                    result = Replace(json, result, i);
                }

                i += 5;
            }

            return result ?? json;
        }

        private static byte[] Replace(byte[] original, byte[] copy, int at)
        {
            copy = copy ?? (byte[])original.Clone();
            copy[at + 2] = (byte)'f';
            copy[at + 3] = (byte)'f';
            copy[at + 4] = (byte)'f';
            copy[at + 5] = (byte)'d';
            return copy;
        }

        private static bool TryHex4(byte[] json, int at, out int value)
        {
            value = 0;
            if (at + 4 > json.Length)
                return false;
            for (int k = 0; k < 4; k++)
            {
                int digit = HexValue(json[at + k]);
                if (digit < 0)
                    return false;
                value = value * 16 + digit;
            }
            return true;
        }

        private static int HexValue(byte c)
        {
            if (c >= (byte)'0' && c <= (byte)'9') return c - (byte)'0';
            if (c >= (byte)'a' && c <= (byte)'f') return c - (byte)'a' + 10;
            if (c >= (byte)'A' && c <= (byte)'F') return c - (byte)'A' + 10;
            return -1;
        }

        /// <summary>Parses a body into its root object, or null when it is not JSON or not an object. Never throws.</summary>
        public static JsonDocument ParseObject(byte[] body)
        {
            try
            {
                JsonDocument document = JsonDocument.Parse(ReplaceLoneSurrogateEscapes(body), new JsonDocumentOptions { MaxDepth = 16 });
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                    return document;
                document.Dispose();
                return null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>A string field. Missing is <paramref name="defaultValue"/> unless it is null (required); any other kind is wrong.</summary>
        public static bool TryString(JsonElement obj, string name, string defaultValue, out string value)
        {
            value = defaultValue;
            if (!obj.TryGetProperty(name, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
                return defaultValue != null;
            if (element.ValueKind != JsonValueKind.String)
                return false;
            try
            {
                value = element.GetString();
                return true;
            }
            catch (InvalidOperationException)
            {
                // Bytes that are not UTF-8 inside the string (a lone surrogate written as an escape was repaired before the parse): a bad request.
                value = defaultValue;
                return false;
            }
        }

        public static bool TryGuid(JsonElement obj, string name, out string value)
        {
            value = null;
            if (!TryString(obj, name, null, out string text) || !Guid.TryParse(text, out Guid guid))
                return false;
            value = guid.ToString();
            return true;
        }

        public static bool TryBool(JsonElement obj, string name, bool defaultValue, out bool value)
        {
            value = defaultValue;
            if (!obj.TryGetProperty(name, out JsonElement element))
                return true;
            if (element.ValueKind == JsonValueKind.True || element.ValueKind == JsonValueKind.False)
            {
                value = element.GetBoolean();
                return true;
            }
            return false;
        }

        /// <summary>A whole number within a range; missing is the default.</summary>
        public static bool TryLong(JsonElement obj, string name, long defaultValue, long minimum, long maximum, out long value)
        {
            value = defaultValue;
            if (!obj.TryGetProperty(name, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
                return true;
            return element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out value) && value >= minimum && value <= maximum;
        }

        /// <summary>A coordinate: any JSON number that is finite as a float.</summary>
        public static bool TryFloat(JsonElement obj, string name, out float value)
        {
            value = 0f;
            if (!obj.TryGetProperty(name, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
                return true;
            return element.ValueKind == JsonValueKind.Number && element.TryGetSingle(out value) && !Single.IsNaN(value) && !Single.IsInfinity(value);
        }

        /// <summary>An array of whole numbers, at most <paramref name="limit"/> of them; missing is empty.</summary>
        public static bool TryIds(JsonElement obj, string name, int limit, out List<long> ids)
        {
            ids = new List<long>();
            if (!obj.TryGetProperty(name, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
                return true;
            if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() > limit)
                return false;
            foreach (JsonElement item in element.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt64(out long id) || id < 1)
                    return false;
                ids.Add(id);
            }
            return true;
        }

        public static bool IsBase64(string text)
        {
            return text.Length == 0 || Convert.TryFromBase64String(text, new byte[text.Length], out _);
        }

        /// <summary>The text of a number for a log line.</summary>
        public static string Number(long value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
