using System;
using Halcyon.Framework.Communications;

namespace Halcyon.GridPages
{
    /// <summary>
    /// The one field that asks for an account's name on every form of the pages that does (sign-in, password reset, sign-up and its approved-application form; ADR 0051 decision 4.3 as amended on 2026-12-16, brief 123 item C7),
    /// the way the viewer's login screen asks for it: one text field, "Name". How it is read is <see cref="AccountRules.TryReadTypedName"/>, the framework's own rule (first and last at the first space or dot, one word a single-name
    /// account, an <c>@</c> or a third word no name), so that a name typed on a page means what it means at the viewer's login. The service contract does not change: the pages send <c>first</c> and <c>last</c>.
    /// </summary>
    internal static class NameField
    {
        /// <summary>The field's name in a posted form.</summary>
        public const string Name = "name";

        /// <summary>The most a part of a name may hold before the pages forward it (the user server's own bound): a part past it is no name of anyone and gets the form's own refusal, with nobody asked.</summary>
        public const int PartBound = 64;

        /// <summary>The first and last name of what was typed, or false when it is no name: see <see cref="AccountRules.TryReadTypedName"/>, and a part past <see cref="PartBound"/>.</summary>
        public static bool TryRead(string typed, out string first, out string last)
        {
            if (!AccountRules.TryReadTypedName(typed, out first, out last))
                return false;

            if (first.Length > PartBound || last.Length > PartBound)
            {
                first = last = null;
                return false;
            }

            return true;
        }

        /// <summary>The name as a person writes it: the first name alone for a single-name account (the last name the placeholder), <c>First Last</c> otherwise.</summary>
        public static string Written(string first, string last)
        {
            return String.IsNullOrEmpty(last) || String.Equals(last, AccountRules.SingleNameLastName, StringComparison.Ordinal) ? first : first + " " + last;
        }

        /// <summary>The paragraph with the field: a label, the input and one line that says how to write a name. <paramref name="id"/> is the input's id (a page with two forms needs two), and <paramref name="autocomplete"/> what a browser may fill in.</summary>
        public static string Html(string id, string autocomplete)
        {
            return "<p><label for=\"" + id + "\">Name</label><br><input id=\"" + id + "\" name=\"" + Name + "\" type=\"text\" required autocomplete=\"" + autocomplete + "\" autocapitalize=\"off\" spellcheck=\"false\"><br>"
                + "<span class=\"note\">Your first and last name with a space or a dot between them, as in the viewer's login. A single name is one word.</span></p>\n";
        }
    }
}
