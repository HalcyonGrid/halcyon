using System;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Halcyon.Framework.Names;

namespace Halcyon.Framework.Communications
{
    /// <summary>
    /// What an account created through the admin API (<c>POST /v1/users</c>) must look like: the one place the rules live, so the
    /// route and its tests agree. The console's <c>create user</c> command takes what it is given; accounts that exist already
    /// (the website toolkit's, the old console's) are never checked against these rules, only new ones.
    ///
    /// <para>Names are Unicode, restricted only by what the <b>server</b> needs, not by what today's viewers can type (Firestorm's login field accepts ASCII only): NFC, 1 to 32
    /// <b>code points</b> each (the column counts characters), from the UTS 39 identifier profile widened by every Han ideograph and the small and historic kana (<see cref="NameCharacters.IsAllowedInAccountName"/>: the letters, marks and digits of the living scripts, the
    /// apostrophe, the hyphen-minus and a few more; no whitespace of any kind, no control, format or invisible character, no symbol or emoji), the server's own format rules (no whitespace, which the legacy
    /// name "First Last" is split at; no <c>.</c> in a first name, which the user name <c>first.last</c> is split at; no colon, no character whose confusable skeleton is a full stop, white space or a separator) and at least one letter or decimal digit (a name of marks or of punctuation alone shows as nothing a person could say). There is <b>no mixed-script
    /// rule</b>: a name that looks like another is the skeleton's business (<see cref="NameGuard"/>), not a restriction on scripts. An email is optional, printable ASCII, one <c>@</c> with a dotted domain, at most 250 characters (the column's width). A password is 8 to 128
    /// characters with no control character. None of these values is ever put in an error message.</para>
    /// </summary>
    public static class AccountRules
    {
        public const int MinNameLength = 1;
        public const int MaxNameLength = 32;
        public const int MaxEmailLength = 250;
        public const int MinPasswordLength = 8;
        public const int MaxPasswordLength = 128;

        /// <summary>The most a start region's coordinate may be (in regions: the stored handle holds it times 256 in 32 bits).</summary>
        public const uint MaxRegionCoordinate = 1048575;

        /// <summary>The start region the console's <c>create user</c> offers by default.</summary>
        public const uint DefaultStartRegion = 1000;

        // One @, a local part of 1 to 64 and a domain with a dot, in printable ASCII with no space.
        private static readonly Regex s_email = new Regex("^[\\x21-\\x7E]{1,64}@[\\x21-\\x7E]{1,248}\\z", RegexOptions.CultureInvariant);

        /// <summary>
        /// The last name an account with a first name alone is stored with: the placeholder every viewer, <c>DisplayNameRules.LegacyName</c> and the LSL name functions already hide, so the account is
        /// shown by its first name ("bob"), as in Second Life.
        /// </summary>
        public const string SingleNameLastName = "Resident";

        /// <summary>The last name to store for the one given: the placeholder <see cref="SingleNameLastName"/> when there is none (a first name alone), the name itself otherwise.</summary>
        public static string StoredLastName(string last)
        {
            return string.IsNullOrEmpty(last) ? SingleNameLastName : last;
        }

        /// <summary>
        /// Whether a last name is the placeholder in other letters ("resident", "RESIDENT", "Rеsident" with a Cyrillic е): not exactly <see cref="SingleNameLastName"/> but looking like it
        /// (<see cref="ConfusableSkeleton.AreAlike"/>). Such an account would be shown as "first resident" beside a single-name "first" that is stored as "first Resident", so a new account with one is
        /// refused. A text too long to be a name is not one: it is refused by <see cref="IsValidName"/>.
        /// </summary>
        public static bool IsResidentLookalike(string last)
        {
            return last != null && last.Length <= MaxNameLength * 2 && !string.Equals(last, SingleNameLastName, StringComparison.Ordinal)
                && ConfusableSkeleton.AreAlike(last, SingleNameLastName);
        }

        /// <summary>
        /// The name composed to NFC, which is how a name is stored and looked up (a viewer or a client may send the decomposed spelling); null when the text is null or holds an unpaired surrogate. A
        /// name is validated after this, never before: <see cref="IsValidName"/> only accepts a name that is NFC already.
        /// </summary>
        public static string NormalizeName(string name)
        {
            if (name == null || name.Length > MaxNameLength * 8)
                return name == null ? null : name;

            for (int i = 0; i < name.Length; i++)
            {
                if (char.IsSurrogate(name[i]))
                {
                    if (char.IsHighSurrogate(name[i]) && i + 1 < name.Length && char.IsLowSurrogate(name[i + 1]))
                        i++;
                    else
                        return null;
                }
            }

            try
            {
                return name.Normalize(NormalizationForm.FormC);
            }
            catch (ArgumentException)
            {
                // A non-character (U+FFFE, U+FFFF, U+FDD0 to U+FDEF) cannot be normalised: the name is left as it is and IsValidName refuses it.
                return name;
            }
        }

