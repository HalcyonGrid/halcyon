using System;
using System.Collections.Generic;
using System.Reflection;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications.Services;
using Halcyon.Security;
using log4net;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>
    /// The operator's side of password reset codes: making one and cancelling one (<see cref="PasswordResetCodes"/>), and, when it came to something, <b>clearing the account's counter of wrong tries</b> (review M1 of item C3)
    /// so that a new code starts from a clean count and tries made before it are not held against it. A code that was refused (no such account, an escalation, a god account) stored nothing and clears nothing. A counter that
    /// cannot be cleared is logged by type and never fails the operator's call: the counter ends by itself within the hour, and it refuses no right code. Cancelling works whether or not a reset channel is configured (it only
    /// removes).
    /// </summary>
    public sealed class PasswordResetIssuer
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private readonly PasswordResetCodes m_codes;
        private readonly IThrottleCounters m_counters;

        public PasswordResetIssuer(PasswordResetCodes codes, IThrottleCounters counters)
        {
            m_codes = codes ?? throw new ArgumentNullException(nameof(codes));
            m_counters = counters ?? throw new ArgumentNullException(nameof(counters));
        }

        /// <summary>Makes the account's code for a caller holding <paramref name="held"/>; <paramref name="createdBy"/> is the operator's account, or all zeros for a service token.</summary>
        public IssuedResetCode Issue(Guid user, IReadOnlyList<string> held, Guid createdBy)
        {
            IssuedResetCode made = m_codes.Issue(user, held, createdBy);
            if (made.Outcome == AccountOutcome.Done)
                ClearTheCounter(user);
            return made;
        }

        /// <summary>Removes the account's code; <see cref="AccountChange.Changed"/> says whether there was one.</summary>
        public AccountChange Cancel(Guid user, IReadOnlyList<string> held)
        {
            AccountChange change = m_codes.Cancel(user, held);
            if (change.Outcome == AccountOutcome.Done)
                ClearTheCounter(user);
            return change;
        }

        private void ClearTheCounter(Guid user)
        {
            try
            {
                m_counters.ResetAsync(PasswordResetService.AccountKeyOf(user)).GetAwaiter().GetResult();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[PASSWORD-RESET]: The count of wrong tries at account {0} could not be cleared ({1}); it ends within the hour and refuses no right code.", user, e.GetType().Name);
            }
        }
    }
}
