// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Text;
using LibreMetaverse.StructuredData;

namespace Halcyon.Framework
{
    /// <summary>
    /// The one guard for LLSD that comes from a viewer or a file (handoff brief 16 for the settings assets of EEP, brief 17 stage b for material assets; it lives in the framework so that the
    /// asset store's checks can use it, and there is no second copy). What a request that carries LLSD from a viewer is held to before any parser reads it: its size, its text format and how deeply it nests are measured on the
    /// bytes themselves, as defence in depth: the LLSD library's notation and XML parsers each stop at a nesting depth of their own and throw ("Maximum nesting depth exceeded"), so a few kilobytes of
    /// "[[[[[[" is an exception there, not a crash; counting first keeps the limit Halcyon's own (16, the most any settings document needs), costs no parse of a document that is refused, and does not depend on the library keeping that guard. Only LLSD notation
    /// and LLSD XML are accepted (the viewer writes notation, with its header line; binary is refused), and an XML document type declaration or an entity is refused so no parser
    /// has an entity to expand. The result is parsed with the library; a result that parsed is then walked once more with its own depth and node limits.
    /// </summary>
    public static class LlsdGuard
    {
        public const int MaxDepth = 16;

        /// <summary>
        /// The most values one document may hold (every map, array and scalar), sized from measured frames and the day cycle limits (<see cref="SettingsAsset.MaxFrames"/>). Measured: the shipped sky frame is 105
        /// nodes and the water 26; the largest sky a viewer can make is the shipped one with each of the three atmosphere configurations at <see cref="SettingsAsset.MaxLayers"/> layers (a layer is a map of five numbers,
        /// six with anisotropy): 105 - 28 + 49 + 49 + 57 = 232, rounded up to <see cref="MaxFrameNodes"/> for a few extra keys. Arithmetic: 300 frames x 250 = 75000, plus the structure (5 tracks x 56 keys x 3 nodes = 840,
        /// and the maps around them, within <see cref="MaxStructureNodes"/>), is 76000; twice that, 152000, is the limit, so the largest realistic day fits with 100% to spare. The byte limit
        /// (<see cref="SettingsAsset.MaxBytes"/>, 512 KiB) still bounds what is read and parsed first; this bounds the tree a terse document (two bytes a value in notation) could build from it:
        /// at most 152000 nodes, a few MiB, not a quarter of a million.
        /// </summary>
        public const int MaxNodes = 2 * (MaxDayFrames * MaxFrameNodes + MaxStructureNodes);

        /// <summary>The most frames a day cycle may hold (the settings asset check's <c>SettingsAsset.MaxFrames</c> takes its value from here, so the node limit and the check cannot drift apart).</summary>
        public const int MaxDayFrames = 300;

        /// <summary>The nodes of the largest sky frame a viewer makes (232 measured), with room for a few keys it does not know.</summary>
        public const int MaxFrameNodes = 250;

        /// <summary>The nodes of a day cycle around its frames: its tracks (5 of 56 keys, 3 nodes a key) and its own keys.</summary>
        public const int MaxStructureNodes = 1000;

        public const int MaxStringLength = 1024;

        /// <summary>The text of <paramref name="data"/> without its LLSD header line, and which of the two formats it is. False with a reason that names nothing of the input.</summary>
        public static bool TryRead(byte[] data, int maxBytes, out string body, out bool isXml, out string error)
        {
            body = null;
            isXml = false;
            error = null;

            if (data == null || data.Length == 0)
            {
                error = "The settings are empty.";
                return false;
            }
            if (data.Length > maxBytes)
            {
                error = "The settings are larger than " + (maxBytes / 1024) + " KiB.";
                return false;
            }

            string text;
            try
            {
                text = new UTF8Encoding(false, true).GetString(data);
            }
            catch (ArgumentException)
            {
                error = "The settings are not UTF-8 text.";
                return false;
            }

            return TryStrip(text, out body, out isXml, out error);
        }

        /// <summary>The same for text already read (a request body).</summary>
        public static bool TryRead(string text, int maxBytes, out string body, out bool isXml, out string error)
        {
            body = null;
            isXml = false;
            error = null;
            if (string.IsNullOrEmpty(text))
            {
                error = "The settings are empty.";
                return false;
            }
            if (Encoding.UTF8.GetByteCount(text) > maxBytes)
            {
                error = "The settings are larger than " + (maxBytes / 1024) + " KiB.";
                return false;
            }
            return TryStrip(text, out body, out isXml, out error);
        }

