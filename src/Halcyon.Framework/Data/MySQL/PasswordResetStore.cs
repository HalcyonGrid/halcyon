using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Halcyon.Data.SimpleDB;

namespace Halcyon.Data.MySQL
{
    /// <summary>
    /// A row of <c>password_reset_codes</c>: the SHA-256 of an operator's code (never the code), when it was made and when it ends, the account of the operator who made it (all zeros: a service token) and the scopes the issuer held
    /// when it made it (<see cref="IssuerScopes"/>; the take-over check of a service token's code is run against them, an account's against what it holds when the code is used). <see cref="Now"/> is
    /// the database's own clock at the read, so that an end is judged by one clock whichever copy of the user server asks.
    /// </summary>
    public sealed record ResetCodeRow(Guid User, string CodeHash, long Created, long Expires, Guid CreatedBy, long Now, IReadOnlyList<string> IssuerScopes = null);

    /// <summary>What making a code came to: <see cref="Expires"/> when <see cref="Outcome"/> is <see cref="AccountOutcome.Done"/>, the scopes the caller lacks when it is <see cref="AccountOutcome.Escalation"/>.</summary>
    public sealed record ResetIssue(AccountOutcome Outcome, long Expires, IReadOnlyList<string> Lacking);

    /// <summary>
    /// The table <c>password_reset_codes</c> in the core database (core upgrade 27, ADR 0051 decisions 9 and 15, brief 123 item C3 stage 1): at most one row per account. Making a code takes the account over check of
    /// <see cref="MySQLAdminAccounts"/> in its own transaction (<see cref="Issue"/>, <see cref="Cancel"/>). <b>Using one is one transaction</b> (<see cref="Redeem"/>): it locks the account and the code, checks the code
    /// (the hash, and the database's clock for its end), runs the issuer's take-over check again, writes the password, forgets the remembered computers and deletes the code, all or none, so that of two calls with
    /// one code there is one winner, a block or a delete that lands first wins, and a failure leaves the code and the old password as they were. Times are the database's (<c>UNIX_TIMESTAMP()</c>). Nothing here logs a hash or an id. The methods are virtual so that a
    /// test can stand in for the database.
    /// </summary>
    public class PasswordResetStore
    {
        private readonly ConnectionFactory m_connections;
        private readonly MySQLAdminAccounts m_accounts;

        /// <summary>For a test double.</summary>
        protected PasswordResetStore()
        {
        }

        /// <param name="coreConnection">The core database's connection string.</param>
        public PasswordResetStore(string coreConnection)
        {
            m_connections = new ConnectionFactory("MySQL", coreConnection);
            m_accounts = new MySQLAdminAccounts(coreConnection);
        }

        private static string Text(Guid id)
        {
            return id.ToString("D");
        }

        private static long Number(string text)
        {
            return long.Parse(text, CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Makes the account's code, replacing any it had: refused when the account is not there, when the caller lacks a scope the account holds, and for an in-world god account, all checked in the transaction that writes.
        /// </summary>
        public virtual ResetIssue Issue(Guid user, IReadOnlyList<string> held, string codeHash, int lifetimeSeconds, Guid createdBy)
        {
            return m_accounts.IssueResetCode(user, held, codeHash, lifetimeSeconds, createdBy);
        }

        /// <summary>Removes the account's code (<see cref="AccountChange.Changed"/> says whether there was one), under the same checks as <see cref="Issue"/> but for the god level, which holds no code to remove.</summary>
        public virtual AccountChange Cancel(Guid user, IReadOnlyList<string> held)
        {
            return m_accounts.CancelResetCode(user, held);
        }

        /// <summary>The account's row with the database's clock, or null when it has none.</summary>
        public virtual ResetCodeRow Find(Guid user)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                List<Dictionary<string, string>> rows = conn.QueryWithResults(
                    "SELECT code_hash, created, expires, created_by, issuer_scopes, UNIX_TIMESTAMP() AS now FROM password_reset_codes WHERE user_id = ?user",
                    new Dictionary<string, object> { ["?user"] = Text(user) });
                if (rows.Count == 0)
                    return null;

                Guid.TryParse(rows[0]["created_by"], out Guid by);
                return new ResetCodeRow(user, rows[0]["code_hash"], Number(rows[0]["created"]), Number(rows[0]["expires"]), by, Number(rows[0]["now"]), SplitScopes(rows[0]["issuer_scopes"]));
            }
        }

