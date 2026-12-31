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
    /// The synchronous notecard reads (docs/lsl-coverage.md): <c>llGetNotecardLineSync</c>, <c>llFindNotecardTextSync</c> and <c>llFindNotecardTextCount</c>.
    /// The synchronous two answer from the notecard text the script engine already holds (<see cref="NotecardCache"/>, filled by <c>llGetNotecardLine</c> and <c>llGetNumberOfNotecardLines</c>, kept
    /// 60 seconds: this adds no cache, AGENTS.md rule 7) and say <c>NAK</c> for a notecard it does not hold, as the wiki says Second Life does: a script is to fall back to the dataserver
    /// functions. A notecard that does not exist is an error on the debug channel (a fixed phrase, never the notecard's name) and <c>NAK</c>. The search is a regular expression of the
    /// wiki's cheat sheet, bounded in size and in time: the pattern at 1024 code points, **one budget of 250 ms for the whole call** (read after every match, a match given the time that remains) and, for a count, at most 100,000 matches. The wiki lists no forced delay for any of them.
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

        /// <summary>The compiled pattern, or null with the reason shouted (an invalid pattern, one too long to take or one that repeats too much: <see cref="ScriptPatternRules"/>).</summary>
        private Regex NotecardPattern(string function, string pattern)
        {
            if (pattern == null || LslText.Length(pattern) > NotecardPatternCodePoints)
            {
                ScriptShoutError(function + ": the pattern is too long");
                return null;
            }
            try
            {
                string expression = TranslateNotecardPattern(pattern);
                Regex regex = new Regex(expression, RegexOptions.CultureInvariant, NotecardPatternTimeout);
                if (ScriptPatternRules.RepeatsTooMuch(expression))
                {
                    ScriptShoutError(function + ": the pattern repeats too much");
                    return null;
                }
                return regex;
            }
            catch (ArgumentException)
            {
                ScriptShoutError(function + ": the pattern is not a valid regular expression");
                return null;
            }
        }

        /// <summary>Whether a line of the held notecard is too long for the pattern. Asked of every line before the first match, so that no answer holds part of a notecard.</summary>
        private bool NotecardTooHeavy(UUID assetId, Regex regex)
        {
            long weight = ScriptPatternRules.Weight(regex.ToString());
            if (weight == 0)
                return false;
            int lines = NotecardCache.GetLines(assetId);
            for (int row = 0; row < lines; row++)
            {
                if (ScriptPatternRules.TooHeavyFor(weight, NotecardCache.GetLine(assetId, row, 0, int.MaxValue / 2).Length))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Gives a regular expression the time that remains of a call's budget. A match is stopped at the end of the budget, never later: the pattern's own limit (<see cref="NotecardPatternTimeout"/>)
        /// is the most one match gets, and as the budget runs low the expression is made again with the time that is left (the library fixes a limit when the expression is made).
        /// </summary>
        private sealed class DeadlineMatcher
        {
            private readonly string m_pattern;
            private readonly RegexOptions m_options;
            private readonly Stopwatch m_clock;
            private readonly TimeSpan m_budget;
            private readonly TimeSpan m_making;
            private Regex m_regex;

            /// <param name="making">What making <paramref name="regex"/> took.</param>
            public DeadlineMatcher(Regex regex, Stopwatch clock, TimeSpan budget, TimeSpan making)
            {
                m_making = making;
                m_regex = regex;
                m_pattern = regex.ToString();
                m_options = regex.Options;
                m_clock = clock;
                m_budget = budget;
                LimitMs = (int)regex.MatchTimeout.TotalMilliseconds;
            }

            /// <summary>The limit of the match that is running, in milliseconds: the pattern's own while the budget is ample, the time that is left after.</summary>
            public int LimitMs { get; private set; }

            public bool Expired { get { return m_clock.Elapsed >= m_budget; } }

            /// <summary>The first match at or after <paramref name="start"/>; throws <see cref="RegexMatchTimeoutException"/> at the match's limit.</summary>
            public Match Next(string text, int start)
            {
                int want = (int)Math.Min(NotecardPatternTimeout.TotalMilliseconds, Math.Max(1.0, Math.Ceiling((m_budget - m_clock.Elapsed).TotalMilliseconds)));
                if (want < LimitMs - 4 || (want == 1 && LimitMs > 1))
                {
                    // Making it again costs what making it cost: not when that is more than is left.
                    if (m_making >= m_budget - m_clock.Elapsed)
                    {
                        LimitMs = 0;
                        throw new RegexMatchTimeoutException();
                    }
                    m_regex = new Regex(m_pattern, m_options, TimeSpan.FromMilliseconds(want));
                    LimitMs = want;
                }
                return m_regex.Match(text, start);
            }
        }

        /// <summary>Where the next match is looked for after <paramref name="m"/>: at its end, or one character on when it was empty (what the library's own enumeration does).</summary>
        private static int After(Match m)
        {
            return m.Length == 0 ? m.Index + 1 : m.Index + m.Length;
        }

        /// <summary>
        /// The matches of the pattern in every line of a held notecard, as (row, column, length) in order: rows from 0 as <c>llGetNotecardLine</c> counts, columns and lengths in code points. The call has
        /// one budget (<see cref="NotecardSearchBudget"/>) for the whole of it, read after every match, matches skipped included: a search that takes longer stops with what it has found and says so.
        /// Stops at <paramref name="limit"/> matches. <paramref name="clock"/> was started before the expression was made: the making is part of the call's time.
        /// </summary>
        private List<int> SearchNotecard(string function, UUID assetId, Regex regex, Stopwatch clock, int skip, int limit)
        {
            List<int> found = new List<int>();
            int lines = NotecardCache.GetLines(assetId);
            DeadlineMatcher matcher = new DeadlineMatcher(regex, clock, NotecardSearchBudget, clock.Elapsed);
            int seen = 0;
            try
            {
                for (int row = 0; row < lines && found.Count / 3 < limit; row++)
                {
                    string text = NotecardCache.GetLine(assetId, row, 0, int.MaxValue / 2);
                    int pos = 0;
                    while (pos <= text.Length && found.Count / 3 < limit)
                    {
                        if (matcher.Expired)
                        {
                            ScriptShoutError(function + ": the search took too long");
                            return found;
                        }
                        Match m = matcher.Next(text, pos);
                        if (!m.Success)
                            break;
                        pos = After(m);
                        if (seen++ < skip)
                            continue;
                        found.Add(row);
                        found.Add(LslText.CodePointsBefore(text, m.Index));
                        found.Add(LslText.CodePointsBefore(m.Value, m.Value.Length));
                    }
                }
            }
            catch (RegexMatchTimeoutException)
            {
                ScriptShoutError(function + (matcher.LimitMs >= NotecardPatternTimeout.TotalMilliseconds ? ": the pattern took too long" : ": the search took too long"));
            }
            return found;
        }

        /// <summary>
        /// Whether the owner has script thread time for a search (the allowances of <see cref="ScriptRegionLimits"/>: a cap per owner, an own share, the region's shared pool): a search is charged the time it
        /// used, so ordinary searches of a short notecard are never held back and a loop of long ones is. When not: one message and the caller answers as for an error (an empty list, NULL_KEY).
        /// </summary>
        private bool NotecardCallAllowed(string function)
        {
            if (ScriptRegionLimits.For(World).TryBeginThreadTime(m_host.OwnerID))
                return true;
            ScriptShoutError(function + ": too many calls, wait a moment");
            return false;
        }

        public LSL_List llFindNotecardTextSync(string name, string pattern, int start, int count, LSL_List options)
        {
            UUID assetId = NotecardAssetOf("llFindNotecardTextSync", name);
            if (assetId == UUID.Zero || !NotecardCache.IsCached(assetId))
                return new LSL_List().Append(ScriptBaseClass.NAK);

            // The owner's time is asked for before the expression is made: the making is the script's too.
            if (!NotecardCallAllowed("llFindNotecardTextSync"))
                return new LSL_List();

            Stopwatch used = Stopwatch.StartNew();
            try
            {
                Regex regex = NotecardPattern("llFindNotecardTextSync", pattern);
                if (regex == null || count <= 0)
                    return new LSL_List();
                if (NotecardTooHeavy(assetId, regex))
                {
                    ScriptShoutError("llFindNotecardTextSync" + PatternTooHeavy);
                    return new LSL_List();
                }
                List<int> found = SearchNotecard("llFindNotecardTextSync", assetId, regex, used, Math.Max(0, start), Math.Min(count, NotecardSearchMaxMatches));
                return new LSL_List(found.ConvertAll(v => (object)v));
            }
            finally
            {
                ScriptRegionLimits limitsOfRegion = ScriptRegionLimits.For(World);
                limitsOfRegion.ChargeThreadTime(m_host.OwnerID, limitsOfRegion.UsedMs(used));
            }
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
            ScriptRegionLimits limits = ScriptRegionLimits.For(World);
            UUID owner = m_host.OwnerID;
            bool held = NotecardCache.IsCached(assetId);
            ScriptRegionLimits.ThreadTimePayer payer = ScriptRegionLimits.ThreadTimePayer.None;
            double reserved = NotecardSearchBudget.TotalMilliseconds;
            // The owner's time is asked for before the expression is made: the making is the script's too.
            if (held)
            {
                if (!NotecardCallAllowed("llFindNotecardTextCount"))
                    return UUID.Zero.ToString();
            }
            else if (!limits.TryTakeThreadTime(owner, reserved, out payer))
            {
                // The count is made when the asset arrives, and charged then: until it is, the call counts at its whole budget, so that a burst of calls while the first is on its way is not all let in.
                ScriptShoutError("llFindNotecardTextCount: too many calls, wait a moment");
                return UUID.Zero.ToString();
            }

            Stopwatch used = Stopwatch.StartNew();
            Regex regex = NotecardPattern("llFindNotecardTextCount", pattern);
            TimeSpan making = used.Elapsed;
            if (regex == null)
            {
                if (held)
                    limits.ChargeThreadTime(owner, limits.UsedMs(used));
                else
                    limits.SettleThreadTime(owner, reserved, limits.UsedMs(used), payer);
                return UUID.Zero.ToString();
            }

            if (held && NotecardTooHeavy(assetId, regex))
            {
                ScriptShoutError("llFindNotecardTextCount" + PatternTooHeavy);
                limits.ChargeThreadTime(owner, limits.UsedMs(used));
                return UUID.Zero.ToString();
            }

            string reqIdentifier = UUID.Random().ToString();
            UUID tid = AsyncCommands.DataserverPlugin.RegisterRequest(m_localID, m_itemID, reqIdentifier);

            if (held)
            {
                string count = CountNotecardMatches(assetId, regex, used, TimeSpan.Zero, making);
                limits.ChargeThreadTime(owner, limits.UsedMs(used));
                AsyncCommands.DataserverPlugin.DataserverReply(reqIdentifier, count);
                return tid.ToString();
            }

            double makingMs = limits.UsedMs(used);
            WithNotecard(assetId, delegate (UUID id, AssetBase a)
            {
                if (a == null || a.Type != 7)
                {
                    limits.SettleThreadTime(owner, reserved, makingMs + RefusedNotecardMs, payer);
                    ScriptShoutError("llFindNotecardTextCount: the notecard could not be found");
                    return;
                }
                NotecardCache.Cache(id, a.Data);
                Stopwatch counting = Stopwatch.StartNew();
                string count = "0";   // the answer for a line too long for the pattern: the handle has been given already
                if (NotecardTooHeavy(id, regex))
                    ScriptShoutError("llFindNotecardTextCount" + PatternTooHeavy);
                else
                    count = CountNotecardMatches(id, regex, counting, TimeSpan.Zero, making);
                limits.SettleThreadTime(owner, reserved, makingMs + limits.UsedMs(counting), payer);
                AsyncCommands.DataserverPlugin.DataserverReply(reqIdentifier, count);
            });
            NotecardCache.CacheCheck();   // in the script engine thread, as the other notecard reads do
            return tid.ToString();
        }

        /// <summary>
        /// The number of matches in the whole notecard, counted one match at a time under the call's one budget (<see cref="NotecardSearchBudget"/>, read after every match) and a cap on the matches
        /// counted (<see cref="NotecardCountMaxMatches"/>). <paramref name="clock"/> times the call and <paramref name="spentBefore"/> is what of the budget
        /// had gone before it was started (the making of the expression, when the count waited for the notecard); <paramref name="making"/> is what the making took. A count that runs out of either is the count so far, with one message on the debug channel (the dataserver event still comes: a script
        /// waiting for it is not left waiting, and the wiki names no other answer).
        /// </summary>
        /// <summary>What a count of a notecard that turned out not to be there is charged, in milliseconds.</summary>
        private const double RefusedNotecardMs = 0.1;

        private string CountNotecardMatches(UUID assetId, Regex regex, Stopwatch clock, TimeSpan spentBefore, TimeSpan making)
        {
            int total = 0;
            int lines = NotecardCache.GetLines(assetId);
            DeadlineMatcher matcher = new DeadlineMatcher(regex, clock, NotecardSearchBudget - spentBefore, making);
            try
            {
                for (int row = 0; row < lines; row++)
                {
                    string text = NotecardCache.GetLine(assetId, row, 0, int.MaxValue / 2);
                    int pos = 0;
                    while (pos <= text.Length)
                    {
                        if (matcher.Expired)
                        {
                            ScriptShoutError("llFindNotecardTextCount: the search took too long, the count is partial");
                            return total.ToString(CultureInfo.InvariantCulture);
                        }
                        Match m = matcher.Next(text, pos);
                        if (!m.Success)
                            break;
                        if (total >= NotecardCountMaxMatches)
                        {
                            ScriptShoutError("llFindNotecardTextCount: too many matches, the count stops at " + NotecardCountMaxMatches.ToString(CultureInfo.InvariantCulture));
                            return total.ToString(CultureInfo.InvariantCulture);
                        }
                        total++;
                        pos = After(m);
                    }
                }
            }
            catch (RegexMatchTimeoutException)
            {
                ScriptShoutError("llFindNotecardTextCount: " + (matcher.LimitMs >= NotecardPatternTimeout.TotalMilliseconds ? "the pattern took too long" : "the search took too long") + ", the count is partial");
            }
            return total.ToString(CultureInfo.InvariantCulture);
        }
    }
}
