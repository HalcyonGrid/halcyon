using System;
using Halcyon.Data.MySQL;

namespace Halcyon.Framework.Communications.Services
{
    /// <summary>What a user server whose <c>[TwoFactor] enabled</c> is off may do with one account's login.</summary>
    public enum SwitchOffVerdict
    {
        /// <summary>The account has no confirmed second factor: the login goes on as it does with the feature unused.</summary>
        Clear,

        /// <summary>The account has a confirmed second factor and this copy does not run the check: a password alone must not let it in.</summary>
        InUse,

        /// <summary>The state could not be read: refused, never taken for "none".</summary>
        Unreadable,
    }

    /// <summary>
    /// What a user server with <c>[TwoFactor] enabled</c> off keeps doing at run time (M1 of the C5 security review, ADR 0051 decision 12): the start-up check refuses to start over confirmed rows, but a copy that started before
    /// another copy (the switch on) confirmed a row, or a copy beside one that did, would let a password alone into the accounts that chose to need more. So the copy counts the confirmed rows at most once a minute (one cheap
    /// <c>SELECT COUNT(*)</c>, cached, so a grid that never used the feature pays that and nothing per login) and, <b>only while the count is above zero or could not be read</b>, reads the logging-in account's own row. A confirmed
    /// row, or a row that cannot be read, is a refusal (<see cref="SwitchOffVerdict"/>): the viewer's login answers <c>mfa_unavailable</c> and the admin API login <c>503</c>. A line at error level, once a minute, tells the operator
    /// while the count is above zero or unreadable. Never which account, never a connection. The exposure after a row is confirmed elsewhere is the cache's minute.
    /// </summary>
    public sealed class TwoFactorSwitchWatch
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>How long a count of confirmed rows is believed.</summary>
        public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(60);

        private const long Unknown = -1;

        private readonly AccountTwoFactorStore m_store;
        private readonly TimeProvider m_clock;
        private readonly TimeSpan m_interval;
        private readonly object m_lock = new object();
        private bool m_read;
        private DateTimeOffset m_readAt;
        private long m_count;

        /// <param name="store">The second factor's tables.</param>
        /// <param name="clock">The clock the interval is measured on; null: the system's.</param>
        /// <param name="interval">How long a count is believed; null: <see cref="DefaultInterval"/>.</param>
        public TwoFactorSwitchWatch(AccountTwoFactorStore store, TimeProvider clock = null, TimeSpan? interval = null)
        {
            m_store = store ?? throw new ArgumentNullException(nameof(store));
            m_clock = clock ?? TimeProvider.System;
            m_interval = interval ?? DefaultInterval;
        }

        /// <summary>What may be done with this account's login. Never throws: a state that cannot be read is <see cref="SwitchOffVerdict.Unreadable"/>.</summary>
        public SwitchOffVerdict Check(Guid user)
        {
            if (Count() == 0)
                return SwitchOffVerdict.Clear;

            try
            {
                TwoFactorRow row = m_store.Get(user);
                return row != null && row.Confirmed != 0 ? SwitchOffVerdict.InUse : SwitchOffVerdict.Clear;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // The type only: a message may quote a connection.
                m_log.ErrorFormat("[LOGIN]: An account's second factor could not be read on a copy where [TwoFactor] enabled is not true ({0}): its login is refused.", e.GetType().Name);
                return SwitchOffVerdict.Unreadable;
            }
        }

        // The cached count of confirmed rows: read again once the interval has passed (or the clock went back), by whichever login finds it stale.
        private long Count()
        {
            lock (m_lock)
            {
                TimeSpan age = m_clock.GetUtcNow() - m_readAt;
                if (m_read && age >= TimeSpan.Zero && age < m_interval)
                    return m_count;

                m_read = true;
                m_readAt = m_clock.GetUtcNow();
                try
                {
                    m_count = m_store.CountConfirmed();
                    if (m_count > 0)
                    {
                        m_log.ErrorFormat("[LOGIN]: [TwoFactor] enabled is not true on this copy of the user server, and {0} {1} a second factor in use (another copy has the switch on): "
                            + "logins of {2} are refused with mfa_unavailable until the switch is on here too, or those accounts are reset (halcyon-admin user reset-all-two-factor). Checked again within a minute.",
                            m_count, m_count == 1 ? "account has" : "accounts have", m_count == 1 ? "that account" : "those accounts");
                    }
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    m_count = Unknown;
                    m_log.ErrorFormat("[LOGIN]: [TwoFactor] enabled is not true on this copy of the user server, and the core database could not be read to see whether any account has a second factor ({0}): "
                        + "each login reads its account's own row, and one that cannot be read is refused. Checked again within a minute.", e.GetType().Name);
                }

                return m_count;
            }
        }
    }
}
