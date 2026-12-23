using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Halcyon.Security;
using Halcyon.Data.SimpleDB;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Names;
using MySqlConnector;

namespace Halcyon.Data.MySQL
{
    /// <summary>An account as the admin API shows it (<c>users</c>): never a hash, a salt, a placeholder or a god level. <see cref="Blocked"/> is the website's two markers (<see cref="PasswordVerifier.IsBlocked(string, string, string)"/>).</summary>
    public sealed record AccountRow(Guid Id, string FirstName, string LastName, string Email, int Created, int LastLogin, bool Blocked);

    /// <summary>What an account change came to (<see cref="MySQLAdminAccounts"/>).</summary>
    public enum AccountOutcome
    {
        /// <summary>Done (or already as asked: see <see cref="AccountChange.Changed"/>).</summary>
        Done,

        /// <summary>There is no such account; nothing was written.</summary>
        NotFound,

        /// <summary>The caller lacks a scope the account holds (<see cref="AdminScopes.EscalationByTakingOver"/>); nothing was written.</summary>
        Escalation,

        /// <summary>The change would leave a scope with no holder that can use it (<see cref="AccountChange.LastHolderOf"/>); nothing was written.</summary>
        LastHolder,

        /// <summary>Unblocking an account whose password cannot be restored (a legacy hash that the block overwrote, or a deleted account): set one first. Nothing was written.</summary>
        NeedsPassword,

        /// <summary>The account has an in-world god level, and an API password change would let a <c>users:write</c> holder take over a god avatar: it is managed on the server until a scope for it exists. Nothing was written.</summary>
        GodAccount,

        /// <summary>The account is soft-deleted: an account change (ADR 0052 point 5) changes nothing about it until the delete is undone (a password and an unblock). Nothing was written.</summary>
        Deleted,

        /// <summary>The account's agent row says it is logged in: a rename would split its name between regions until its next login. Nothing was written.</summary>
        Online,

        /// <summary>Another account has the name, by the column's collation (or took it between the check and the write: the unique key <c>usernames</c> is the backstop). Nothing was written, and no key stays claimed.</summary>
        NameTaken,

        /// <summary>The name's skeleton is another account's, or it matches a reserved pattern the override was not given for: one outcome for both. Nothing was written, and no key stays claimed.</summary>
        NameUnavailable,

        /// <summary>The grid server knows no region with the id a home was to be set in. Nothing was written.</summary>
        RegionNotFound,

        /// <summary>One of the two accounts of a partnership has a partner other than the other: it is not free to take this one. Nothing was written, and the outcome names neither account.</summary>
        PartnerTaken,

        /// <summary>
        /// The account is blocked by the website's marker (its salt is its email) and its only credential is a legacy hash, and the new email cannot carry the marker (none, or over 32 characters): the block would become <c>NoPass</c> and the
        /// password would be lost. Nothing was written.
        /// </summary>
        PasswordWouldBeLost,
    }

    /// <summary>
    /// An account's home as the <c>users</c> row holds it: the region's handle and id, the position and the look-at, which an in-world "set home" writes together (<c>UserProfileFields.Home</c>). The numbers are the six significant
    /// digits the <c>float</c> columns read back (<see cref="SixDigits"/>), so that what a write answers, what a read shows and what a repeat compares are one value.
    /// </summary>
    public sealed record AccountHome(ulong RegionHandle, Guid RegionId, float X, float Y, float Z, float LookAtX, float LookAtY, float LookAtZ)
    {
        /// <summary>The value a <c>float</c> column reads back: the number to six significant digits, which is all the database's text form of a float holds.</summary>
        public static float SixDigits(float value)
        {
            return float.Parse(value.ToString("G6", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
        }
    }

    /// <summary>An account's preferences as a region asks for them (<c>get_user_preferences</c>): whether instant messages go to its email, and whether it is listed in the directory.</summary>
    public sealed record AccountPreferences(bool ImToEmail, bool ListedInDirectory);

    /// <summary>An account with what <c>GET /v1/users/{id}</c> shows besides <see cref="AccountRow"/>: its home, its partner (null for none) and its preferences (the in-world defaults when no row is stored).</summary>
    public sealed record AccountDetail(AccountRow Row, AccountHome Home, Guid? PartnerId, AccountPreferences Preferences);

    /// <summary>The result of one account change. <see cref="Lacking"/> and <see cref="LastHolderOf"/> are scope names, for the audit line, never for the answer's text of a refusal's reason.</summary>
    public sealed record AccountChange(AccountOutcome Outcome, bool Changed, string LastHolderOf, IReadOnlyList<string> Lacking)
    {
        /// <summary>The preferences after a preferences change, whether or not it changed anything (the answer of the route).</summary>
        public AccountPreferences Preferences { get; init; }

        /// <summary>A rename that matched a reserved pattern and was let through because the override was asked for (the route writes its own audit line then).</summary>
        public bool ReservedNameOverridden { get; init; }

        /// <summary>
        /// The other account of a partner change: the new partner after <see cref="MySQLAdminAccounts.SetPartner"/> (also when it was already so), and the former partner after <see cref="MySQLAdminAccounts.EndPartner"/> (null when there was none).
        /// The route drops this account's profile too when something changed.
        /// </summary>
        public Guid? PartnerId { get; init; }

        public static AccountChange Of(AccountOutcome outcome)
        {
            return new AccountChange(outcome, false, null, Array.Empty<string>());
        }
    }

    /// <summary>
    /// The admin API's reads and writes of accounts in the core database. Creating an account and the console's password
    /// reset stay in <c>UserProfileManager</c> (one implementation each); what is here is what needs a transaction of its own: blocking, unblocking,
    /// deleting and setting a password, because each decides who can use an account.
    ///
    /// <para><b>Every write is one transaction that takes the account's row and its grants under lock</b>, checks the no-takeover rule against the grants it
    /// just read (<see cref="AdminScopes.EscalationByTakingOver"/>: a grant made while the check ran waits for the commit, so a scope the caller lacks
    /// cannot arrive between the check and the write), and then writes. <b>A block or delete also closes the last-holder gap</b> ADR 0036 documented:
    /// it takes the <c>auth:login</c> rows and then the holders of each scope the account holds, in the order <see cref="MySQLAdminAccess.RemoveGuarded"/>
    /// takes them, so a removal and a block (or two blocks) at once wait for each other, and refuses (<see cref="AccountOutcome.LastHolder"/>) when the account is
    /// the only holder that counts of any scope. A block that <i>website software</i> writes straight into <c>users</c> is not covered: nothing can be.</para>
    ///
    /// <para>The markers: an account that holds an Argon2id hash is blocked with <c>passwordHash = 'NoPass'</c>, which loses nothing (its placeholder is in
    /// <c>passwordMarker</c>, and unblocking copies it back); a legacy account whose salt is empty and whose email fits the salt column (32 characters) is blocked the
    /// way the website does it, <c>passwordSalt = email</c>, which is just as lossless; any other legacy account can only be blocked with <c>NoPass</c>, which
    /// overwrites its only hash, so unblocking it needs a new password (<see cref="AccountOutcome.NeedsPassword"/>). Setting a password on a blocked account leaves it blocked.
    /// Nothing here logs a value: the callers audit by id.</para>
    /// </summary>
    public sealed class MySQLAdminAccounts
    {
        /// <summary>The most one search page holds, and the furthest offset it may start from.</summary>
        public const int MaxPage = 200;

        public const int MaxOffset = 100000;

        /// <summary>The longest name or email a search takes (a longer one cannot match a column).</summary>
        public const int MaxSearchLength = 255;

        private const string Columns = "UUID, username, lastname, email, created, lastLogin, passwordHash, passwordSalt";

        private readonly ConnectionFactory m_connections;

        /// <param name="connect">The core database's connection string (the schema that holds <c>users</c> and the grants).</param>
        public MySQLAdminAccounts(string connect)
        {
            m_connections = new ConnectionFactory("MySQL", connect);
        }

        // ---- reads ----

        /// <summary>The account with this id as the database has it now, or null.</summary>
        public AccountRow Find(Guid id)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                List<Dictionary<string, string>> rows = conn.QueryWithResults("SELECT " + Columns + " FROM users WHERE UUID = ?id",
                    new Dictionary<string, object> { ["?id"] = MySQLAdminAccess.Text(id) });
                return rows.Count == 0 ? null : ToRow(rows[0]);
            }
        }

