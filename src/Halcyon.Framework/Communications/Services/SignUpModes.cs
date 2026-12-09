using System;
using System.Collections.Generic;
using System.Linq;

namespace Halcyon.Framework.Communications.Services
{
    /// <summary>
    /// The words of <c>[SignUp] modes</c> and of the row <c>signup_modes</c> (ADR 0051 decision 2): <c>invite</c> (an invitation code opens an account), <c>open</c> (anyone may) and <c>approval</c> (an
    /// operator approves each request). <c>invite</c> may be combined with either of the others; <c>open</c> and <c>approval</c> together contradict each other and are refused. One reading for the
    /// configuration, the row and <c>PUT /v1/grid/sign-up</c>. Nothing here quotes a word that was typed.
    /// </summary>
    public static class SignUpModes
    {
        public const string Invite = "invite";
        public const string Open = "open";
        public const string Approval = "approval";

        /// <summary>Every word, in the order a list of modes is kept in.</summary>
        public static readonly IReadOnlyList<string> All = new[] { Invite, Open, Approval };

        /// <summary>Why the words are not a set of modes, in words that quote none of them, or null when they are one (an empty list is: sign-up off).</summary>
        public static string Problem(IEnumerable<string> words)
        {
            if (words == null)
                return "sign-up modes are a list of words: invite, open and approval";

            bool open = false, approval = false;
            foreach (string word in words)
            {
                string known = Known(word);
                if (known == null)
                    return "a sign-up mode is one of invite, open and approval";
                open |= known == Open;
                approval |= known == Approval;
            }

            return open && approval ? "open and approval cannot both be in force: open lets every request in, approval makes each wait for an operator" : null;
        }

        /// <summary>The words trimmed, in lower case, in <see cref="All"/>'s order and each once.</summary>
        /// <exception cref="ArgumentNullException"><paramref name="words"/> is null.</exception>
        /// <exception cref="ArgumentException">The words are not a set of modes (<see cref="Problem"/>); the message quotes none of them.</exception>
        public static IReadOnlyList<string> Normalise(IEnumerable<string> words)
        {
            if (words == null)
                throw new ArgumentNullException(nameof(words));
            List<string> list = words.ToList();
            string problem = Problem(list);
            if (problem != null)
                throw new ArgumentException(problem, nameof(words));

            HashSet<string> present = new HashSet<string>(list.Select(Known), StringComparer.Ordinal);
            return All.Where(present.Contains).ToArray();
        }

        private static string Known(string word)
        {
            string trimmed = word == null ? null : word.Trim().ToLowerInvariant();
            return trimmed == Invite || trimmed == Open || trimmed == Approval ? trimmed : null;
        }
    }
}
