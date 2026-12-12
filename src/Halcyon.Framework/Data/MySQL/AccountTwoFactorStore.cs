using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Halcyon.Data.SimpleDB;

namespace Halcyon.Data.MySQL
{
    /// <summary>
    /// A row of <c>account_two_factor</c>: the sealed code key (<see cref="Cipher"/>, <see cref="Nonce"/>, <see cref="KeyId"/>) and its state. <see cref="Confirmed"/> is 0 while the key has only been begun. <see cref="LastStep"/> is the
    /// last step of the clock a code was accepted for. <see cref="LockedUntil"/> is when the lock the guess limits put on the second factor ends. <see cref="Now"/> is the database's own clock at the read, so that a lock is judged
    /// by one clock whichever copy of the user server asks.
    /// </summary>
    public sealed record TwoFactorRow(Guid User, byte[] Cipher, byte[] Nonce, string KeyId, long Created, long Confirmed, long LastStep, int LockLevel, long LockedUntil, long Now);

    /// <summary>One remembered computer as a resident reads it: which viewer, and when. Neither value (the device value or the machine value) is on it, nor a hash of them.</summary>
    public sealed record RememberedComputer(Guid Id, string Viewer, long Created, long Expires, long LastUsed);

    /// <summary>
    /// The three tables of two-factor login in the core database (core upgrade 25, ADR 0051 decisions 12 and 15, brief 123 item C5 stage 1): <c>account_two_factor</c> (the sealed key and its state), <c>account_recovery_codes</c>
    /// (keyed hashes, each used once) and <c>account_remembered_computers</c> (hashes, a viewer name, a time). Every claim of "once" is <b>one conditional statement</b>, so that two copies of the user server cannot both win:
    /// a step of the clock (<see cref="AcceptStep"/>), a recovery code (<see cref="UseRecoveryCode"/>), the confirmation of the pending key (<see cref="Confirm"/>) and a lock (<see cref="Lock"/>). Times are the database's
    /// (<c>UNIX_TIMESTAMP()</c>). Binary columns are written with <c>UNHEX</c> and read with <c>HEX</c>. Nothing here logs a key, a hash or an id. The methods are virtual so that a test can stand in for the database.
    /// </summary>
    public class AccountTwoFactorStore
    {
        /// <summary>The most remembered computers an account keeps: past this the oldest goes.</summary>
        public const int MaxComputers = 10;

        private const int ViewerColumn = 128;

        private readonly ConnectionFactory m_connections;

        /// <summary>For a test double.</summary>
        protected AccountTwoFactorStore()
        {
        }

        /// <param name="coreConnection">The core database's connection string.</param>
        public AccountTwoFactorStore(string coreConnection)
        {
            m_connections = new ConnectionFactory("MySQL", coreConnection);
        }

        private static string Text(Guid id)
        {
            return id.ToString("D");
        }

        private static long Number(string text)
        {
            return long.Parse(text, CultureInfo.InvariantCulture);
        }

        // ---- the key and its state ----

        /// <summary>The account's row, or null when it has none.</summary>
        public virtual TwoFactorRow Get(Guid user)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                List<Dictionary<string, string>> rows = conn.QueryWithResults(
                    "SELECT HEX(secret_cipher) AS cipher, HEX(secret_nonce) AS nonce, key_id, created, confirmed, last_step, lock_level, locked_until, UNIX_TIMESTAMP() AS db_now FROM account_two_factor WHERE user_id = ?user",
                    new Dictionary<string, object> { ["?user"] = Text(user) });
                if (rows.Count == 0)
                    return null;

