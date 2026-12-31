// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.Scripting
{
    /// <summary>
    /// The one place that runs a script's own regular expression for the match types <c>IW_MATCH_REGEX</c> and <c>IW_MATCH_COUNT_REGEX</c> (docs/lsl-coverage.md, "Bounds on the heavy calls"):
    /// <c>iwMatchString</c> and the searches that match names with it. The bounds are the notecard search's: one match gets at most <see cref="NotecardPatternTimeout"/>, one call (a search over
    /// many names is one call) at most <see cref="NotecardSearchBudget"/>, and the time is charged to the owner's share of script thread time (<see cref="ScriptRegionLimits"/>). The pattern is .NET's
    /// as it stands: nothing is rewritten.
    /// </summary>
    public partial class LSLSystemAPI
    {
        /// <summary>
        /// The longest pattern of these match types, in UTF-16 code units. A match's limit does not cover the making of the expression, and ignoring case over wide character ranges costs up to about
        /// 90 microseconds a character (6 seconds for a pattern that fills a script's memory); at this length the worst making costs about a call's budget (0.2 s, 0.3 s the first time).
        /// </summary>
        internal const int ScriptPatternMaxLength = 2048;

        /// <summary>The values of <c>IW_MATCH_REGEX</c> and <c>IW_MATCH_COUNT_REGEX</c>.</summary>
        private const int MatchRegex = 2;
        private const int MatchCountRegex = 4;

        /// <summary>The end of the message for a pattern that is not matched because a text is too long for it (<see cref="ScriptPatternRules.TooHeavyFor"/>).</summary>
        private const string PatternTooHeavy = ": the pattern is too heavy for a text this long";

        private static bool IsScriptPattern(int matchType)
        {
            return matchType == MatchRegex || matchType == MatchCountRegex;
        }

        /// <summary>
        /// Runs <paramref name="body"/>, which is given the answer of <c>iwMatchString</c> for a text against the pattern. False, with one message on the debug channel (which repeats neither the
        /// pattern nor a text), when the pattern is too long or repeats too much (<see cref="ScriptPatternRules"/>), the owner has no script thread time left, a text is too long for the pattern or the call ran out of time: the caller then answers as for no match, whatever it had found. A match type without a
        /// pattern of the script's is neither limited nor charged. A pattern that is not valid throws.
        /// </summary>
        private bool TryMatchScriptPattern(string function, string pattern, int matchType, Action<Func<string, int>> body)
        {
            if (!IsScriptPattern(matchType) || string.IsNullOrEmpty(pattern))
            {
                body(text => iwMatchString(text, pattern, matchType));
                return true;
            }

            if (pattern.Length > ScriptPatternMaxLength)
            {
                ScriptShoutError(function + ": the pattern is too long");
                return false;
            }

            ScriptRegionLimits limits = ScriptRegionLimits.For(World);
            if (!limits.TryBeginThreadTime(m_host.OwnerID))
            {
                ScriptShoutError(function + ": the pattern search ran out of time");
                return false;
            }

            Stopwatch used = Stopwatch.StartNew();
            try
            {
                // IW_MATCH_REGEX is a match of the whole text: the anchors are put around the pattern as it stands.
                string expression = matchType == MatchCountRegex ? pattern : "^" + pattern + "$";
                if (ScriptPatternRules.RepeatsTooMuch(expression))
                {
                    _ = new Regex(expression, RegexOptions.None);   // never matched: a pattern that is not valid throws, as any other does
                    ScriptShoutError(function + ": the pattern repeats too much");
                    return false;
                }

                ScriptPatternRun run = new ScriptPatternRun(expression, matchType, used, NotecardSearchBudget);
                body(run.Answer);
                return true;
            }
            catch (ScriptPatternTooHeavyException)
            {
                ScriptShoutError(function + PatternTooHeavy);
                return false;
            }
            catch (RegexMatchTimeoutException)
            {
                ScriptShoutError(function + ": the pattern search ran out of time");
                return false;
            }
            finally
            {
                limits.ChargeThreadTime(m_host.OwnerID, limits.UsedMs(used));
            }
        }

        private sealed class ScriptPatternTooHeavyException : Exception
        {
        }

        /// <summary>One call's matching: the expression, made once, and the call's budget. Throws <see cref="RegexMatchTimeoutException"/> at a match's limit or the call's, and before a text that is too long for the expression.</summary>
        private sealed class ScriptPatternRun
        {
            private readonly string m_pattern;
            private readonly bool m_counts;
            private readonly long m_weight;
            private readonly Stopwatch m_clock;
            private readonly TimeSpan m_budget;
            private DeadlineMatcher m_matcher;

            public ScriptPatternRun(string expression, int matchType, Stopwatch clock, TimeSpan budget)
            {
                m_counts = matchType == MatchCountRegex;
                m_pattern = expression;
                m_weight = ScriptPatternRules.Weight(expression);
                m_clock = clock;
                m_budget = budget;
            }

            /// <summary>The answer for one text: 1 or 0 for <c>IW_MATCH_REGEX</c> (an empty match is none), the number of matches for <c>IW_MATCH_COUNT_REGEX</c>.</summary>
            public int Answer(string text)
            {
                if (text.Length == 0)
                    return 0;
                if (ScriptPatternRules.TooHeavyFor(m_weight, text.Length))
                    throw new ScriptPatternTooHeavyException();

                Match match = Next(text, 0);
                if (!m_counts)
                    return match.Length != 0 ? 1 : 0;

                int count = 0;
                while (match.Success)
                {
                    count++;
                    if (m_clock.Elapsed >= m_budget)
                        throw new RegexMatchTimeoutException();
                    // The library's own step from a match to the next while the budget is ample; near its end the matcher gives the match only the time that is left. After an empty match only the
                    // library's step knows where \G holds, so it is taken there however little is left: that step can overrun the budget by a match's limit.
                    match = match.Length == 0 || m_budget - m_clock.Elapsed >= NotecardPatternTimeout ? match.NextMatch() : Next(text, After(match));
                }
                return count;
            }

            private Match Next(string text, int start)
            {
                if (m_matcher == null)
                {
                    TimeSpan before = m_clock.Elapsed;
                    Regex regex = new Regex(m_pattern, RegexOptions.None, NotecardPatternTimeout);
                    m_matcher = new DeadlineMatcher(regex, m_clock, m_budget, m_clock.Elapsed - before);
                }

                if (m_matcher.Expired)
                    throw new RegexMatchTimeoutException();
                return m_matcher.Next(text, start);
            }
        }
    }
}
