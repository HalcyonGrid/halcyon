using System;
using System.Text.RegularExpressions;

namespace Halcyon.Framework.Communications
{
    /// <summary>
    /// What an account created through the admin API (<c>POST /v1/users</c>, handoff brief 11) must look like: the one place the rules live, so the
    /// route and its tests agree. The console's <c>create user</c> command takes what it is given, as it always has; accounts that exist already
    /// (the website toolkit's, the old console's) are never checked against these rules, only new ones.
    ///
    /// <para>Names are ASCII letters and digits, 2 to 32 characters each: the viewer joins them with a space or a dot, so neither can hold one, and
    /// the columns are three-byte utf8 (<see cref="Halcyon.Data.MySQL.IdentifierText"/>), so nothing outside the Basic Multilingual Plane can be stored.
    /// An email is optional, printable ASCII, one <c>@</c> with a dotted domain, at most 250 characters (the column's width). A password is 8 to 128
    /// characters with no control character. None of these values is ever put in an error message.</para>
    /// </summary>
    public static class AccountRules
    {
        public const int MinNameLength = 2;
        public const int MaxNameLength = 32;
        public const int MaxEmailLength = 250;
        public const int MinPasswordLength = 8;
        public const int MaxPasswordLength = 128;

        /// <summary>The most a start region's coordinate may be (in regions: the stored handle holds it times 256 in 32 bits).</summary>
        public const uint MaxRegionCoordinate = 1048575;

        /// <summary>The start region the console's <c>create user</c> offers by default.</summary>
        public const uint DefaultStartRegion = 1000;

        private static readonly Regex s_name = new Regex("^[A-Za-z0-9]{" + MinNameLength + "," + MaxNameLength + "}\\z", RegexOptions.CultureInvariant);

        // One @, a local part of 1 to 64 and a domain with a dot, in printable ASCII with no space.
        private static readonly Regex s_email = new Regex("^[\\x21-\\x7E]{1,64}@[\\x21-\\x7E]{1,248}\\z", RegexOptions.CultureInvariant);

        /// <summary>
        /// The last name an account with a first name alone is stored with: the placeholder every viewer, <c>DisplayNameRules.LegacyName</c> and the LSL name functions already hide, so the account is
        /// shown by its first name ("bob"), as in Second Life (handoff brief 62, part A item 3a).
        /// </summary>
        public const string SingleNameLastName = "Resident";

        /// <summary>The last name to store for the one given: the placeholder <see cref="SingleNameLastName"/> when there is none (a first name alone), the name itself otherwise.</summary>
        public static string StoredLastName(string last)
        {
            return string.IsNullOrEmpty(last) ? SingleNameLastName : last;
        }

        /// <summary>
        /// Whether a last name is the placeholder in other letters ("resident", "RESIDENT"): not exactly <see cref="SingleNameLastName"/> but equal to it when case is ignored. Such an account would
        /// be shown as "first resident" beside a single-name "first" that is stored as "first Resident", so a new account with one is refused. (Part B of the brief compares by confusable
        /// skeleton as well, which also stops a name made with a look-alike letter from another script.)
        /// </summary>
        public static bool IsResidentLookalike(string last)
        {
            return last != null && !string.Equals(last, SingleNameLastName, StringComparison.Ordinal) && string.Equals(last, SingleNameLastName, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>A first or last name: ASCII letters and digits, 2 to 32.</summary>
        public static bool IsValidName(string name)
        {
            return name != null && s_name.IsMatch(name);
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

        /// <summary>True for the address <see cref="DeletedEmail"/> gives.</summary>
        public static bool IsDeletedEmail(Guid userId, string email)
        {
            return String.Equals(email, DeletedEmail(userId), StringComparison.Ordinal);
        }
    }
}
