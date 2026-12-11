using System;
using Halcyon.Data.MySQL;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>
    /// The start-up check of the switch (the owner's decision of 2026-12-11, ADR 0051 decision 12, brief 123 item C5 stage 2): a user server with <c>[TwoFactor] enabled</c> off over a core database in which any account has a
    /// <b>confirmed</b> second factor does not start. Ignoring those rows would let a password alone into the accounts that chose to need more. The sentence says how many accounts have one (never which) and the way out: switch it
    /// on again and reset those accounts (<c>halcyon-admin user reset-all-two-factor</c>), then switch it off. A begun (unconfirmed) key asks nothing at login and does not count. With the switch on nothing is read.
    /// A database that cannot be read stops the start as well: nothing can be said of the accounts, and the sentence says nothing of the failure (its message may quote a connection).
    /// </summary>
    public static class TwoFactorSwitch
    {
        /// <exception cref="InvalidOperationException">The switch is off and an account has a confirmed second factor, or the database cannot be read; the message names the setting and quotes no value.</exception>
        public static void RefuseStartIfInUse(bool enabled, AccountTwoFactorStore store)
        {
            if (enabled)
                return;

            long confirmed;
            try
            {
                confirmed = store.CountConfirmed();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                throw new InvalidOperationException("[TwoFactor] enabled is not true, and the core database could not be read to see whether any account has a second factor (" + e.GetType().Name
                    + "): the user server does not start while a password alone might be let into an account that needs more.");
            }

            if (confirmed == 0)
                return;

            throw new InvalidOperationException(confirmed + (confirmed == 1 ? " account has" : " accounts have") + " a second factor in use, and [TwoFactor] enabled is not true, so a password alone would log into "
                + (confirmed == 1 ? "it" : "them") + ": the user server does not start. Switch [TwoFactor] enabled on again and reset those accounts (halcyon-admin user reset-all-two-factor), then switch it off.");
        }
    }
}
