// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// What every place that makes a regular expression from a script's text refuses, whatever its own limits of length and time: counted repeats that multiply to too much, and a repeating
    /// expression against a text too long for it. .NET does not look at the clock while a
    /// counted group goes round without consuming anything, so a match's time limit does not hold such a pattern: <c>(?:(?:a?b?){1000}){100000}</c> runs for seconds and takes gigabytes against one
    /// letter. Stateless.
    /// </summary>
    public static class ScriptPatternRules
    {
        /// <summary>
        /// The most the least counts of a pattern's counted repeats may multiply to. At 1,000 the costliest body found that fits in a pattern of 2,048 characters runs for about 0.2 s against a
        /// text of a few characters without the clock being read, and takes about 260 MB; the cost grows with the figure.
        /// </summary>
        public const int MaxRepeatProduct = 1000;

        /// <summary>
        /// The most a pattern's weight (<see cref="Weight"/>) times the length of a text may be. Within the cap on counted repeats the work .NET does between two looks at the clock, and the memory
        /// it takes, still grow with the length of the text when the expression repeats anything but one certain character.
        /// At this figure the costliest expression found takes about 0.26 s and 260 MB for one match; both grow with the figure.
        /// </summary>
        public const long MaxWeightTimesTextLength = 4_500_000;

        /// <summary>
        /// Whether the least counts of the <c>{n}</c>, <c>{n,}</c> and <c>{n,m}</c> of <paramref name="expression"/>, multiplied together, are over <see cref="MaxRepeatProduct"/>. The expression is the
        /// text .NET is given. A count that stands directly after what is certainly one character that consumes text (<see cref="FollowsOneCharacter"/>) is left out, since a match of those reads the
        /// clock. Every other count is multiplied in, whether or not it is nested: counting too much is safe. A count of nothing counts as one, so that it cannot bring the product down.
        /// </summary>
        public static bool RepeatsTooMuch(string expression)
        {
            return CountProduct(expression) > MaxRepeatProduct;
        }

        /// <summary>
        /// What is weighed against the length of each text the expression is to be matched against (<see cref="TooHeavyFor"/>); found once for an expression. Zero when the expression repeats nothing
        /// but single certain characters, however long it is: such an expression is never refused for the length of a text. Otherwise the product of its counts times its length. A <c>*</c>,
        /// <c>+</c>, <c>?</c> or <c>{</c> counts as a repeat unless it is certainly something else, so that in doubt the expression is weighed.
        /// </summary>
        public static long Weight(string expression)
        {
            for (int i = 1; i < expression.Length; i++)
            {
                // Not a repeat of anything: the "(?" of a group, the lazy or possessive mark after a quantifier, or a literal after one.
                if ("*+?{".IndexOf(expression[i]) < 0 || expression[i - 1] == '(' || "*+?}".IndexOf(expression[i - 1]) >= 0 || FollowsOneCharacter(expression, i))
                    continue;
                return Math.Min(CountProduct(expression), MaxRepeatProduct + 1) * expression.Length;
            }
            return 0;
        }

        /// <summary>Whether an expression of this <paramref name="weight"/> is too heavy for a text of <paramref name="textLength"/> UTF-16 code units.</summary>
        public static bool TooHeavyFor(long weight, int textLength)
        {
            return weight * Math.Max(textLength, 1) > MaxWeightTimesTextLength;
        }

        /// <summary>The least counts multiplied together, each at least one; one over <see cref="MaxRepeatProduct"/> stands for any larger figure.</summary>
        private static long CountProduct(string expression)
        {
            long product = 1;
            for (int i = 0; i < expression.Length; i++)
            {
                if (expression[i] != '{' || FollowsOneCharacter(expression, i) || !TryReadCount(expression, i + 1, out long least))
                    continue;
                product *= Math.Max(least, 1);
                if (product > MaxRepeatProduct)
                    return MaxRepeatProduct + 1;
            }
            return product;
        }

        private static bool TryReadCount(string expression, int i, out long least)
        {
            least = 0;
            int digits = i;
            for (; i < expression.Length && char.IsAsciiDigit(expression[i]); i++)
                least = Math.Min(least * 10 + (expression[i] - '0'), MaxRepeatProduct + 1);
            if (i == digits || i == expression.Length)
                return false;
            if (expression[i] == ',')
            {
                i++;
                while (i < expression.Length && char.IsAsciiDigit(expression[i]))
                    i++;
            }
            return i < expression.Length && expression[i] == '}';
        }

        /// <summary>
        /// Whether what stands directly before <paramref name="expression"/>[<paramref name="brace"/>] is certainly one character that consumes text: a <c>]</c>, a <c>.</c>, an ASCII letter with no
        /// backslash before it, or <c>\d \D \w \W \s \S</c>.
        /// </summary>
        private static bool FollowsOneCharacter(string expression, int brace)
        {
            if (brace == 0)
                return false;
            char before = expression[brace - 1];
            if (before == ']' || before == '.')
                return true;
            if (!char.IsAsciiLetter(before))
                return false;
            bool escaped = brace >= 2 && expression[brace - 2] == '\\';
            return !escaped || "dDwWsS".IndexOf(before) >= 0;
        }
    }
}
