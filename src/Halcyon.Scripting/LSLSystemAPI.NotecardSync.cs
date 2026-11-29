// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared;
using Halcyon.Scripting.Shared.ScriptBase;
using LibreMetaverse;
using LSL_List = Halcyon.Phlox.Types.LSLList;

namespace Halcyon.Scripting
{
    /// <summary>
    /// The synchronous notecard reads of handoff brief 105 batch S1-2 (docs/lsl-coverage.md): <c>llGetNotecardLineSync</c>, <c>llFindNotecardTextSync</c> and <c>llFindNotecardTextCount</c>.
    /// The synchronous two answer from the notecard text the script engine already holds (<see cref="NotecardCache"/>, filled by <c>llGetNotecardLine</c> and <c>llGetNumberOfNotecardLines</c>, kept
    /// 60 seconds: this adds no cache, AGENTS.md rule 7) and say <c>NAK</c> for a notecard it does not hold, as the wiki says Second Life does: a script is to fall back to the dataserver
    /// functions. A notecard that does not exist is an error on the debug channel (a fixed phrase, never the notecard's name) and <c>NAK</c>. The search is a regular expression of the
    /// wiki's cheat sheet, bounded in size and in time. The wiki lists no forced delay for any of them.
    /// </summary>
    public partial class LSLSystemAPI
    {
        /// <summary>The longest a line comes back, in UTF-8 bytes (the wiki).</summary>
        private const int NotecardSyncLineBytes = 1024;

        /// <summary>The most matches one search returns (the wiki).</summary>
        private const int NotecardSearchMaxMatches = 64;

        private const int NotecardPatternCodePoints = 1024;
        /// <summary>The time one search call may take (a test sets a shorter one).</summary>
        internal TimeSpan NotecardSearchBudget { get; set; } = TimeSpan.FromMilliseconds(250);

        /// <summary>The most matches <c>llFindNotecardTextCount</c> counts (a test sets a smaller one).</summary>
        internal int NotecardCountMaxMatches { get; set; } = 100_000;

        private static readonly TimeSpan NotecardPatternTimeout = TimeSpan.FromMilliseconds(50);

        /// <summary>The asset of a notecard in this prim named by its name or given as a key; zero (with the error) when there is none.</summary>
        private UUID NotecardAssetOf(string function, string name)
        {
            UUID assetId = UUID.Zero;
            if (!string.IsNullOrEmpty(name) && !UUID.TryParse(name, out assetId))
            {
                lock (m_host.TaskInventory)
                {
                    foreach (TaskInventoryItem item in m_host.TaskInventory.Values)
                    {
                        if (item.Type == (int)AssetType.Notecard && string.Equals(item.Name, name, StringComparison.Ordinal))
                        {
                            assetId = item.AssetID;
                            break;
                        }
                    }
                }
            }
            if (assetId == UUID.Zero)
                ScriptShoutError(function + ": the notecard could not be found");
            return assetId;
        }

        public string llGetNotecardLineSync(string name, int line)
        {
            UUID assetId = NotecardAssetOf("llGetNotecardLineSync", name);
            if (assetId == UUID.Zero || !NotecardCache.IsCached(assetId))
                return ScriptBaseClass.NAK;
            if (line < 0)
                return ScriptBaseClass.EOF;   // negative lines are not supported (the wiki): read as past the end

            string text = NotecardCache.GetLine(assetId, line, 0, int.MaxValue / 2);   // "\n\n\n" (EOF) past the end, and for a notecard with embedded items
            return LimitUtf8(text, NotecardSyncLineBytes);
        }

        /// <summary>The text cut to at most <paramref name="maxBytes"/> UTF-8 bytes, between characters.</summary>
        private static string LimitUtf8(string text, int maxBytes)
        {
            if (Encoding.UTF8.GetByteCount(text) <= maxBytes)
                return text;
            StringBuilder cut = new StringBuilder();
            int bytes = 0;
            for (int i = 0; i < text.Length; i += char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? 2 : 1)
            {
                int unit = char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? 2 : 1;
                int add = Encoding.UTF8.GetByteCount(text.AsSpan(i, unit));
                if (bytes + add > maxBytes)
                    break;
                cut.Append(text, i, unit);
                bytes += add;
            }
            return cut.ToString();
        }