        private static bool TryStrip(string text, out string body, out bool isXml, out string error)
        {
            body = null;
            isXml = false;
            error = null;

            int start = 0;
            while (start < text.Length && char.IsWhiteSpace(text[start]))
                start++;
            if (start >= text.Length)
            {
                error = "The settings are empty.";
                return false;
            }

            string rest = text.Substring(start);
            if (rest.StartsWith("<?", StringComparison.Ordinal))
            {
                int close = rest.IndexOf("?>", StringComparison.Ordinal);
                if (close < 0 || close > 64)
                {
                    error = "The settings do not start with an LLSD header.";
                    return false;
                }
                string header = rest.Substring(2, close - 2).Trim().ToLowerInvariant();
                if (header == "llsd/notation")
                {
                    body = rest.Substring(close + 2);
                }
                else if (header == "llsd/xml" || header.StartsWith("xml", StringComparison.Ordinal))
                {
                    // "<? LLSD/XML ?>" is the viewer's header; "<?xml ... ?>" the XML declaration of a document that follows.
                    body = header == "llsd/xml" ? rest.Substring(close + 2) : rest;
                    isXml = true;
                }
                else
                {
                    error = "The settings are in a format that is not accepted (only LLSD notation and XML are).";
                    return false;
                }
            }
            else
            {
                body = rest;
                isXml = rest[0] == '<';
            }

            return isXml ? ScanXml(body, out error) : ScanNotation(body, out error);
        }

        /// <summary>Depth of '[' and '{' outside quoted text. Sized strings and binary (<c>s(5)"..."</c>, <c>b(5)"..."</c>) are skipped by their length, quoted text by its quotes and escapes.</summary>
        private static bool ScanNotation(string text, out string error)
        {
            error = null;
            int depth = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                switch (c)
                {
                    case '[':
                    case '{':
                        if (++depth > MaxDepth)
                        {
                            error = "The settings nest too deeply.";
                            return false;
                        }
                        break;
                    case ']':
                    case '}':
                        if (--depth < 0)
                        {
                            error = "The settings are not valid LLSD.";
                            return false;
                        }
                        break;
                    case '\'':
                    case '"':
                        i = SkipQuoted(text, i);
                        if (i < 0)
                        {
                            error = "The settings are not valid LLSD.";
                            return false;
                        }
                        break;
                    case 's':
                    case 'b':
                        if (i + 1 < text.Length && text[i + 1] == '(')
                        {
                            int close = text.IndexOf(')', i + 2);
                            if (close < 0 || close - i > 12 || !int.TryParse(text.AsSpan(i + 2, close - i - 2), out int length) || length < 0
                                || close + 1 >= text.Length || (text[close + 1] != '"' && text[close + 1] != '\'')
                                || (long)close + 2 + length >= text.Length)
                            {
                                error = "The settings are not valid LLSD.";
                                return false;
                            }
                            i = close + 2 + length;   // the closing quote
                        }
                        break;
                }
            }

            if (depth != 0)
            {
                error = "The settings are not valid LLSD.";
                return false;
            }
            return true;
        }

        private static int SkipQuoted(string text, int open)
        {
            char quote = text[open];
            for (int i = open + 1; i < text.Length; i++)
            {
                if (text[i] == '\\')
                    i++;
                else if (text[i] == quote)
                    return i;
            }
            return -1;
        }

        /// <summary>Depth of &lt;map&gt; and &lt;array&gt;. Anything that starts "&lt;!" (a document type, an entity, a comment, CDATA) is refused: the viewer's formatter writes none.</summary>
        private static bool ScanXml(string text, out string error)
        {
            error = null;
            int depth = 0;
            int i = 0;
            while ((i = text.IndexOf('<', i)) >= 0)
            {
                if (i + 1 >= text.Length)
                {
                    error = "The settings are not valid LLSD.";
                    return false;
                }
                char next = text[i + 1];
                if (next == '!')
                {
                    error = "The settings use XML features that are not accepted.";
                    return false;
                }

                int end = text.IndexOf('>', i);
                if (end < 0)
                {
                    error = "The settings are not valid LLSD.";
                    return false;
                }

                if (next == '?')
                {
                    i = end + 1;
                    continue;
                }

                bool closing = next == '/';
                bool selfClosing = text[end - 1] == '/';
                int nameStart = i + (closing ? 2 : 1);
                int nameEnd = nameStart;
                while (nameEnd < end && !char.IsWhiteSpace(text[nameEnd]) && text[nameEnd] != '/')
                    nameEnd++;
                ReadOnlySpan<char> name = text.AsSpan(nameStart, nameEnd - nameStart);

                if (name.SequenceEqual("map") || name.SequenceEqual("array"))
                {
                    if (closing)
                    {
                        if (--depth < 0)
                        {
                            error = "The settings are not valid LLSD.";
                            return false;
                        }
                    }
                    else if (!selfClosing && ++depth > MaxDepth)
                    {
                        error = "The settings nest too deeply.";
                        return false;
                    }
                }
                i = end + 1;
            }

            if (depth != 0)
            {
                error = "The settings are not valid LLSD.";
                return false;
            }
            return true;
        }