        /// <summary>
        /// Uses the code and sets the password, in one transaction (<see cref="MySQLAdminAccounts.RedeemResetCode"/>): true when the password was written (<paramref name="passwordHash2"/> is the Argon2id text and
        /// <paramref name="placeholder"/> the placeholder of <see cref="Halcyon.Security.PasswordVerifier.HashNewPassword"/>, made <b>before</b> the call so that no hash is made under a lock), with the code used up, the web login key
        /// cleared and the account's remembered computers forgotten. False for every refusal (no such account, blocked, an in-world god level, no code, a wrong or ended one) and nothing is changed, except that a code whose
        /// issuer may no longer take the account over is deleted. Throws when the database cannot answer or a write fails: nothing is changed then, the code included.
        /// </summary>
        public virtual bool Redeem(Guid user, string codeHash, string passwordHash2, string placeholder)
        {
            return m_accounts.RedeemResetCode(user, codeHash, passwordHash2, placeholder);
        }

        /// <summary>Deletes up to <paramref name="limit"/> rows whose code has ended; how many went. A read ignores an ended row before this runs: the sweep is tidiness.</summary>
        public virtual int Sweep(int limit)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryNoResults("DELETE FROM password_reset_codes WHERE expires <= UNIX_TIMESTAMP() LIMIT " + limit.ToString(CultureInfo.InvariantCulture));
            }
        }

        /// <summary>Writes the row inside the caller's transaction (<see cref="MySQLAdminAccounts"/> holds the account's row locked): the old row, if any, is replaced.</summary>
        internal static void Put(ISimpleDB conn, Guid user, string codeHash, long created, long expires, Guid createdBy, IEnumerable<string> issuerScopes)
        {
            conn.QueryNoResults(
                "INSERT INTO password_reset_codes (user_id, code_hash, created, expires, created_by, issuer_scopes) VALUES (?user, ?hash, ?created, ?expires, ?by, ?scopes) " +
                "ON DUPLICATE KEY UPDATE code_hash = VALUES(code_hash), created = VALUES(created), expires = VALUES(expires), created_by = VALUES(created_by), issuer_scopes = VALUES(issuer_scopes)",
                new Dictionary<string, object>
                {
                    ["?user"] = Text(user),
                    ["?hash"] = codeHash,
                    ["?created"] = created,
                    ["?expires"] = expires,
                    ["?by"] = Text(createdBy),
                    ["?scopes"] = JoinScopes(issuerScopes),
                });
        }

        /// <summary>The most characters the scopes of the issuer take in the row (<c>issuer_scopes</c>, core upgrade 27); every scope a token may hold fits.</summary>
        public const int IssuerScopesMaxLength = 1024;

        /// <summary>
        /// The scopes as the column keeps them: distinct, sorted, separated by a space. A list too long for the column keeps whole scopes from the front until the next does not fit: fewer scopes can only make the check
        /// that reads them stricter, never looser.
        /// </summary>
        internal static string JoinScopes(IEnumerable<string> scopes)
        {
            System.Text.StringBuilder text = new System.Text.StringBuilder();
            foreach (string scope in (scopes ?? Array.Empty<string>()).Where(x => !String.IsNullOrEmpty(x) && x.IndexOf(' ') < 0).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal))
            {
                if (text.Length + scope.Length + 1 > IssuerScopesMaxLength)
                    break;
                if (text.Length > 0)
                    text.Append(' ');
                text.Append(scope);
            }

            return text.ToString();
        }

        internal static string[] SplitScopes(string text)
        {
            return String.IsNullOrEmpty(text) ? Array.Empty<string>() : text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>Removes the row inside the caller's transaction; whether there was one.</summary>
        internal static bool Remove(ISimpleDB conn, Guid user)
        {
            return conn.QueryNoResults("DELETE FROM password_reset_codes WHERE user_id = ?user", new Dictionary<string, object> { ["?user"] = Text(user) }) > 0;
        }

        /// <summary>The database's clock, seconds since the epoch.</summary>
        internal static long Clock(ISimpleDB conn)
        {
            return Number(conn.QueryWithResults("SELECT UNIX_TIMESTAMP() AS now")[0]["now"]);
        }
    }
}
