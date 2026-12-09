using System;
using System.Collections.Generic;
using System.Linq;

namespace Halcyon.Framework.Communications.Services
{
    /// <summary>
    /// The words of the terms settings (ADR 0051 decisions 2, 8 and 15, brief 123 item C2). A <b>version</b> is a label the operator sets when the terms page changes: 1 to 32 letters, digits, dot, dash and
    /// underscore, ASCII only (a date is a good one); it is what an acceptance names. <c>[Terms] require</c> is a list of <c>signup</c> and <c>login</c>: where the terms are asked. One reading for the configuration, the row
    /// <c>terms_version</c> of <c>gridsettings</c> and <c>PUT /v1/grid/terms</c>. Nothing here quotes what was typed.
    /// </summary>
    public static class TermsRules
    {
        public const string SignUp = "signup";
        public const string Login = "login";

        /// <summary>The longest version.</summary>
        public const int MaximumVersionLength = 32;

        /// <summary>How an acceptance was made: the values of the table's <c>via</c> column (ADR 0051 decision 15).</summary>
        public const int ViaSignUp = 1;
        public const int ViaLogin = 2;
        public const int ViaAccountPage = 3;

        /// <summary>Both words, in the order a list is kept in.</summary>
        public static readonly IReadOnlyList<string> All = new[] { SignUp, Login };

        /// <summary>Why the text is not a version, in words that quote none of it, or null when it is one.</summary>
        public static string VersionProblem(string version)
        {
            if (!IsValidVersion(version))
                return "a terms version is 1 to " + MaximumVersionLength + " letters, digits, dots, dashes and underscores";
            return null;
        }

        public static bool IsValidVersion(string version)
        {
            if (String.IsNullOrEmpty(version) || version.Length > MaximumVersionLength)
                return false;
            foreach (char c in version)
            {
                if (!(char.IsAsciiLetterOrDigit(c) || c == '.' || c == '-' || c == '_'))
                    return false;
            }
            return true;
        }

        /// <summary>Why the words are not a list of places to ask, in words that quote none of them, or null when they are one (an empty list is: the terms are not asked).</summary>
        public static string RequireProblem(IEnumerable<string> words)
        {
            if (words == null)
                return "[Terms] require is a list of the words signup and login";
            foreach (string word in words)
            {
                if (Known(word) == null && !String.IsNullOrWhiteSpace(word))
                    return "a place to ask the terms is signup or login";
            }
            return null;
        }

        /// <summary>The words trimmed, in lower case, in <see cref="All"/>'s order and each once; a blank entry is nothing.</summary>
        /// <exception cref="ArgumentException">A word is neither <c>signup</c> nor <c>login</c> (<see cref="RequireProblem"/>); the message quotes none of them.</exception>
        public static string[] NormaliseRequire(IEnumerable<string> words)
        {
            if (words == null)
                throw new ArgumentNullException(nameof(words));
            List<string> list = words.ToList();
            string problem = RequireProblem(list);
            if (problem != null)
                throw new ArgumentException(problem, nameof(words));

            HashSet<string> present = new HashSet<string>(list.Select(Known).Where(w => w != null), StringComparer.Ordinal);
            return All.Where(present.Contains).ToArray();
        }

        /// <summary>The word the admin API and the account pages use for a way of accepting.</summary>
        public static string ViaWord(int via)
        {
            switch (via)
            {
                case ViaSignUp: return "sign-up";
                case ViaLogin: return "login";
                case ViaAccountPage: return "account-page";
                default: return "unknown";
            }
        }

        private static string Known(string word)
        {
            string trimmed = word?.Trim().ToLowerInvariant();
            return trimmed == SignUp || trimmed == Login ? trimmed : null;
        }
    }
}