        /// <summary>
        /// Splits a name as the grid shows it (an NFC text: <see cref="NormalizeName"/> first) into the first and last name an account is stored under: <c>First Last</c> at the first space,
        /// <c>first.last</c> at the first dot (a first name holds none), and <c>First</c> alone as a single-name account, whose last name is <see cref="SingleNameLastName"/>. The one
        /// reading of a typed or configured name that <c>llRequestUserKey</c> and the economy module's <c>[Economy] CurrencyAccount</c> share; it validates nothing (the lookup finds the account or not).
        /// </summary>
        public static void SplitUserName(string name, out string first, out string last)
        {
            int space = name.IndexOf(' ');
            if (space > 0)
            {
                first = name.Substring(0, space);
                last = name.Substring(space + 1).Trim();
            }
            else
            {
                int dot = name.IndexOf('.');
                if (dot > 0)
                {
                    first = name.Substring(0, dot);
                    last = name.Substring(dot + 1);
                }
                else
                {
                    first = name;
                    last = string.Empty;
                }
            }

            last = StoredLastName(last);
        }

        /// <summary>The longest text <see cref="TryReadTypedName"/> looks at: twice a part's bound of 64 and a separator, with room for spaces that are collapsed. A text past it is no name.</summary>
        public const int MaxTypedNameLength = 256;

        /// <summary>
        /// Reads an account's name as a person types it into the one name field of a page, the way the viewer's login field is read on a grid that is not Second Life (Firestorm's <c>FSPanelLogin</c>), and
        /// gives the first and last name the account is stored under. <b>Forgiving input</b>: the text is composed (NFC), trimmed, and every run of white space inside is one space; <c>First Last</c> and <c>First.Last</c> are two
        /// names (split at the first space or dot, the last name trimmed), and <b>one word is a single-name account</b>, whose last name is <see cref="SingleNameLastName"/> through <see cref="StoredLastName"/>, the one place that rule
        /// lives (the login stores it, <see cref="SplitUserName"/> reads it). What is not a name is false, for the page's one refusal: nothing, a text past <see cref="MaxTypedNameLength"/>, a control character, a text that cannot be
        /// composed, an <c>@</c> anywhere (there is no federation, so nothing from an <c>@</c> on is dropped: a name with one is not a name), a first or last name that is empty, and a last name that still holds a space (three
        /// words). <c>_</c> is not a separator (Firestorm takes it only for Second Life): <c>First_Last</c> is one word. It validates no more than that: whether the name may be made is <see cref="IsValidName"/> and the name policy, whether
        /// it exists is the lookup's, and the bound of a part is the caller's (the pages' 64).
        /// </summary>
        public static bool TryReadTypedName(string typed, out string first, out string last)
        {
            first = last = null;
            if (string.IsNullOrEmpty(typed) || typed.Length > MaxTypedNameLength)
                return false;

            string composed = NormalizeName(typed);
            if (composed == null)
                return false;

            StringBuilder text = new StringBuilder(composed.Length);
            bool pendingSpace = false;
            foreach (char c in composed)
            {
                if (char.IsWhiteSpace(c))
                {
                    pendingSpace = text.Length > 0;
                    continue;
                }

                if (char.IsControl(c) || c == '@')
                    return false;

                if (pendingSpace)
                {
                    text.Append(' ');
                    pendingSpace = false;
                }

                text.Append(c);
            }

            if (text.Length == 0)
                return false;

            string name = text.ToString();
            int separator = name.IndexOfAny(new[] { ' ', '.' });
            if (separator < 0)
            {
                first = name;
                last = StoredLastName(null);
                return true;
            }

            string typedFirst = name.Substring(0, separator);
            string typedLast = name.Substring(separator + 1).Trim();
            if (typedFirst.Length == 0 || typedLast.Length == 0 || typedLast.IndexOf(' ') >= 0)
                return false;

            first = typedFirst;
            last = typedLast;
            return true;
        }

        /// <summary>A first name: <see cref="IsValidName"/> and no <c>.</c> (the user name <c>first.last</c> is split at its first dot).</summary>
        public static bool IsValidFirstName(string name)
        {
            return IsValidName(name) && name.IndexOf('.', StringComparison.Ordinal) < 0;
        }

