using System;
using System.Reflection;
using System.Threading;
using Halcyon.Data.MySQL;
using log4net;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>
    /// The hourly sweep of the invitation codes (ADR 0051 decision 16, handoff brief 123 item C1 stage 3): deletes the codes that ended more than <see cref="SignUpSettings.InviteHistoryDays"/> days ago with their records
    /// of uses, so that the two tables do not grow for ever. <b>Every copy of the user server runs it</b>: the deletes lock the rows they take, so two copies sweeping together delete each row once and neither waits long;
    /// there is no leader to elect and none to lose. A code that can still be used is never swept, however old. The log has the counts and nothing else.
    /// </summary>
    public sealed class InviteSweeper : IDisposable
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The most one pass deletes in one go; a backlog is cleared over the next passes.</summary>
        public const int PassLimit = 5000;

        public static readonly TimeSpan Every = TimeSpan.FromHours(1);

        private readonly SignUpInviteStore m_invites;
        private readonly SignUpApplicationStore m_applications;
        private readonly PasswordResetStore m_passwordResets;
        private readonly int m_historyDays;
        private Timer m_timer;

        public InviteSweeper(SignUpInviteStore invites, int historyDays, SignUpApplicationStore applications = null, PasswordResetStore passwordResets = null)
        {
            m_invites = invites ?? throw new ArgumentNullException(nameof(invites));
            m_historyDays = historyDays;
            m_applications = applications;
            m_passwordResets = passwordResets;
        }

        /// <summary>Starts the hourly pass; the first is a few minutes after the start, at a time that differs between copies so that they do not all begin together.</summary>
        public void Start()
        {
            TimeSpan first = TimeSpan.FromSeconds(120 + Random.Shared.Next(0, 300));
            m_timer = new Timer(_ => RunOnce(), null, first, Every);
        }

        /// <summary>
        /// One pass over the codes, then over the applications that lapsed and the password reset codes that ended (a read ignores an ended code before this runs) (a rejected one lapses seven days after its rejection, ADR 0051 decision 16; a read ignores a lapsed row before this runs, so the sweep is tidiness).
        /// Never throws: a database that is away is a warning, and the next hour's pass tries again.
        /// </summary>
        public void RunOnce()
        {
            SweepCodes();
            SweepApplications();
            SweepPasswordResetCodes();
        }

        private void SweepPasswordResetCodes()
        {
            if (m_passwordResets == null)
                return;

            try
            {
                int swept = m_passwordResets.Sweep(PassLimit);
                if (swept > 0)
                    m_log.InfoFormat("[PASSWORD-RESET]: Swept {0} password reset code(s) that ended.", swept);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[PASSWORD-RESET]: The sweep of ended password reset codes failed ({0}); it tries again in an hour.", e.GetType().Name);
            }
        }

        private void SweepApplications()
        {
            if (m_applications == null)
                return;

            try
            {
                int swept = m_applications.Sweep(PassLimit);
                if (swept > 0)
                    m_log.InfoFormat("[SIGN-UP]: Swept {0} application(s) that lapsed.", swept);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[SIGN-UP]: The sweep of lapsed applications failed ({0}); it tries again in an hour.", e.GetType().Name);
            }
        }

        private void SweepCodes()
        {
            try
            {
                InviteClearCount swept = m_invites.Sweep(m_historyDays, PassLimit);
                if (swept.Codes > 0)
                    m_log.InfoFormat("[SIGN-UP]: Swept {0} invitation code(s) that ended over {1} days ago, with {2} record(s) of uses.", swept.Codes, m_historyDays, swept.Uses);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[SIGN-UP]: The sweep of old invitation codes failed ({0}); it tries again in an hour.", e.GetType().Name);
            }
        }

        public void Dispose()
        {
            m_timer?.Dispose();
        }
    }
}