        /// <summary>Parses what <see cref="TryRead(byte[], int, out string, out bool, out string)"/> accepted. Any failure of the parser is "not valid LLSD".</summary>
        public static bool TryParse(string body, bool isXml, out OSD parsed, out string error)
        {
            return TryParse(body, isXml, MaxStringLength, out parsed, out error);
        }

        /// <summary>The same with a limit of its own for the length of any one text (a material asset holds its glTF document as one string of up to 8 KiB; a settings document holds nothing near <see cref="MaxStringLength"/>).</summary>
        public static bool TryParse(string body, bool isXml, int maxStringLength, out OSD parsed, out string error)
        {
            parsed = null;
            error = null;
            try
            {
                parsed = isXml ? OSDParser.DeserializeLLSDXml(body) : OSDParser.DeserializeLLSDNotation(body);
            }
            catch (Exception)
            {
                error = "The settings are not valid LLSD.";
                return false;
            }

            if (parsed == null || !WithinLimits(parsed, 0, new int[1], maxStringLength, out error))
            {
                parsed = null;
                error = error ?? "The settings are not valid LLSD.";
                return false;
            }
            return true;
        }

        /// <summary>Bytes in, parsed value out, every limit applied. The one entry a capability needs.</summary>
        public static bool TryParse(byte[] data, int maxBytes, out OSD parsed, out string error)
        {
            parsed = null;
            return TryRead(data, maxBytes, out string body, out bool isXml, out error) && TryParse(body, isXml, out parsed, out error);
        }

        /// <summary>The same with a limit of its own for the length of any one text.</summary>
        public static bool TryParse(byte[] data, int maxBytes, int maxStringLength, out OSD parsed, out string error)
        {
            parsed = null;
            return TryRead(data, maxBytes, out string body, out bool isXml, out error) && TryParse(body, isXml, maxStringLength, out parsed, out error);
        }

        /// <summary>The same for the text of a request body.</summary>
        public static bool TryParse(string text, int maxBytes, out OSD parsed, out string error)
        {
            parsed = null;
            return TryRead(text, maxBytes, out string body, out bool isXml, out error) && TryParse(body, isXml, out parsed, out error);
        }

        /// <summary>How many values a parsed document holds, counted as <see cref="MaxNodes"/> counts them: every map, array and scalar (a map's keys are not values).</summary>
        public static int CountNodes(OSD value)
        {
            int count = 1;
            if (value is OSDMap map)
            {
                foreach (KeyValuePair<string, OSD> pair in (IDictionary<string, OSD>)map)
                    count += CountNodes(pair.Value);
            }
            else if (value is OSDArray array)
            {
                foreach (OSD item in array)
                    count += CountNodes(item);
            }
            return count;
        }

        private static bool WithinLimits(OSD value, int depth, int[] nodes, int maxStringLength, out string error)
        {
            error = null;
            if (++nodes[0] > MaxNodes)
            {
                error = "The settings hold too many values.";
                return false;
            }
            if (depth > MaxDepth)
            {
                error = "The settings nest too deeply.";
                return false;
            }

            switch (value.Type)
            {
                case OSDType.Map:
                    foreach (KeyValuePair<string, OSD> pair in (IDictionary<string, OSD>)(OSDMap)value)
                    {
                        if (pair.Key.Length > MaxStringLength || !WithinLimits(pair.Value, depth + 1, nodes, maxStringLength, out error))
                        {
                            error = error ?? "The settings are not valid LLSD.";
                            return false;
                        }
                    }
                    break;
                case OSDType.Array:
                    foreach (OSD item in (OSDArray)value)
                    {
                        if (!WithinLimits(item, depth + 1, nodes, maxStringLength, out error))
                            return false;
                    }
                    break;
                case OSDType.String:
                    if (value.AsString().Length > maxStringLength)
                    {
                        error = "The settings hold a text that is too long.";
                        return false;
                    }
                    break;
                case OSDType.Binary:
                    error = "The settings hold binary data.";
                    return false;
            }
            return true;
        }
    }
}