        private static readonly Dictionary<string, string> PosixClasses = new Dictionary<string, string>
        {
            ["alnum"] = "a-zA-Z0-9", ["alpha"] = "a-zA-Z", ["blank"] = " \\t", ["cntrl"] = "\\x00-\\x1f\\x7f", ["digit"] = "0-9", ["lower"] = "a-z", ["print"] = "\\x20-\\x7e",
            ["punct"] = "!-/:-@\\[-`{-~", ["space"] = "\\s", ["upper"] = "A-Z", ["word"] = "\\w", ["xdigit"] = "0-9A-Fa-f",
        };

        /// <summary>
        /// The wiki's regular expression syntax as a .NET pattern: the POSIX named classes (<c>[[:digit:]]</c>), <c>\e</c>, <c>\l \L \u \U</c> and the word edges <c>\&lt;</c> and <c>\&gt;</c> are
        /// rewritten, the rest (the dot, anchors, repetition, groups, alternation, sets, <c>(?i)</c>, <c>\d \s \w \b \x..</c>) is the same in both. Recalled: the wiki does not name the engine.
        /// </summary>
        internal static string TranslateNotecardPattern(string pattern)
        {
            StringBuilder o = new StringBuilder(pattern.Length + 16);
            bool inSet = false;
            for (int i = 0; i < pattern.Length; i++)
            {
                char c = pattern[i];
                if (c == '\\' && i + 1 < pattern.Length)
                {
                    char n = pattern[++i];
                    switch (n)
                    {
                        case 'e': o.Append("\\x1B"); break;
                        case 'l': o.Append(inSet ? "a-z" : "[a-z]"); break;
                        case 'u': o.Append(inSet ? "A-Z" : "[A-Z]"); break;
                        case 'L': o.Append(inSet ? "" : "[^a-z]"); break;
                        case 'U': o.Append(inSet ? "" : "[^A-Z]"); break;
                        case '<': o.Append(inSet ? "<" : "\\b(?=\\w)"); break;
                        case '>': o.Append(inSet ? ">" : "\\b(?<=\\w)"); break;
                        default: o.Append('\\').Append(n); break;
                    }
                    continue;
                }
                if (!inSet && c == '[')
                {
                    inSet = true;
                    o.Append('[');
                    if (i + 1 < pattern.Length && pattern[i + 1] == '^') { o.Append('^'); i++; }
                    if (i + 1 < pattern.Length && pattern[i + 1] == ']') { o.Append("\\]"); i++; }
                    continue;
                }
                if (inSet && c == '[' && i + 1 < pattern.Length && pattern[i + 1] == ':')
                {
                    int end = pattern.IndexOf(":]", i + 2, StringComparison.Ordinal);
                    if (end > 0 && PosixClasses.TryGetValue(pattern.Substring(i + 2, end - i - 2), out string expanded))
                    {
                        o.Append(expanded);
                        i = end + 1;
                        continue;
                    }
                }
                if (inSet && c == '[') { o.Append("\\["); continue; }
                if (inSet && c == ']') inSet = false;
                o.Append(c);
            }
            return o.ToString();
        }

        /// <summary>The compiled pattern, or null with the reason shouted (an invalid pattern, or one too long to take).</summary>
        private Regex NotecardPattern(string function, string pattern)
        {
            if (pattern == null || LslText.Length(pattern) > NotecardPatternCodePoints)
            {
                ScriptShoutError(function + ": the pattern is too long");
                return null;
            }
            try
            {
                return new Regex(TranslateNotecardPattern(pattern), RegexOptions.CultureInvariant, NotecardPatternTimeout);
            }
            catch (ArgumentException)
            {
                ScriptShoutError(function + ": the pattern is not a valid regular expression");
                return null;
            }
        }