        /// <summary>
        /// The account with this id as <c>GET /v1/users/{id}</c> shows it: <see cref="Find"/>'s row, its home (the regions' zero id and zero numbers where none is stored), its partner (null for none) and its preferences (the in-world defaults
        /// when it has no <c>userpreferences</c> row). Null when there is no such account. A read: nothing is written, and the row is not locked.
        /// </summary>
        public AccountDetail FindDetail(Guid id)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                Dictionary<string, object> parms = new Dictionary<string, object> { ["?id"] = MySQLAdminAccess.Text(id) };
                List<Dictionary<string, string>> rows = conn.QueryWithResults("SELECT " + Columns + ", " + HomeColumns + ", partner FROM users WHERE UUID = ?id", parms);
                if (rows.Count == 0)
                    return null;

                AccountRow row = ToRow(rows[0]);
                if (row == null)
                    return null;

                List<Dictionary<string, string>> preferences = conn.QueryWithResults("SELECT recv_ims_via_email, listed_in_directory FROM userpreferences WHERE user_id = ?id", parms);
                return new AccountDetail(row, ToHome(rows[0]), Guid.TryParse(rows[0]["partner"], out Guid partner) && partner != Guid.Empty ? partner : null, ToPreferences(preferences));
            }
        }

        private const string HomeColumns = "homeRegion, homeRegionID, homeLocationX, homeLocationY, homeLocationZ, homeLookAtX, homeLookAtY, homeLookAtZ";

        private static AccountHome ToHome(Dictionary<string, string> row)
        {
            return new AccountHome(
                UInt64.TryParse(row["homeRegion"], NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong handle) ? handle : 0UL,
                Guid.TryParse(row["homeRegionID"], out Guid region) ? region : Guid.Empty,
                ReadFloat(row["homeLocationX"]), ReadFloat(row["homeLocationY"]), ReadFloat(row["homeLocationZ"]),
                ReadFloat(row["homeLookAtX"]), ReadFloat(row["homeLookAtY"]), ReadFloat(row["homeLookAtZ"]));
        }

        private static float ReadFloat(string text)
        {
            return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value) ? AccountHome.SixDigits(value) : 0f;
        }

        /// <summary>The stored preferences, or the in-world defaults (<c>UserPreferencesData.GetDefaultPreferences</c>) when there is no row.</summary>
        private static AccountPreferences ToPreferences(List<Dictionary<string, string>> rows)
        {
            if (rows.Count == 0)
                return new AccountPreferences(true, false);

            return new AccountPreferences(Flag(rows[0]["recv_ims_via_email"]), Flag(rows[0]["listed_in_directory"]));
        }

        private static bool Flag(string text)
        {
            return text == "1" || String.Equals(text, "true", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Accounts by name and email, <paramref name="take"/> from <paramref name="skip"/>, ordered by name. <paramref name="name"/> is one word (a first or last name
        /// that begins with it) or two (a first name and a last name that begin with them); <paramref name="email"/> is the exact address; both given: both must match;
        /// neither: every account. A value no stored name or address could equal (a character outside the Basic Multilingual Plane) finds nothing.
        /// </summary>
        public IReadOnlyList<AccountRow> Search(string name, string email, int skip, int take)
        {
            List<string> where = new List<string>();
            Dictionary<string, object> parms = new Dictionary<string, object>();

            if (name != null)
            {
                string[] words = name.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (words.Length == 0 || words.Length > 2 || words.Any(IdentifierText.HasUnpairedSurrogate))
                    return Array.Empty<AccountRow>();

                parms["?first"] = Prefix(words[0]);
                if (words.Length == 1)
                {
                    where.Add("(username LIKE ?first ESCAPE '|' OR lastname LIKE ?first ESCAPE '|')");
                }
                else
                {
                    parms["?last"] = Prefix(words[1]);
                    where.Add("(username LIKE ?first ESCAPE '|' AND lastname LIKE ?last ESCAPE '|')");
                }
            }

            if (email != null)
            {
                if (email.Length == 0 || IdentifierText.CannotMatchAnIdentifier(email))
                    return Array.Empty<AccountRow>();

                parms["?email"] = email;
                where.Add("email = ?email");
            }

            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryWithResults(
                        "SELECT " + Columns + " FROM users" + (where.Count == 0 ? String.Empty : " WHERE " + String.Join(" AND ", where))
                        + " ORDER BY username, lastname, UUID LIMIT " + Math.Max(0, skip) + ", " + Math.Max(0, take), parms)
                    .Select(ToRow).Where(r => r != null).ToList();
            }
        }

        // A prefix pattern: the value with LIKE's wildcards (and the escape itself) made literal, then a wildcard.
        private static string Prefix(string word)
        {
            return word.Replace("|", "||", StringComparison.Ordinal).Replace("%", "|%", StringComparison.Ordinal).Replace("_", "|_", StringComparison.Ordinal) + "%";
        }

        private static AccountRow ToRow(Dictionary<string, string> row)
        {
            if (!Guid.TryParse(row["UUID"], out Guid id))
                return null;

            return new AccountRow(id, row["username"] ?? String.Empty, row["lastname"] ?? String.Empty, row["email"] ?? String.Empty,
                Int(row["created"]), Int(row["lastLogin"]), PasswordVerifier.IsBlocked(row["passwordHash"], row["passwordSalt"], row["email"]));
        }

        private static int Int(string text)
        {
            return Int32.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : 0;
        }

        /// <summary>
        /// A look before the work: whether the account exists, and which scopes it holds that the caller lacks. Not a decision (the write decides, under lock): it lets a route
        /// refuse before it spends an Argon2id hash on a request that cannot succeed. Null when there is no such account.
        /// </summary>
        public IReadOnlyList<string> LacksToTakeOver(Guid id, IEnumerable<string> callerHeld)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                if (conn.QueryWithResults("SELECT UUID FROM users WHERE UUID = ?id", new Dictionary<string, object> { ["?id"] = MySQLAdminAccess.Text(id) }).Count == 0)
                    return null;

                return AdminScopes.EscalationByTakingOver(callerHeld, MySQLAdminAccess.ReadGrants(conn, id, false).Select(g => g.Scope));
            }
        }

        // ---- writes ----

        /// <summary>The columns of the account that a write reads under lock.</summary>
        private sealed class Stored
        {
            public Guid Id;
            public string First;
            public string Last;
            public string Hash;
            public string Salt;
            public string Hash2;
            public string Marker;
            public string Email;
            public int GodLevel;

            /// <summary>The account's partner as the row holds it; <see cref="Guid.Empty"/> for none (the column's default, or a value that is no id).</summary>
            public Guid Partner;

            public bool NoPass
            {
                get { return Hash == PasswordVerifier.NoPassMarker; }
            }

            public bool SaltMarker
            {
                get { return !String.IsNullOrEmpty(Salt) && String.Equals(Salt, Email, StringComparison.Ordinal); }
            }

            public bool Blocked
            {
                get { return PasswordVerifier.IsBlocked(Hash, Salt, Email); }
            }

            /// <summary>The account is soft-deleted: <see cref="SoftDelete"/> leaves exactly this (<c>NoPass</c>, no Argon2id hash, no salt, the address that cannot receive mail).</summary>
            public bool Deleted
            {
                get { return NoPass && String.IsNullOrEmpty(Hash2) && String.IsNullOrEmpty(Marker) && String.IsNullOrEmpty(Salt) && AccountRules.IsDeletedEmail(Id, Email); }
            }

            /// <summary>The Argon2id hash and its placeholder are both there, so <c>NoPass</c> can be undone by copying the placeholder back.</summary>
            public bool Restorable
            {
                get { return !String.IsNullOrEmpty(Hash2) && !String.IsNullOrEmpty(Marker) && Marker.Length == LoginSecret.HexLength; }
            }

            /// <summary>
            /// The Argon2id hash is the account's current credential: <c>passwordHash</c> still equals the marker (the verifier's own test). A website that reset the password after the
            /// upgrade wrote a new legacy hash and left the Argon2id columns stale; <c>NoPass</c> over that would lose the new hash, and an unblock copying the marker back would bring the old password to life.
            /// </summary>
            public bool Current
            {
                get { return Restorable && String.Equals(Hash, Marker, StringComparison.Ordinal); }
            }
        }

        private const string StoredColumns = "username, lastname, passwordHash, passwordSalt, passwordHash2, passwordMarker, email, godLevel, partner";

        private static Stored ToStored(Guid id, Dictionary<string, string> row)
        {
            return new Stored
            {
                Id = id,
                First = row["username"],
                Last = row["lastname"],
                Hash = row["passwordHash"],
                Salt = row["passwordSalt"],
                Hash2 = row["passwordHash2"],
                Marker = row["passwordMarker"],
                Email = row["email"],
                GodLevel = Int(row["godLevel"]),
                Partner = Guid.TryParse(row["partner"], out Guid partner) ? partner : Guid.Empty,
            };
        }

        private delegate AccountChange Apply(ISimpleDB conn, Stored stored);

        /// <summary>
        /// The skeleton of every write: under one transaction, the grants rows that decide who counts (when the change can remove a holder), the account's row and
        /// its grants, locked; the no-takeover check against what was just read; then <paramref name="apply"/>. Deadlocks are retried, as the grants' own writes are.
        /// </summary>
        private AccountChange Change(Guid id, IEnumerable<string> callerHeld, bool mayRemoveAHolder, Apply apply)
        {
            IReadOnlyList<string> held = callerHeld as IReadOnlyList<string> ?? callerHeld.ToList();
            return MySQLAdminAccess.Retrying(() =>
            {
                using (ISimpleDB conn = m_connections.GetConnection())
                using (ITransaction transaction = conn.BeginTransaction())
                {
                    // The same order as MySQLAdminAccess.RemoveGuarded: the auth:login rows first, then scope by scope.
                    // Every write takes it, as every guarded removal does, so no two of them can wait for each other in a cycle.
                    HashSet<Guid> loginHolders = MySQLAdminAccess.LockLoginHolders(conn);

                    List<Dictionary<string, string>> rows = conn.QueryWithResults(
                        "SELECT " + StoredColumns + " FROM users WHERE UUID = ?id FOR UPDATE",
                        new Dictionary<string, object> { ["?id"] = MySQLAdminAccess.Text(id) });
                    if (rows.Count == 0)
                        return AccountChange.Of(AccountOutcome.NotFound);

                    Stored stored = ToStored(id, rows[0]);

                    // The grants are locked, so a scope granted to the account while this runs waits for the commit: the check below is about the account as it is written.
                    HashSet<string> grants = new HashSet<string>(MySQLAdminAccess.ReadGrants(conn, id, true).Select(g => g.Scope), StringComparer.Ordinal);
                    IReadOnlyList<string> lacking = AdminScopes.EscalationByTakingOver(held, grants);
                    if (lacking.Count > 0)
                        return new AccountChange(AccountOutcome.Escalation, false, null, lacking);

                    if (mayRemoveAHolder && !stored.Blocked && grants.Contains(AdminScopes.AuthLogin))
                    {
                        // The account counts as a holder of everything it holds, today. After the change it will not, so each scope needs another holder that counts
                        // (a scope granted one by one has no last holder to protect: ADR 0052 point 3).
                        foreach (string scope in grants.Where(AdminScopes.HasLastHolderGuard).OrderBy(s => s, StringComparer.Ordinal))
                        {
                            List<Guid> holders = new List<Guid>();
                            foreach (Dictionary<string, string> row in conn.QueryWithResults(
                                "SELECT userId FROM adminapi_account_scopes WHERE " + MySQLAdminAccess.ScopeIs + " ORDER BY userId FOR UPDATE", new Dictionary<string, object> { ["?scope"] = scope }))
                            {
                                if (Guid.TryParse(row["userId"], out Guid holder))
                                    holders.Add(holder);
                            }

                            HashSet<Guid> counting = MySQLAdminAccess.Counting(conn, holders, loginHolders);
                            if (!counting.Any(h => h != id))
                                return new AccountChange(AccountOutcome.LastHolder, false, scope, Array.Empty<string>());
                        }
                    }

                    AccountChange result = apply(conn, stored);
                    if (result.Outcome == AccountOutcome.Done)
                        transaction.Commit();
                    return result;
                }
            });
        }

        private static AccountChange Done(bool changed)
        {
            return new AccountChange(AccountOutcome.Done, changed, null, Array.Empty<string>());
        }

        /// <summary>
        /// Blocks an account: it cannot log in, to the viewer or the admin API, and no longer counts as a holder of any scope. Refused when the caller lacks a scope the account
        /// holds, and when the account is the only holder that counts of one (checked in the same transaction as the write). Blocking a blocked account is <c>Done</c> with nothing changed.
        /// </summary>
        public AccountChange Block(Guid id, IEnumerable<string> callerHeld)
        {
            return Change(id, callerHeld, true, (conn, stored) =>
            {
                // A blocked account has no pending password reset code, whether this call blocks it or finds it blocked: a code is a way to a new password, and an operator who blocks an account after an incident
                // must not have to remember a code given out earlier (L2 of the C3 security review).
                PasswordResetStore.Remove(conn, id);
                if (stored.Blocked)
                    return Done(false);

                // Lossless first: NoPass over an Argon2id hash that is the current credential (the placeholder is kept in the marker); then the website's own marker when the
                // email fits the salt column. Otherwise NoPass overwrites the only current hash, and the Argon2id columns (stale, or none) go too, so that an unblock cannot bring back a password that was replaced.
                string sql;
                if (stored.Current)
                    sql = "UPDATE users SET passwordHash = 'NoPass' WHERE UUID = ?id";
                else if (String.IsNullOrEmpty(stored.Salt) && !String.IsNullOrEmpty(stored.Email) && stored.Email.Length <= 32)
                    sql = "UPDATE users SET passwordSalt = email WHERE UUID = ?id";
                else
                    sql = "UPDATE users SET passwordHash = 'NoPass', passwordHash2 = NULL, passwordScheme = NULL, passwordMarker = NULL WHERE UUID = ?id";

                conn.QueryNoResults(sql, new Dictionary<string, object> { ["?id"] = MySQLAdminAccess.Text(id) });
                return Done(true);
            });
        }

        /// <summary>
        /// Soft-deletes an account: blocked for good (<c>NoPass</c>, no Argon2id hash, no salt), its email replaced by an address that cannot receive mail
        /// (<see cref="AccountRules.DeletedEmail"/>); every row of the account and its name are kept. The same refusals as <see cref="Block"/>. It is undone only by setting a
        /// password and unblocking, which an operator may do on purpose.
        /// </summary>
        public AccountChange SoftDelete(Guid id, IEnumerable<string> callerHeld)
        {
            return Change(id, callerHeld, true, (conn, stored) =>
            {
                PasswordResetStore.Remove(conn, id);
                if (stored.Deleted)
                    return Done(false);

                conn.QueryNoResults(
                    "UPDATE users SET passwordHash = 'NoPass', passwordSalt = '', passwordHash2 = NULL, passwordScheme = NULL, passwordMarker = NULL, email = ?email WHERE UUID = ?id",
                    new Dictionary<string, object> { ["?id"] = MySQLAdminAccess.Text(id), ["?email"] = AccountRules.DeletedEmail(id) });
                return Done(true);
            });
        }

        /// <summary>
        /// Unblocks an account: clears the marker the block wrote (<c>NoPass</c> gives way to the placeholder in <c>passwordMarker</c>; a salt equal to the email is emptied).
        /// <see cref="AccountOutcome.NeedsPassword"/> when <c>NoPass</c> cannot be undone because no Argon2id hash is stored: set a password first. Unblocking an account that is not blocked is <c>Done</c> with nothing changed.
        /// </summary>
        public AccountChange Unblock(Guid id, IEnumerable<string> callerHeld)
        {
            return Change(id, callerHeld, false, (conn, stored) =>
            {
                if (!stored.Blocked)
                    return Done(false);

                string hash = stored.Hash;
                string salt = stored.Salt;
                if (stored.NoPass)
                {
                    if (!stored.Restorable)
                        return AccountChange.Of(AccountOutcome.NeedsPassword);
                    hash = stored.Marker;
                }

                if (stored.SaltMarker)
                    salt = String.Empty;

                conn.QueryNoResults("UPDATE users SET passwordHash = ?hash, passwordSalt = ?salt WHERE UUID = ?id",
                    new Dictionary<string, object> { ["?id"] = MySQLAdminAccess.Text(id), ["?hash"] = hash, ["?salt"] = salt });
                return Done(true);
            });
        }

        // ---- changes of what an account is (ADR 0052 point 5) ----

        /// <summary>
        /// The shared rules of an account change that is not about who may log in (a rename now; an email, a home, preferences and a partner after it): <see cref="Change"/>'s one locked read gives the order <c>404</c>
        /// (<see cref="AccountOutcome.NotFound"/>), the takeover rule (<see cref="AccountOutcome.Escalation"/>, no scope named), and then <b>a soft-deleted account changes nothing</b> (<see cref="AccountOutcome.Deleted"/>) before
        /// <paramref name="apply"/> runs. A blocked account and an account with an in-world god level may be changed: a block is about logging in, and none of these writes gives the caller a way into the account. Nothing here ends a
        /// token or a session: no such change takes access away.
        /// </summary>
        private AccountChange Edit(Guid id, IEnumerable<string> callerHeld, Apply apply)
        {
            return Change(id, callerHeld, false, (conn, stored) => stored.Deleted ? AccountChange.Of(AccountOutcome.Deleted) : apply(conn, stored));
        }

        /// <summary>
        /// Renames an account (<c>PUT /v1/users/{id}/name</c>, ADR 0052 point 5). <paramref name="firstName"/> and <paramref name="lastName"/> are read already (<c>AccountCreation.ReadNames</c>). In the locked read of <see cref="Edit"/>:
        /// the same name is <see cref="AccountOutcome.Done"/> with nothing changed; an account that is logged in is <see cref="AccountOutcome.Online"/>; a change of case alone is stored with no look-alike or reserved check; any other
        /// is checked as a new name is: <see cref="AccountOutcome.NameTaken"/> by the column's collation (and by its unique key, which settles a race), then the skeleton keys of <paramref name="names"/> claimed before the write
        /// (<see cref="NameGuard.AdmitAdditional"/>) and <see cref="AccountOutcome.NameUnavailable"/> for a look-alike of another account's name or a reserved pattern (unless <paramref name="allowReservedName"/>, which the caller may
        /// only pass when it holds <c>names:override</c>). <b>A refusal or failure after the claim releases only the keys this call claimed</b>; the old name's keys stay with the account. <c>display_names</c> is not touched.
        /// </summary>
        public AccountChange Rename(Guid id, IEnumerable<string> callerHeld, string firstName, string lastName, NameGuard names, bool allowReservedName)
        {
            if (names == null)
                throw new ArgumentNullException(nameof(names));

            // Every key claimed over the attempts of a deadlock retry: the release after a failure is by these.
            List<string> claimed = new List<string>();
            AccountChange change;
            try
            {
                change = Edit(id, callerHeld, (conn, stored) => ApplyRename(conn, stored, firstName, lastName, names, allowReservedName, claimed));
            }
            catch
            {
                ReleaseClaimed(names, id, claimed);
                throw;
            }

            if (change.Outcome != AccountOutcome.Done)
                ReleaseClaimed(names, id, claimed);
            return change;
        }

        private static void ReleaseClaimed(NameGuard names, Guid id, List<string> claimed)
        {
            if (claimed.Count == 0)
                return;

            try
            {
                names.ReleaseKeys(NameSet.Account, MySQLAdminAccess.Text(id), claimed);
            }
            catch (Exception e)
            {
                // The type only. The keys stay recorded for an account that did not take the name: the orphan report lists them, and an operator releases them.
                log4net.LogManager.GetLogger(typeof(MySQLAdminAccounts)).WarnFormat("[ACCOUNTS]: The skeleton keys a rename claimed could not be released ({0}); halcyon-admin names orphans lists them.", e.GetType().Name);
            }
        }

        private AccountChange ApplyRename(ISimpleDB conn, Stored stored, string firstName, string lastName, NameGuard names, bool allowReservedName, List<string> claimed)
        {
            if (String.Equals(stored.First, firstName, StringComparison.Ordinal) && String.Equals(stored.Last, lastName, StringComparison.Ordinal))
                return Done(false);

            // A logged-in avatar carries the name it logged in with from region to region: a rename now would split its name for everyone around it.
            if (conn.QueryWithResults("SELECT agentOnline FROM agents WHERE UUID = ?id", new Dictionary<string, object> { ["?id"] = MySQLAdminAccess.Text(stored.Id) })
                .Any(r => Int(r["agentOnline"]) != 0))
                return AccountChange.Of(AccountOutcome.Online);

            Dictionary<string, object> parms = new Dictionary<string, object> { ["?id"] = MySQLAdminAccess.Text(stored.Id), ["?first"] = firstName, ["?last"] = lastName };
            const string write = "UPDATE users SET username = ?first, lastname = ?last WHERE UUID = ?id";

            // A change of case alone is not a new name (ADR 0044): stored as asked, with no look-alike or reserved check and no new key.
            // The same simple case folding a region's rename uses (RegionDefinitionRules.IsSameName): the names a rename may re-case are the ones that differ only by it.
            if (RegionDefinitionRules.IsSameName(stored.First, firstName) && RegionDefinitionRules.IsSameName(stored.Last, lastName))
            {
                conn.QueryNoResults(write, parms);
                return Done(true);
            }

            // The name in use, whatever its case, accents and width (the column's collation), is its own answer.
            if (NameInUse(conn, parms))
                return AccountChange.Of(AccountOutcome.NameTaken);

            string canonical = AccountRules.CanonicalUserName(firstName, lastName);
            bool overridden = allowReservedName && names.IsReserved(canonical);
            string owner = MySQLAdminAccess.Text(stored.Id);
            NameVerdict verdict = names.AdmitAdditional(NameSet.Account, canonical, owner, out IReadOnlyList<string> fresh, allowReservedName);
            claimed.AddRange(fresh);
            if (names.Refuses(verdict))
            {
                // Two renames cannot meet here (every account write takes the auth:login rows first, so one waits for the other's commit and sees its name above). An account made or registered at the same time takes no such lock: its claim
                // can hold while its row is a moment behind. Taken is the true answer once the row is there.
                return AccountChange.Of(NameInUse(conn, parms) ? AccountOutcome.NameTaken : AccountOutcome.NameUnavailable);
            }

            try
            {
                conn.QueryNoResults(write, parms);
            }
            catch (MySqlException e) when (e.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
            {
                // Another account took the name between the check and the write (the website writes this table too): the unique key `usernames` is the backstop.
                return AccountChange.Of(AccountOutcome.NameTaken);
            }

            return new AccountChange(AccountOutcome.Done, true, null, Array.Empty<string>()) { ReservedNameOverridden = overridden };
        }

        private static bool NameInUse(ISimpleDB conn, Dictionary<string, object> parms)
        {
            return conn.QueryWithResults("SELECT UUID FROM users WHERE username = ?first AND lastname = ?last AND UUID <> ?id LIMIT 1", parms).Count > 0;
        }

        /// <summary>
        /// A look before the work of a change that must ask someone else first (the home route asks the grid server, which takes seconds and must not be done while the locks of a write are held): the same order as <see cref="Edit"/>,
        /// <see cref="AccountOutcome.NotFound"/>, <see cref="AccountOutcome.Escalation"/>, <see cref="AccountOutcome.Deleted"/>, and <see cref="AccountOutcome.Done"/> when the account may be changed as far as this look can tell. Not a decision: the
        /// write decides again under lock.
        /// </summary>
        public AccountChange Precheck(Guid id, IEnumerable<string> callerHeld)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                List<Dictionary<string, string>> rows = conn.QueryWithResults("SELECT " + StoredColumns + " FROM users WHERE UUID = ?id", new Dictionary<string, object> { ["?id"] = MySQLAdminAccess.Text(id) });
                if (rows.Count == 0)
                    return AccountChange.Of(AccountOutcome.NotFound);

                IReadOnlyList<string> lacking = AdminScopes.EscalationByTakingOver(callerHeld, MySQLAdminAccess.ReadGrants(conn, id, false).Select(g => g.Scope));
                if (lacking.Count > 0)
                    return new AccountChange(AccountOutcome.Escalation, false, null, lacking);

                return ToStored(id, rows[0]).Deleted ? AccountChange.Of(AccountOutcome.Deleted) : Done(false);
            }
        }

        /// <summary>
        /// Sets an account's email (<c>PUT /v1/users/{id}/email</c>, ADR 0052 point 5): <paramref name="email"/> is read already (printable ASCII, one <c>@</c>, a dotted domain, at most 250 characters, not the form of a deleted account's
        /// address), or empty to clear it. The same address is <see cref="AccountOutcome.Done"/> with nothing changed; two accounts may share one. <b>A website's block is kept:</b> the website blocks an account by setting its salt to its email, so
        /// a new email alone would unblock it; the salt follows the email when the address fits the salt column (1 to 32 characters), and otherwise the block is made the way <see cref="Block"/> makes it for an account that cannot carry the website's
        /// marker (<c>NoPass</c>, when an Argon2id hash that is the current credential is kept for the unblock). A legacy hash would be lost by that, so the change is <see cref="AccountOutcome.PasswordWouldBeLost"/> and nothing is written.
        /// </summary>
        public AccountChange SetEmail(Guid id, IEnumerable<string> callerHeld, string email)
        {
            string wanted = email ?? String.Empty;
            return Edit(id, callerHeld, (conn, stored) =>
            {
                if (String.Equals(stored.Email ?? String.Empty, wanted, StringComparison.Ordinal))
                    return Done(false);

                Dictionary<string, object> parms = new Dictionary<string, object> { ["?id"] = MySQLAdminAccess.Text(id), ["?email"] = wanted };
                string sql = "UPDATE users SET email = ?email WHERE UUID = ?id";
                if (stored.SaltMarker && !stored.NoPass)
                {
                    if (wanted.Length >= 1 && wanted.Length <= 32)
                        sql = "UPDATE users SET email = ?email, passwordSalt = ?email WHERE UUID = ?id";
                    else if (stored.Current)
                        sql = "UPDATE users SET email = ?email, passwordSalt = '', passwordHash = 'NoPass' WHERE UUID = ?id";
                    else
                        return AccountChange.Of(AccountOutcome.PasswordWouldBeLost);
                }

                conn.QueryNoResults(sql, parms);
                return Done(true);
            });
        }

        /// <summary>
        /// Sets an account's home (<c>PUT /v1/users/{id}/home</c>, ADR 0052 point 5) to <paramref name="home"/>, whose region the grid server has named already: the columns an in-world "set home" writes together
        /// (<c>UserProfileFields.Home</c>), in one statement, so that the later of the two writes wins whole. The same home is <see cref="AccountOutcome.Done"/> with nothing changed.
        /// </summary>
        public AccountChange SetHome(Guid id, IEnumerable<string> callerHeld, AccountHome home)
        {
            return Edit(id, callerHeld, (conn, stored) =>
            {
                Dictionary<string, object> parms = new Dictionary<string, object> { ["?id"] = MySQLAdminAccess.Text(id) };
                List<Dictionary<string, string>> rows = conn.QueryWithResults("SELECT " + HomeColumns + " FROM users WHERE UUID = ?id", parms);
                if (rows.Count > 0 && ToHome(rows[0]) == home)
                    return Done(false);

                parms["?homeRegion"] = home.RegionHandle;
                parms["?homeRegionID"] = home.RegionId.ToString("D");
                parms["?homeLocationX"] = home.X;
                parms["?homeLocationY"] = home.Y;
                parms["?homeLocationZ"] = home.Z;
                parms["?homeLookAtX"] = home.LookAtX;
                parms["?homeLookAtY"] = home.LookAtY;
                parms["?homeLookAtZ"] = home.LookAtZ;
                conn.QueryNoResults(
                    "UPDATE users SET homeRegion = ?homeRegion, homeRegionID = ?homeRegionID, homeLocationX = ?homeLocationX, homeLocationY = ?homeLocationY, homeLocationZ = ?homeLocationZ, "
                    + "homeLookAtX = ?homeLookAtX, homeLookAtY = ?homeLookAtY, homeLookAtZ = ?homeLookAtZ WHERE UUID = ?id", parms);
                return Done(true);
            });
        }

        /// <summary>
        /// Sets an account's preferences (<c>PUT /v1/users/{id}/preferences</c>, ADR 0052 point 5). A member that is null is kept as stored, or takes the in-world default
        /// (<c>UserPreferencesData.GetDefaultPreferences</c>: messages to email on, listing off) when the account has no <c>userpreferences</c> row. The row is read under lock, merged, and written by <b>one upsert that names its columns</b>;
        /// a result that is what the account already has (the defaults, with no row) writes nothing. <see cref="AccountChange.Preferences"/> is the result either way.
        /// </summary>
        public AccountChange SetPreferences(Guid id, IEnumerable<string> callerHeld, bool? imToEmail, bool? listedInDirectory)
        {
            return Edit(id, callerHeld, (conn, stored) =>
            {
                Dictionary<string, object> parms = new Dictionary<string, object> { ["?id"] = MySQLAdminAccess.Text(id) };
                AccountPreferences current = ToPreferences(conn.QueryWithResults("SELECT recv_ims_via_email, listed_in_directory FROM userpreferences WHERE user_id = ?id FOR UPDATE", parms));
                AccountPreferences next = new AccountPreferences(imToEmail ?? current.ImToEmail, listedInDirectory ?? current.ListedInDirectory);
                if (next == current)
                    return Done(false) with { Preferences = next };

                parms["?im"] = next.ImToEmail ? 1 : 0;
                parms["?listed"] = next.ListedInDirectory ? 1 : 0;
                conn.QueryNoResults(
                    "INSERT INTO userpreferences (user_id, recv_ims_via_email, listed_in_directory) VALUES (?id, ?im, ?listed) "
                    + "ON DUPLICATE KEY UPDATE recv_ims_via_email = VALUES(recv_ims_via_email), listed_in_directory = VALUES(listed_in_directory)", parms);
                return Done(true) with { Preferences = next };
            });
        }

        // ---- a partnership: two accounts, one transaction (ADR 0052 point 5) ----

        /// <summary>One of the two accounts of a pair write: its row as read under lock (null when there is no such account) and the scopes it holds that the caller lacks (the takeover rule's finding, empty for none).</summary>
        private sealed class Side
        {
            public Stored Row;
            public IReadOnlyList<string> Lacking = Array.Empty<string>();

            public bool Exists
            {
                get { return Row != null; }
            }
        }

        private delegate AccountChange ApplyPair(ISimpleDB conn, Side account, Side other);

        /// <summary>The most times an end of a partnership looks again because the partner it read before taking its locks was no longer the account's when it had them.</summary>
        private const int MaxLookAgains = 5;

        private const string NoPartner = "00000000-0000-0000-0000-000000000000";

        /// <summary>
        /// The skeleton of a write that changes two accounts, for a partnership: under one transaction, <b>the <c>auth:login</c> rows first (as every account write takes them), then both <c>users</c> rows <c>FOR UPDATE</c> in id order</b>
        /// (the order of the ids' text, whichever account the request names first), then the grants of each account that exists, locked in the same order; <paramref name="apply"/> then decides from what it was given and writes both rows or neither
        /// (the transaction commits only on <see cref="AccountOutcome.Done"/>, so any other outcome, and an exception, takes everything back). Two partnerships at once take their rows in the one order and cannot wait for each other in a cycle;
        /// a deadlock with another kind of write is retried, as the single-account writes' are.
        /// </summary>
        private AccountChange ChangePair(Guid id, Guid other, IEnumerable<string> callerHeld, ApplyPair apply)
        {
            if (id == other)
                throw new ArgumentException("A pair is two accounts.", nameof(other));

            IReadOnlyList<string> held = callerHeld as IReadOnlyList<string> ?? callerHeld.ToList();
            Guid[] order = String.CompareOrdinal(MySQLAdminAccess.Text(id), MySQLAdminAccess.Text(other)) < 0 ? new[] { id, other } : new[] { other, id };
            return MySQLAdminAccess.Retrying(() =>
            {
                using (ISimpleDB conn = m_connections.GetConnection())
                using (ITransaction transaction = conn.BeginTransaction())
                {
                    MySQLAdminAccess.LockLoginHolders(conn);

                    Dictionary<Guid, Side> sides = new Dictionary<Guid, Side>();
                    foreach (Guid account in order)
                    {
                        List<Dictionary<string, string>> rows = conn.QueryWithResults(
                            "SELECT " + StoredColumns + " FROM users WHERE UUID = ?id FOR UPDATE", new Dictionary<string, object> { ["?id"] = MySQLAdminAccess.Text(account) });
                        sides[account] = new Side { Row = rows.Count == 0 ? null : ToStored(account, rows[0]) };
                    }

                    // The grants are locked, so a scope granted to either account while this runs waits for the commit: the checks are about the accounts as they are written.
                    foreach (Guid account in order.Where(a => sides[a].Exists))
                        sides[account].Lacking = AdminScopes.EscalationByTakingOver(held, MySQLAdminAccess.ReadGrants(conn, account, true).Select(g => g.Scope));

                    AccountChange result = apply(conn, sides[id], sides[other]);
                    if (result.Outcome == AccountOutcome.Done)
                        transaction.Commit();
                    return result;
                }
            });
        }

        private static void WritePartner(ISimpleDB conn, Guid id, Guid partner)
        {
            conn.QueryNoResults("UPDATE users SET partner = ?partner WHERE UUID = ?id",
                new Dictionary<string, object> { ["?id"] = MySQLAdminAccess.Text(id), ["?partner"] = partner == Guid.Empty ? NoPartner : MySQLAdminAccess.Text(partner) });
        }

        private static AccountChange Escalation(IEnumerable<string> lacking)
        {
            return new AccountChange(AccountOutcome.Escalation, false, null, lacking.Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToList());
        }

        /// <summary>
        /// Records a partnership (<c>PUT /v1/users/{id}/partner</c>, ADR 0052 point 5): each account's <c>users.partner</c> set to the other, in the one transaction of <see cref="ChangePair"/>. The order of the refusals is the order of every account
        /// change, for both accounts: <see cref="AccountOutcome.NotFound"/> when either is missing (the same outcome for either, so that nothing says which), <see cref="AccountOutcome.Escalation"/> (the takeover rule on both),
        /// <see cref="AccountOutcome.Deleted"/> for either, then <see cref="AccountOutcome.PartnerTaken"/> when either has a partner other than the other. Two accounts that are partners already are <see cref="AccountOutcome.Done"/> with nothing
        /// changed; one row pointing at the other while the other's points at nobody is completed. <see cref="AccountChange.PartnerId"/> is <paramref name="partnerId"/>.
        /// </summary>
        public AccountChange SetPartner(Guid id, Guid partnerId, IEnumerable<string> callerHeld)
        {
            return ChangePair(id, partnerId, callerHeld, (conn, account, other) =>
            {
                if (!account.Exists || !other.Exists)
                    return AccountChange.Of(AccountOutcome.NotFound);

                IReadOnlyList<string> lacking = account.Lacking.Concat(other.Lacking).ToList();
                if (lacking.Count > 0)
                    return Escalation(lacking);

                if (account.Row.Deleted || other.Row.Deleted)
                    return AccountChange.Of(AccountOutcome.Deleted);

                if ((account.Row.Partner != Guid.Empty && account.Row.Partner != partnerId) || (other.Row.Partner != Guid.Empty && other.Row.Partner != id))
                    return AccountChange.Of(AccountOutcome.PartnerTaken);

                bool changed = false;
                if (account.Row.Partner != partnerId)
                {
                    WritePartner(conn, id, partnerId);
                    changed = true;
                }

                if (other.Row.Partner != id)
                {
                    WritePartner(conn, partnerId, id);
                    changed = true;
                }

                return Done(changed) with { PartnerId = partnerId };
            });
        }

        /// <summary>
        /// Ends a partnership on the word of one of the two (<c>DELETE /v1/users/{id}/partner</c>, ADR 0052 point 5): clears the account's <c>partner</c> and, when the partner's row points back, the partner's too, in the one transaction of
        /// <see cref="ChangePair"/>. The account is judged as every account change judges it (<see cref="AccountOutcome.NotFound"/>, <see cref="AccountOutcome.Escalation"/>, <see cref="AccountOutcome.Deleted"/>); <b>the partner's row is
        /// judged only when it is one this call changes</b>: the takeover rule applies to it then, and nothing is written when it fails. A partner that was deleted, or that no account has, does not hold the account back: the account is freed. A partner whose
        /// row points at someone else is left alone. An account with no partner is <see cref="AccountOutcome.Done"/> with nothing changed. <see cref="AccountChange.PartnerId"/> is the former partner.
        /// The partner is read before the locks are taken (a pair's rows are locked in id order, and the order needs both ids) and read again under them; when it is not the one first read, the call looks again.
        /// </summary>
        public AccountChange EndPartner(Guid id, IEnumerable<string> callerHeld)
        {
            IReadOnlyList<string> held = callerHeld as IReadOnlyList<string> ?? callerHeld.ToList();
            for (int attempt = 0; attempt < MaxLookAgains; attempt++)
            {
                Guid partner = PartnerOf(id);
                bool stale = false;
                AccountChange change;
                if (partner == Guid.Empty || partner == id)
                {
                    // No one to lock but the account itself (a row that points at itself is cleared, as a partner row no account has is).
                    change = Edit(id, held, (conn, stored) =>
                    {
                        if (stored.Partner != Guid.Empty && stored.Partner != id)
                        {
                            stale = true;
                            return Done(false);
                        }

                        if (stored.Partner == Guid.Empty)
                            return Done(false);

                        WritePartner(conn, id, Guid.Empty);
                        return Done(true);
                    });
                }
                else
                {
                    change = ChangePair(id, partner, held, (conn, account, other) =>
                    {
                        if (!account.Exists)
                            return AccountChange.Of(AccountOutcome.NotFound);
                        if (account.Lacking.Count > 0)
                            return Escalation(account.Lacking);
                        if (account.Row.Deleted)
                            return AccountChange.Of(AccountOutcome.Deleted);

                        if (account.Row.Partner != partner)
                        {
                            stale = true;
                            return Done(false);
                        }

                        bool pointsBack = other.Exists && other.Row.Partner == id;
                        if (pointsBack && other.Lacking.Count > 0)
                            return Escalation(other.Lacking);

                        WritePartner(conn, id, Guid.Empty);
                        if (pointsBack)
                            WritePartner(conn, partner, Guid.Empty);
                        return Done(true) with { PartnerId = partner };
                    });
                }

                if (!stale)
                    return change;
            }

            throw new InvalidOperationException("The partner of the account kept changing while its partnership was ended.");
        }

        /// <summary>The account's partner as the row holds it now, read without a lock; <see cref="Guid.Empty"/> for none or for no such account.</summary>
        private Guid PartnerOf(Guid id)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                List<Dictionary<string, string>> rows = conn.QueryWithResults("SELECT partner FROM users WHERE UUID = ?id", new Dictionary<string, object> { ["?id"] = MySQLAdminAccess.Text(id) });
                return rows.Count > 0 && Guid.TryParse(rows[0]["partner"], out Guid partner) ? partner : Guid.Empty;
            }
        }

        /// <summary>
        /// Stores a new password (the Argon2id hash and placeholder the caller made: <see cref="PasswordVerifier.HashNewPassword"/>) as the console's reset does, in all five
        /// columns at once, so a website's older hash and salt are gone, and clears the web login key in the same statement. <b>A blocked account stays blocked</b>: its marker is kept (the password is stored for when it is
        /// unblocked), so a password change can never be a way to unblock. The same takeover refusal as the other writes.
        /// </summary>
        public AccountChange SetPassword(Guid id, IEnumerable<string> callerHeld, string passwordHash2, string placeholder)
        {
            return Change(id, callerHeld, false, (conn, stored) =>
            {
                // Read in the same locked read as the grants. A password is the one write here that gives a caller a working login to the account, so it is not offered for a god avatar.
                if (stored.GodLevel > 0)
                    return AccountChange.Of(AccountOutcome.GodAccount);

                conn.QueryNoResults(
                    "UPDATE users SET passwordHash = ?hash, passwordSalt = ?salt, passwordHash2 = ?hash2, passwordScheme = 1, passwordMarker = ?marker, webLoginKey = ?noKey WHERE UUID = ?id",
                    new Dictionary<string, object>
                    {
                        ["?id"] = MySQLAdminAccess.Text(id),
                        ["?hash"] = stored.NoPass ? PasswordVerifier.NoPassMarker : placeholder,
                        ["?salt"] = stored.SaltMarker ? stored.Salt : String.Empty,
                        ["?hash2"] = passwordHash2,
                        ["?marker"] = placeholder,
                        ["?noKey"] = Guid.Empty.ToString(),   // a web login key made with the old password opens nothing now
                    });
                return Done(true);
            });
        }

        /// <summary>
        /// Makes the code of the password reset (<c>password_reset_codes</c>, core upgrade 27) for the account, replacing any it had. The same transaction and the same refusals as the other writes (the account
        /// is not there, or the caller lacks a scope it holds), and the god refusal of <see cref="SetPassword"/>: a code is a working way to a new password, so it is not offered for an in-world god. A blocked account may be given a
        /// code (the redeem refuses it while it is blocked). The times are the database's own.
        /// </summary>
        internal ResetIssue IssueResetCode(Guid id, IEnumerable<string> callerHeld, string codeHash, int lifetimeSeconds, Guid createdBy)
        {
            long expires = 0;
            IReadOnlyList<string> held = callerHeld as IReadOnlyList<string> ?? callerHeld.ToList();
            AccountChange change = Change(id, held, false, (conn, stored) =>
            {
                if (stored.GodLevel > 0)
                    return AccountChange.Of(AccountOutcome.GodAccount);

                long now = PasswordResetStore.Clock(conn);
                expires = now + lifetimeSeconds;
                PasswordResetStore.Put(conn, id, codeHash, now, expires, createdBy, held);
                return Done(true);
            });
            return new ResetIssue(change.Outcome, change.Outcome == AccountOutcome.Done ? expires : 0, change.Lacking);
        }

        /// <summary>
        /// Uses a password reset code and sets the password, as one transaction (the C3 security review's M2, L1, L5 and L6). The same order of locks as <see cref="Change"/> (the <c>auth:login</c> rows, the
        /// account's row, its grants), then the code's row, all locked, so that a block, a delete, a grant, a cancel or another redeem that comes at the same time waits and then finds what this call left. Refused (false, and
        /// nothing written or deleted) when the account is not there, is blocked or has an in-world god level, or when the code is missing, is not <paramref name="codeHash"/> (compared in fixed time) or has ended by the database's clock.
        /// Then <b>the issuer's take-over check is run again, as <c>PUT /v1/users/{id}/password</c> would run it now</b> (<see cref="IssuerMayStillTakeOver"/>): an issuer who fails it has the code deleted, committed, and the call is
        /// refused. Otherwise the five password columns and the web login key are written (as <see cref="SetPassword"/> writes them; the account is not blocked, so there is no marker to keep), the remembered computers
        /// of the account are deleted (whatever the user server's two-factor switch says: the table exists since core upgrade 25) and the code is deleted, and the transaction commits. An exception rolls everything back: the code and the
        /// old password stand, and no hash is made inside the lock (the caller made <paramref name="passwordHash2"/> first).
        /// </summary>
        internal bool RedeemResetCode(Guid id, string codeHash, string passwordHash2, string placeholder)
        {
            return MySQLAdminAccess.Retrying(() =>
            {
                using (ISimpleDB conn = m_connections.GetConnection())
                using (ITransaction transaction = conn.BeginTransaction())
                {
                    MySQLAdminAccess.LockLoginHolders(conn);

                    List<Dictionary<string, string>> rows = conn.QueryWithResults(
                        "SELECT passwordHash, passwordSalt, email, godLevel FROM users WHERE UUID = ?id FOR UPDATE",
                        new Dictionary<string, object> { ["?id"] = MySQLAdminAccess.Text(id) });
                    if (rows.Count == 0 || Int(rows[0]["godLevel"]) > 0 || PasswordVerifier.IsBlocked(rows[0]["passwordHash"], rows[0]["passwordSalt"], rows[0]["email"]))
                        return false;

                    HashSet<string> grants = new HashSet<string>(MySQLAdminAccess.ReadGrants(conn, id, true).Select(g => g.Scope), StringComparer.Ordinal);

                    List<Dictionary<string, string>> codes = conn.QueryWithResults(
                        "SELECT code_hash, expires, created_by, issuer_scopes, UNIX_TIMESTAMP() AS now FROM password_reset_codes WHERE user_id = ?id FOR UPDATE",
                        new Dictionary<string, object> { ["?id"] = MySQLAdminAccess.Text(id) });
                    if (codes.Count == 0 || !SameHash(codes[0]["code_hash"], codeHash) || Long(codes[0]["expires"]) <= Long(codes[0]["now"]))
                        return false;

                    Guid.TryParse(codes[0]["created_by"], out Guid issuer);
                    if (!IssuerMayStillTakeOver(conn, issuer, PasswordResetStore.SplitScopes(codes[0]["issuer_scopes"]), grants))
                    {
                        // The code was made by someone who could take this account over then and cannot now: it is no good to anyone, and the deletion is kept.
                        PasswordResetStore.Remove(conn, id);
                        transaction.Commit();
                        return false;
                    }

                    conn.QueryNoResults(
                        "UPDATE users SET passwordHash = ?hash, passwordSalt = ?salt, passwordHash2 = ?hash2, passwordScheme = 1, passwordMarker = ?marker, webLoginKey = ?noKey WHERE UUID = ?id",
                        new Dictionary<string, object>
                        {
                            ["?id"] = MySQLAdminAccess.Text(id),
                            ["?hash"] = placeholder,
                            ["?salt"] = String.Empty,
                            ["?hash2"] = passwordHash2,
                            ["?marker"] = placeholder,
                            ["?noKey"] = Guid.Empty.ToString(),
                        });
                    conn.QueryNoResults("DELETE FROM account_remembered_computers WHERE user_id = ?id", new Dictionary<string, object> { ["?id"] = MySQLAdminAccess.Text(id) });
                    PasswordResetStore.Remove(conn, id);
                    transaction.Commit();
                    return true;
                }
            });
        }

        private static bool SameHash(string stored, string typed)
        {
            return stored != null && typed != null
                && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(stored), System.Text.Encoding.ASCII.GetBytes(typed));
        }

        private static long Long(string text)
        {
            return Int64.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) ? value : 0;
        }

        /// <summary>
        /// The take-over check of making a code, run again when it is used, for the issuer as it is now. <b>An account</b> (<paramref name="issuer"/> is not all zeros): the account must exist, not be blocked (a blocked account
        /// cannot log in, and its tokens ended), hold <c>auth:login</c> and <c>users:write</c> (the grants are read under lock) and hold every scope the account being reset holds (<see cref="AdminScopes.EscalationByTakingOver"/>).
        /// <b>A service token</b> (all zeros): there is no account to read again, so the scopes it held when it made the code (<paramref name="storedScopes"/>) are the ones that count; whether the token itself has since been
        /// deleted cannot be told from here, which is the one thing this check does not cover for a code a service token made.
        /// </summary>
        private static bool IssuerMayStillTakeOver(ISimpleDB conn, Guid issuer, IReadOnlyList<string> storedScopes, HashSet<string> targetGrants)
        {
            IReadOnlyList<string> held = storedScopes;
            if (issuer != Guid.Empty)
            {
                List<Dictionary<string, string>> rows = conn.QueryWithResults(
                    "SELECT passwordHash, passwordSalt, email FROM users WHERE UUID = ?id FOR UPDATE", new Dictionary<string, object> { ["?id"] = MySQLAdminAccess.Text(issuer) });
                if (rows.Count == 0 || PasswordVerifier.IsBlocked(rows[0]["passwordHash"], rows[0]["passwordSalt"], rows[0]["email"]))
                    return false;

                held = MySQLAdminAccess.ReadGrants(conn, issuer, true).Select(g => g.Scope).ToList();
                if (!held.Contains(AdminScopes.AuthLogin, StringComparer.Ordinal))
                    return false;
            }

            return held.Contains(AdminScopes.UsersWrite, StringComparer.Ordinal) && AdminScopes.EscalationByTakingOver(held, targetGrants).Count == 0;
        }

        /// <summary>Removes the account's password reset code under the same checks (a god account holds none: <see cref="AccountChange.Changed"/> is false for it). <see cref="AccountChange.Changed"/> says whether there was one.</summary>
        internal AccountChange CancelResetCode(Guid id, IEnumerable<string> callerHeld)
        {
            return Change(id, callerHeld, false, (conn, stored) => Done(PasswordResetStore.Remove(conn, id)));
        }
    }
}