        /// <summary>
        /// A first or last name: see the class remarks. <b>An NFC text</b> of 1 to 32 code points, each of them in the identifier profile, none whitespace or a colon,
        /// and at least one letter or decimal digit (a letter category L or a digit Nd: a combining mark and punctuation do not count), and none that is not a full stop but is one to the skeleton
        /// (<see cref="NameCharacters.LooksLikeASeparator"/>). Not a first name: <see cref="IsValidFirstName"/> also bars the dot.
        /// </summary>
        public static bool IsValidName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength * 2)
                return false;

            int codePoints = 0;
            bool hasLetterOrDigit = false;
            for (int i = 0; i < name.Length;)
            {
                // An unpaired surrogate is not a character.
                if (Rune.DecodeFromUtf16(name.AsSpan(i), out Rune rune, out int consumed) != System.Buffers.OperationStatus.Done)
                    return false;
                i += consumed;
                codePoints++;

                // The user name is first.last: a character that is not the dot but whose skeleton is one (the Arabic-Indic digit zero) is refused, so "Joe" + it + "Smith" cannot pass for "Joe.Smith".
                if (!NameCharacters.IsAllowedInAccountName(rune) || Rune.IsWhiteSpace(rune) || rune.Value == ':' || NameCharacters.LooksLikeASeparator(rune))
                    return false;

                switch (Rune.GetUnicodeCategory(rune))
                {
                    case UnicodeCategory.UppercaseLetter:
                    case UnicodeCategory.LowercaseLetter:
                    case UnicodeCategory.TitlecaseLetter:
                    case UnicodeCategory.ModifierLetter:
                    case UnicodeCategory.OtherLetter:
                    case UnicodeCategory.DecimalDigitNumber:
                        hasLetterOrDigit = true;
                        break;
                    default:
                        // The generated data may be newer than the runtime's tables: a character the widening added is a letter even where .NET calls it unassigned.
                        if (NameCharacters.IsAddedLetter(rune))
                            hasLetterOrDigit = true;
                        break;
                }
            }

            return codePoints >= MinNameLength && codePoints <= MaxNameLength && hasLetterOrDigit && name.IsNormalized(NormalizationForm.FormC);
        }

        /// <summary>
        /// The account's user name as the viewer shows and the server splits it: <c>first.last</c>, or just <c>first</c> for a single-name account (the placeholder <see cref="SingleNameLastName"/>, exactly,
        /// or none). It is what a name is compared with for uniqueness and for the reserved patterns (<see cref="NameGuard"/>).
        /// </summary>
        public static string CanonicalUserName(string first, string last)
        {
            return string.IsNullOrEmpty(last) || string.Equals(last, SingleNameLastName, StringComparison.Ordinal) ? first : first + "." + last;
        }

        /// <summary>An email address, or empty (an account may have none). Not a check that it can receive mail.</summary>
        public static bool IsValidEmail(string email)
        {
            if (String.IsNullOrEmpty(email))
                return true;

            if (email.Length > MaxEmailLength || !s_email.IsMatch(email))
                return false;

            int at = email.IndexOf('@');
            if (email.IndexOf('@', at + 1) >= 0)
                return false;

            string domain = email.Substring(at + 1);
            return domain.Contains('.') && !domain.StartsWith('.') && !domain.EndsWith('.') && !domain.Contains("..", StringComparison.Ordinal);
        }

        /// <summary>A password: 8 to 128 characters, none of them a control character.</summary>
        public static bool IsValidPassword(string password)
        {
            if (password == null || password.Length < MinPasswordLength || password.Length > MaxPasswordLength)
                return false;

            foreach (char c in password)
            {
                if (char.IsControl(c))
                    return false;
            }

            return true;
        }

        /// <summary>The address a soft-deleted account is given in place of its own: no personal data kept, nothing that can receive mail (<c>.invalid</c> never resolves).</summary>
        public static string DeletedEmail(Guid userId)
        {
            return "deleted+" + userId.ToString("N") + "@deleted.invalid";
        }

        /// <summary>
        /// True for any address of the form <see cref="DeletedEmail"/> gives (<c>deleted+...@deleted.invalid</c>, in any case, whatever id it holds): the grid's own marker of a deleted account, which no change of an email may write, so that
        /// a change cannot make an account look deleted, nor give one the marker of another.
        /// </summary>
        public static bool IsDeletedEmailForm(string email)
        {
            const string prefix = "deleted+";
            const string suffix = "@deleted.invalid";
            return email != null
                && email.Length >= prefix.Length + suffix.Length
                && email.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && email.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                && email.IndexOf('@') == email.Length - suffix.Length;
        }

        /// <summary>True for the address <see cref="DeletedEmail"/> gives.</summary>
        public static bool IsDeletedEmail(Guid userId, string email)
        {
            return String.Equals(email, DeletedEmail(userId), StringComparison.Ordinal);
        }
    }
}