                Dictionary<string, string> r = rows[0];
                return new TwoFactorRow(user, Convert.FromHexString(r["cipher"]), Convert.FromHexString(r["nonce"]), r["key_id"], Number(r["created"]), Number(r["confirmed"]), Number(r["last_step"]),
                    (int)Number(r["lock_level"]), Number(r["locked_until"]), Number(r["db_now"]));
            }
        }

        /// <summary>
        /// Writes a begun (unconfirmed) row, replacing an earlier unconfirmed one. False, and nothing changed, when the account's second factor is on already: it is turned off first. Two copies beginning at once leave one row.
        /// </summary>
        public virtual bool Begin(Guid user, byte[] cipher, byte[] nonce, string keyId)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                conn.QueryNoResults("DELETE FROM account_two_factor WHERE user_id = ?user AND confirmed = 0", new Dictionary<string, object> { ["?user"] = Text(user) });
                int made = conn.QueryNoResults(
                    "INSERT IGNORE INTO account_two_factor (user_id, secret_cipher, secret_nonce, key_id, created, confirmed, last_step, lock_level, locked_until) VALUES (?user, UNHEX(?cipher), UNHEX(?nonce), ?key, UNIX_TIMESTAMP(), 0, 0, 0, 0)",
                    new Dictionary<string, object> { ["?user"] = Text(user), ["?cipher"] = Convert.ToHexString(cipher), ["?nonce"] = Convert.ToHexString(nonce), ["?key"] = keyId });
                return made > 0;
            }
        }

        /// <summary>
        /// Turns the pending row on and stores its recovery codes, in one transaction: only the row that was begun with this nonce, and only while it is unconfirmed (so a second confirmation, or one for a key that was replaced,
        /// is false and stores nothing). <paramref name="step"/> is the step of the code that confirmed: it is spent, so it cannot also log in.
        /// </summary>
        public virtual bool Confirm(Guid user, byte[] nonce, long step, IReadOnlyList<string> recoveryHashes, string keyId = "")
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            using (ITransaction transaction = conn.BeginTransaction())
            {
                int turned = conn.QueryNoResults(
                    "UPDATE account_two_factor SET confirmed = UNIX_TIMESTAMP(), last_step = ?step WHERE user_id = ?user AND confirmed = 0 AND secret_nonce = UNHEX(?nonce)",
                    new Dictionary<string, object> { ["?user"] = Text(user), ["?step"] = step, ["?nonce"] = Convert.ToHexString(nonce) });
                if (turned == 0)
                    return false;

                WriteCodes(conn, user, recoveryHashes, keyId);
                transaction.Commit();
                return true;
            }
        }

        /// <summary>Accepts a step of the clock once: true only for the caller that raised the account's last step to <paramref name="step"/> (the row is confirmed and its last step was lower). Many at once: one wins.</summary>
        public virtual bool AcceptStep(Guid user, long step)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryNoResults("UPDATE account_two_factor SET last_step = ?step WHERE user_id = ?user AND confirmed > 0 AND last_step < ?step",
                    new Dictionary<string, object> { ["?user"] = Text(user), ["?step"] = step }) > 0;
            }
        }

        /// <summary>Seals the row again under another key, only while it is still under <paramref name="fromKeyId"/>.</summary>
        public virtual bool Reseal(Guid user, string fromKeyId, byte[] cipher, byte[] nonce, string keyId)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryNoResults("UPDATE account_two_factor SET secret_cipher = UNHEX(?cipher), secret_nonce = UNHEX(?nonce), key_id = ?key WHERE user_id = ?user AND key_id = ?from",
                    new Dictionary<string, object> { ["?user"] = Text(user), ["?cipher"] = Convert.ToHexString(cipher), ["?nonce"] = Convert.ToHexString(nonce), ["?key"] = keyId, ["?from"] = fromKeyId }) > 0;
            }
        }

        /// <summary>
        /// Locks the account's second factor: until now plus <paramref name="baseSeconds"/> doubled for each lock the row has had, at most <paramref name="maxSeconds"/>, and raises the level. The level decays first: it falls
        /// one step for each whole <paramref name="decaySeconds"/> since the last lock ended (0: it does not decay), so a resident is not kept out for a day by one hour of guessing long ago, and an attack that goes on
        /// (the next lock comes as soon as the last ended) still climbs. One conditional statement (the row is not locked now), so tries that race raise the level once. Returns when the lock ends, or 0 when the row is
        /// locked already or does not exist.
        /// </summary>
        public virtual long Lock(Guid user, int baseSeconds, int maxSeconds, int decaySeconds = 0)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                // MySQL evaluates the assignments of one UPDATE from left to right, and a later one sees the columns an earlier one set. So the level is assigned first (its decay reads the old locked_until), and the time
                // second: it reads the new level, one more than the decayed one, hence the minus one. lock_level is unsigned: it is read as signed so that a decay past zero is a zero, not an error.
                int locked = conn.QueryNoResults(
                    "UPDATE account_two_factor SET lock_level = GREATEST(CAST(lock_level AS SIGNED) - IF(?decay > 0, (UNIX_TIMESTAMP() - locked_until) DIV ?decay, 0), 0) + 1, "
                    + "locked_until = UNIX_TIMESTAMP() + LEAST(?base * POW(2, LEAST(lock_level - 1, 16)), ?max) WHERE user_id = ?user AND locked_until <= UNIX_TIMESTAMP()",
                    new Dictionary<string, object> { ["?user"] = Text(user), ["?base"] = baseSeconds, ["?max"] = maxSeconds, ["?decay"] = decaySeconds });
                if (locked == 0)
                    return 0;

                List<Dictionary<string, string>> rows = conn.QueryWithResults("SELECT locked_until FROM account_two_factor WHERE user_id = ?user", new Dictionary<string, object> { ["?user"] = Text(user) });
                return rows.Count == 0 ? 0 : Number(rows[0]["locked_until"]);
            }
        }

        /// <summary>Ends the lock level after a right code: the row and its key stay.</summary>
        public virtual void ClearLock(Guid user)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                conn.QueryNoResults("UPDATE account_two_factor SET lock_level = 0, locked_until = 0 WHERE user_id = ?user AND lock_level > 0", new Dictionary<string, object> { ["?user"] = Text(user) });
            }
        }

        /// <summary>Removes the row, the recovery codes and the remembered computers of the account, in one transaction. True when the account had a row.</summary>
        public virtual bool Delete(Guid user)
        {
            Dictionary<string, object> parms = new Dictionary<string, object> { ["?user"] = Text(user) };
            using (ISimpleDB conn = m_connections.GetConnection())
            using (ITransaction transaction = conn.BeginTransaction())
            {
                int had = conn.QueryNoResults("DELETE FROM account_two_factor WHERE user_id = ?user", parms);
                conn.QueryNoResults("DELETE FROM account_recovery_codes WHERE user_id = ?user", parms);
                conn.QueryNoResults("DELETE FROM account_remembered_computers WHERE user_id = ?user", parms);
                transaction.Commit();
                return had > 0;
            }
        }

        // ---- recovery codes ----

        /// <summary>
        /// Replaces every recovery code of the account (the used ones too) with these hashes, in one transaction. <paramref name="keyId"/> is the id of the key file the hashes were made under (core upgrade 26): it lets the account
        /// page tell a code that no key can check any more from one that is only unused. Empty is unknown (a code made before the column).
        /// </summary>
        public virtual void ReplaceRecoveryCodes(Guid user, IReadOnlyList<string> hashes, string keyId = "")
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            using (ITransaction transaction = conn.BeginTransaction())
            {
                WriteCodes(conn, user, hashes, keyId);
                transaction.Commit();
            }
        }

        private static void WriteCodes(ISimpleDB conn, Guid user, IReadOnlyList<string> hashes, string keyId)
        {
            conn.QueryNoResults("DELETE FROM account_recovery_codes WHERE user_id = ?user", new Dictionary<string, object> { ["?user"] = Text(user) });
            foreach (string hash in hashes)
            {
                conn.QueryNoResults("INSERT INTO account_recovery_codes (user_id, code_hash, key_id, created, used) VALUES (?user, ?hash, ?key, UNIX_TIMESTAMP(), 0)",
                    new Dictionary<string, object> { ["?user"] = Text(user), ["?hash"] = hash, ["?key"] = keyId ?? "" });
            }
        }

        /// <summary>Uses a recovery code once: true only for the caller that marked an unused code of this account with one of the hashes as used. Many at once: one wins.</summary>
        public virtual bool UseRecoveryCode(Guid user, IReadOnlyList<string> hashes)
        {
            if (hashes == null || hashes.Count == 0)
                return false;

            Dictionary<string, object> parms = new Dictionary<string, object> { ["?user"] = Text(user) };
            List<string> names = new List<string>();
            for (int i = 0; i < hashes.Count; i++)
            {
                parms["?h" + i] = hashes[i];
                names.Add("?h" + i);
            }

            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryNoResults("UPDATE account_recovery_codes SET used = UNIX_TIMESTAMP() WHERE user_id = ?user AND used = 0 AND code_hash IN (" + String.Join(", ", names) + ")", parms) > 0;
            }
        }

        /// <summary>How many recovery codes the account has not used.</summary>
        public virtual int UnusedRecoveryCodes(Guid user)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                List<Dictionary<string, string>> rows = conn.QueryWithResults("SELECT COUNT(*) AS n FROM account_recovery_codes WHERE user_id = ?user AND used = 0", new Dictionary<string, object> { ["?user"] = Text(user) });
                return (int)Number(rows[0]["n"]);
            }
        }

        /// <summary>The account's unused recovery codes counted by the id of the key file they were made under (an empty id: made before the column, unknown).</summary>
        public virtual IReadOnlyDictionary<string, int> UnusedRecoveryCodesByKey(Guid user)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                List<Dictionary<string, string>> rows = conn.QueryWithResults("SELECT key_id, COUNT(*) AS n FROM account_recovery_codes WHERE user_id = ?user AND used = 0 GROUP BY key_id", new Dictionary<string, object> { ["?user"] = Text(user) });
                Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (Dictionary<string, string> row in rows)
                    counts[row["key_id"] ?? ""] = (int)Number(row["n"]);
                return counts;
            }
        }

        // ---- remembered computers ----

        /// <summary>
        /// Remembers a computer: the SHA-256 of its device value, the keyed hash of its machine value (empty: it binds nothing) and the viewer's name (cut to its column), for <paramref name="days"/> days. The account keeps at
        /// most <see cref="MaxComputers"/>: past that the oldest go, and the ones that lapsed are cleared. Returns the new row's id.
        /// </summary>
        public virtual Guid AddComputer(Guid user, string tokenHash, string machineHash, string viewer, int days)
        {
            Guid id = Guid.NewGuid();
            Dictionary<string, object> parms = new Dictionary<string, object>
            {
                ["?id"] = Text(id), ["?user"] = Text(user), ["?token"] = tokenHash, ["?machine"] = machineHash ?? String.Empty,
                ["?viewer"] = Halcyon.Framework.TextLimits.TruncateCodePoints(viewer ?? String.Empty, ViewerColumn), ["?seconds"] = days * 86400L, ["?keep"] = MaxComputers,
            };
            using (ISimpleDB conn = m_connections.GetConnection())
            using (ITransaction transaction = conn.BeginTransaction())
            {
                conn.QueryNoResults("DELETE FROM account_remembered_computers WHERE user_id = ?user AND expires <= UNIX_TIMESTAMP()", parms);
                conn.QueryNoResults(
                    "INSERT INTO account_remembered_computers (id, user_id, token_hash, machine_hash, viewer, created, expires, last_used) VALUES (?id, ?user, ?token, ?machine, ?viewer, UNIX_TIMESTAMP(), UNIX_TIMESTAMP() + ?seconds, UNIX_TIMESTAMP())",
                    parms);
                conn.QueryNoResults(
                    "DELETE FROM account_remembered_computers WHERE user_id = ?user AND id NOT IN (SELECT id FROM (SELECT id FROM account_remembered_computers WHERE user_id = ?user ORDER BY created DESC, last_used DESC, id LIMIT 10) AS newest)",
                    parms);
                transaction.Commit();
            }
            return id;
        }

        /// <summary>
        /// Whether the account remembers a computer with this device hash (the SHA-256 of the device value) that has not lapsed, and whose machine hash is empty (it bound nothing) or one of <paramref name="machineHashes"/> (the
        /// keyed hashes of the viewer's machine value under the current and the previous key; none when the viewer sent no machine value). A computer that passes has its last use written, in the same statement.
        /// </summary>
        public virtual bool UseComputer(Guid user, string tokenHash, IReadOnlyList<string> machineHashes)
        {
            Dictionary<string, object> parms = new Dictionary<string, object> { ["?user"] = Text(user), ["?token"] = tokenHash };
            // The hashes are hexadecimal text made by this process, never text a viewer sent, and each is a bound parameter all the same.
            List<string> names = new List<string>();
            for (int i = 0; i < machineHashes.Count; i++)
            {
                names.Add("?m" + i);
                parms["?m" + i] = machineHashes[i];
            }

            string machine = names.Count == 0 ? "machine_hash = ''" : "(machine_hash = '' OR machine_hash IN (" + string.Join(", ", names) + "))";
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryNoResults(
                    "UPDATE account_remembered_computers SET last_used = UNIX_TIMESTAMP() WHERE user_id = ?user AND token_hash = ?token AND expires > UNIX_TIMESTAMP() AND " + machine, parms) > 0;
            }
        }

        /// <summary>How many accounts have a confirmed second factor (a begun key is not one). The start-up check of a user server with the switch off reads this.</summary>
        public virtual long CountConfirmed()
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                List<Dictionary<string, string>> rows = conn.QueryWithResults("SELECT COUNT(*) AS n FROM account_two_factor WHERE confirmed <> 0", new Dictionary<string, object>());
                return Number(rows[0]["n"]);
            }
        }

        /// <summary>The accounts that have a confirmed second factor, in a fixed order: what the operator's reset of every second factor walks.</summary>
        public virtual IReadOnlyList<Guid> ConfirmedAccounts()
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                List<Dictionary<string, string>> rows = conn.QueryWithResults("SELECT user_id FROM account_two_factor WHERE confirmed <> 0 ORDER BY user_id", new Dictionary<string, object>());
                return rows.Select(r => Guid.Parse(r["user_id"])).ToArray();
            }
        }

        /// <summary>The computers the account remembers that have not lapsed, newest first.</summary>
        public virtual IReadOnlyList<RememberedComputer> Computers(Guid user)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                List<Dictionary<string, string>> rows = conn.QueryWithResults(
                    "SELECT id, viewer, created, expires, last_used FROM account_remembered_computers WHERE user_id = ?user AND expires > UNIX_TIMESTAMP() ORDER BY created DESC, id",
                    new Dictionary<string, object> { ["?user"] = Text(user) });
                return rows.Select(r => new RememberedComputer(Guid.Parse(r["id"]), r["viewer"], Number(r["created"]), Number(r["expires"]), Number(r["last_used"]))).ToArray();
            }
        }

        /// <summary>Forgets one computer of this account. False when the account has none with that id (another account's id is no computer of this one).</summary>
        public virtual bool ForgetComputer(Guid user, Guid id)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryNoResults("DELETE FROM account_remembered_computers WHERE user_id = ?user AND id = ?id", new Dictionary<string, object> { ["?user"] = Text(user), ["?id"] = Text(id) }) > 0;
            }
        }

        /// <summary>Forgets every computer of the account; returns how many.</summary>
        public virtual int ForgetComputers(Guid user)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryNoResults("DELETE FROM account_remembered_computers WHERE user_id = ?user", new Dictionary<string, object> { ["?user"] = Text(user) });
            }
        }
    }
}
