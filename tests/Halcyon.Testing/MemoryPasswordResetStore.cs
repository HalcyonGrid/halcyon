using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data.MySQL;
using Halcyon.Security;

namespace Halcyon.Testing
{
    /// <summary>
    /// The table <c>password_reset_codes</c> in memory (ADR 0051 decisions 9 and 15): the same contract as <see cref="PasswordResetStore"/>, for the tests of the layers above it (the redeem call, the admin routes, the sweep).
    /// One row per account; issuing replaces; a code is claimed once, under one lock, as the SQL's conditional <c>DELETE</c> does. The issue rules of <see cref="MySQLAdminAccounts"/> are reproduced from <see cref="Holds"/> and
    /// <see cref="Gods"/>: an account that is not in <see cref="Holds"/> is not there, one holding a scope the caller lacks is an escalation, and a god account is refused. The store's own SQL is tested against MySQL
    /// (<c>PasswordResetStoreTests</c>).
    /// </summary>
    public sealed class MemoryPasswordResetStore : PasswordResetStore
    {
        private readonly Dictionary<Guid, ResetCodeRow> m_rows = new Dictionary<Guid, ResetCodeRow>();
        private readonly object m_lock = new object();

        /// <summary>The database's clock, in seconds since the epoch; a test moves it.</summary>
        public long Now { get; set; } = 1800000000;

        /// <summary>Makes every call fail, as a database that is away does.</summary>
        public Exception Fails { get; set; }

        /// <summary>The accounts that exist, and the scopes each holds.</summary>
        public Dictionary<Guid, string[]> Holds { get; } = new Dictionary<Guid, string[]>();

        /// <summary>The accounts with an in-world god level: no code is issued for them.</summary>
        public HashSet<Guid> Gods { get; } = new HashSet<Guid>();

        /// <summary>Every <see cref="Find"/> asked: a test of "refused before the code is compared" counts these.</summary>
        public int Reads { get; private set; }


        /// <summary>How many redeems were asked of the store (done or refused).</summary>
        public int Redeems { get; private set; }

        /// <summary>The password write of a redeem, as the user store takes it: the account, the Argon2id text and the placeholder; false when it was not stored. Null: nothing is written.</summary>
        public Func<Guid, string, string, bool> WritesPassword { get; set; }

        /// <summary>Whether the account is blocked, as the transaction reads it under lock. Null: no account is.</summary>
        public Func<Guid, bool> IsBlocked { get; set; }

        /// <summary>The deletion of the account's remembered computers, in the redeem's transaction. Null: none to delete.</summary>
        public Action<Guid> ForgetsComputers { get; set; }

        /// <summary>Runs inside a redeem, under the store's lock, before anything is read: a test makes the world change at that moment (an operator's block).</summary>
        public Action<Guid> BeforeRedeemReads { get; set; }

        public int Count
        {
            get { lock (m_lock) return m_rows.Count; }
        }

        /// <summary>The row as stored (the hash, never a code), or null.</summary>
        public ResetCodeRow Row(Guid user)
        {
            lock (m_lock)
                return m_rows.TryGetValue(user, out ResetCodeRow row) ? row : null;
        }

        /// <summary>Puts a row straight in (an old one, an expired one) as a test needs it.</summary>
        public void Put(Guid user, string codeHash, long created, long expires, Guid createdBy)
        {
            lock (m_lock)
                m_rows[user] = new ResetCodeRow(user, codeHash, created, expires, createdBy, Now);
        }

        public override ResetIssue Issue(Guid user, IReadOnlyList<string> held, string codeHash, int lifetimeSeconds, Guid createdBy)
        {
            lock (m_lock)
            {
                if (Fails != null)
                    throw Fails;
                if (!Holds.TryGetValue(user, out string[] scopes))
                    return new ResetIssue(AccountOutcome.NotFound, 0, Array.Empty<string>());

                IReadOnlyList<string> lacking = AdminScopes.EscalationByTakingOver(held, scopes);
                if (lacking.Count > 0)
                    return new ResetIssue(AccountOutcome.Escalation, 0, lacking);
                if (Gods.Contains(user))
                    return new ResetIssue(AccountOutcome.GodAccount, 0, Array.Empty<string>());

                long expires = Now + lifetimeSeconds;
                m_rows[user] = new ResetCodeRow(user, codeHash, Now, expires, createdBy, Now, held.ToArray());
                return new ResetIssue(AccountOutcome.Done, expires, Array.Empty<string>());
            }
        }