        /// <summary>
        /// The matches of the pattern in every line of a held notecard, as (row, column, length) in order: rows from 0 as <c>llGetNotecardLine</c> counts, columns and lengths in code points. A search that
        /// takes longer than the budget stops with what it has found and says so. Stops at <paramref name="limit"/> matches.
        /// </summary>
        private List<int> SearchNotecard(string function, UUID assetId, Regex regex, int skip, int limit)
        {
            List<int> found = new List<int>();
            int lines = NotecardCache.GetLines(assetId);
            Stopwatch clock = Stopwatch.StartNew();
            int seen = 0;
            try
            {
                for (int row = 0; row < lines && found.Count / 3 < limit; row++)
                {
                    string text = NotecardCache.GetLine(assetId, row, 0, int.MaxValue / 2);
                    foreach (Match m in regex.Matches(text))
                    {
                        if (seen++ < skip)
                            continue;
                        found.Add(row);
                        found.Add(LslText.CodePointsBefore(text, m.Index));
                        found.Add(LslText.CodePointsBefore(m.Value, m.Value.Length));
                        if (found.Count / 3 >= limit)
                            break;
                    }
                    if (clock.Elapsed > NotecardSearchBudget)
                    {
                        ScriptShoutError(function + ": the search took too long");
                        break;
                    }
                }
            }
            catch (RegexMatchTimeoutException)
            {
                ScriptShoutError(function + ": the pattern took too long");
            }
            return found;
        }

        public LSL_List llFindNotecardTextSync(string name, string pattern, int start, int count, LSL_List options)
        {
            UUID assetId = NotecardAssetOf("llFindNotecardTextSync", name);
            if (assetId == UUID.Zero || !NotecardCache.IsCached(assetId))
                return new LSL_List().Append(ScriptBaseClass.NAK);

            Regex regex = NotecardPattern("llFindNotecardTextSync", pattern);
            if (regex == null || count <= 0)
                return new LSL_List();

            List<int> found = SearchNotecard("llFindNotecardTextSync", assetId, regex, Math.Max(0, start), Math.Min(count, NotecardSearchMaxMatches));
            return new LSL_List(found.ConvertAll(v => (object)v));
        }

        /// <summary>
        /// Counts the matches of the pattern in the whole notecard and answers a handle at once and the count, as a string, in a <c>dataserver</c> event (the notecard is read if the engine does not
        /// hold it, as <c>llGetNumberOfNotecardLines</c> reads it). A notecard that is missing, or a pattern that is not valid, is an error on the debug channel and NULL_KEY.
        /// </summary>
        public string llFindNotecardTextCount(string name, string pattern, LSL_List options)
        {
            UUID assetId = NotecardAssetOf("llFindNotecardTextCount", name);
            if (assetId == UUID.Zero)
                return UUID.Zero.ToString();
            Regex regex = NotecardPattern("llFindNotecardTextCount", pattern);
            if (regex == null)
                return UUID.Zero.ToString();

            string reqIdentifier = UUID.Random().ToString();
            UUID tid = AsyncCommands.DataserverPlugin.RegisterRequest(m_localID, m_itemID, reqIdentifier);

            if (NotecardCache.IsCached(assetId))
            {
                AsyncCommands.DataserverPlugin.DataserverReply(reqIdentifier, CountNotecardMatches(assetId, regex));
                return tid.ToString();
            }

            WithNotecard(assetId, delegate (UUID id, AssetBase a)
            {
                if (a == null || a.Type != 7)
                {
                    ScriptShoutError("llFindNotecardTextCount: the notecard could not be found");
                    return;
                }
                NotecardCache.Cache(id, a.Data);
                AsyncCommands.DataserverPlugin.DataserverReply(reqIdentifier, CountNotecardMatches(id, regex));
            });
            NotecardCache.CacheCheck();   // in the script engine thread, as the other notecard reads do
            return tid.ToString();
        }

        private string CountNotecardMatches(UUID assetId, Regex regex)
        {
            int total = 0;
            int lines = NotecardCache.GetLines(assetId);
            Stopwatch clock = Stopwatch.StartNew();
            try
            {
                for (int row = 0; row < lines && clock.Elapsed <= NotecardSearchBudget; row++)
                    total += regex.Matches(NotecardCache.GetLine(assetId, row, 0, int.MaxValue / 2)).Count;
            }
            catch (RegexMatchTimeoutException)
            {
                ScriptShoutError("llFindNotecardTextCount: the pattern took too long");
            }
            return total.ToString(CultureInfo.InvariantCulture);
        }
    }
}