        public override AccountChange Cancel(Guid user, IReadOnlyList<string> held)
        {
            lock (m_lock)
            {
                if (Fails != null)
                    throw Fails;
                if (!Holds.TryGetValue(user, out string[] scopes))
                    return AccountChange.Of(AccountOutcome.NotFound);

                IReadOnlyList<string> lacking = AdminScopes.EscalationByTakingOver(held, scopes);
                if (lacking.Count > 0)
                    return new AccountChange(AccountOutcome.Escalation, false, null, lacking);

                bool removed = m_rows.Remove(user);
                return new AccountChange(AccountOutcome.Done, removed, null, Array.Empty<string>());
            }
        }

        public override ResetCodeRow Find(Guid user)
        {
            lock (m_lock)
            {
                Reads++;
                if (Fails != null)
                    throw Fails;
                return m_rows.TryGetValue(user, out ResetCodeRow row) ? row with { Now = Now } : null;
            }
        }

        /// <summary>
        /// The redeem as the database's transaction does it: the account (not blocked, no god level) and the code (the hash, not ended) are read, the issuer's take-over check is run again (a service token's
        /// issuer by the scopes it held when it made the code, an account's by what it holds now); an issuer who fails the check has the code deleted and the redeem refused; otherwise the computers are forgotten, the password
        /// is written and the code is deleted, all or none (a write that cannot be stored throws and the row stays).
        /// </summary>
        public override bool Redeem(Guid user, string codeHash, string passwordHash2, string placeholder)
        {
            lock (m_lock)
            {
                Redeems++;
                if (Fails != null)
                    throw Fails;
                BeforeRedeemReads?.Invoke(user);
                if (!Holds.TryGetValue(user, out string[] grants) || Gods.Contains(user) || (IsBlocked?.Invoke(user) ?? false))
                    return false;
                if (!m_rows.TryGetValue(user, out ResetCodeRow row) || row.CodeHash != codeHash || row.Expires <= Now)
                    return false;

                if (!IssuerMayStillTakeOver(row, grants))
                {
                    m_rows.Remove(user);
                    return false;
                }

                ForgetsComputers?.Invoke(user);
                if (WritesPassword != null && !WritesPassword(user, passwordHash2, placeholder))
                    throw new InvalidOperationException("the password could not be stored");
                m_rows.Remove(user);
                return true;
            }
        }

        private bool IssuerMayStillTakeOver(ResetCodeRow row, string[] targetGrants)
        {
            IReadOnlyList<string> held;
            if (row.CreatedBy == Guid.Empty)
            {
                held = row.IssuerScopes ?? Array.Empty<string>();
            }
            else
            {
                if (!Holds.TryGetValue(row.CreatedBy, out string[] issuerGrants) || !issuerGrants.Contains(AdminScopes.AuthLogin) || (IsBlocked?.Invoke(row.CreatedBy) ?? false))
                    return false;
                held = issuerGrants;
            }

            return held.Contains(AdminScopes.UsersWrite) && AdminScopes.EscalationByTakingOver(held, targetGrants).Count == 0;
        }

        /// <summary>For a test that wants to know whether a code is good, and uses it up if it is (the real store has no such step: <see cref="Redeem"/> is the one use of a code).</summary>
        public bool Claim(Guid user, string codeHash)
        {
            lock (m_lock)
            {
                if (Fails != null)
                    throw Fails;
                if (!m_rows.TryGetValue(user, out ResetCodeRow row) || row.CodeHash != codeHash || row.Expires <= Now)
                    return false;
                m_rows.Remove(user);
                return true;
            }
        }

        public override int Sweep(int limit)
        {
            lock (m_lock)
            {
                if (Fails != null)
                    throw Fails;
                List<Guid> lapsed = m_rows.Values.Where(r => r.Expires <= Now).Take(limit).Select(r => r.User).ToList();
                foreach (Guid user in lapsed)
                    m_rows.Remove(user);
                return lapsed.Count;
            }
        }
    }
}
