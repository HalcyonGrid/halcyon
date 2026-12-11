using System;
using LibreMetaverse;

namespace Halcyon.Security
{
    /// <summary>
    /// Ends a browser's sessions when what they stand on ends (ADR 0051 decision 10.5, brief 123 item C4 stage 1): the login session a browser was signed in from, or the account's access. The login service implements it; the code
    /// that ends an agent's session, resets a password or blocks or deletes an account (which does not reference the user server's modules) calls <see cref="WebSessionEnding"/>.
    /// </summary>
    public interface IWebSessionEnder
    {
        /// <summary>Ends the sessions the account's browsers hold from one login session. Must not throw.</summary>
        void EndLoginSession(UUID account, UUID loginSession);

        /// <summary>Ends every session of the account, and says how many ended. Must not throw.</summary>
        int EndAccount(UUID account);
    }

    /// <summary>
    /// The process's <see cref="IWebSessionEnder"/>: set by the user server when the browser session is on, null otherwise (the hooks then do nothing). Every call is safe: an ender that fails is logged by its class name only and
    /// the caller goes on, because a log-off or a password change must never fail for want of the shared store.
    /// </summary>
    public static class WebSessionEnding
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private static volatile IWebSessionEnder s_current;

        public static IWebSessionEnder Current
        {
            get { return s_current; }
            set { s_current = value; }
        }

        /// <summary>Ends the sessions made from one login session. True when there was an ender to ask.</summary>
        public static bool LoginSession(UUID account, UUID loginSession)
        {
            IWebSessionEnder current = s_current;
            if (current == null || account == UUID.Zero)
                return false;
            try
            {
                current.EndLoginSession(account, loginSession);
                return true;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[WEBSESSION]: The browser sessions of a login session could not be ended ({0}).", e.GetType().Name);
                return false;
            }
        }

        /// <summary>Ends every session of the account, and says how many ended (0 with no ender or when it failed). <paramref name="reason"/> is for the log: what changed, never a credential.</summary>
        public static int Account(UUID account, string reason)
        {
            IWebSessionEnder current = s_current;
            if (current == null || account == UUID.Zero)
                return 0;
            try
            {
                int ended = current.EndAccount(account);
                if (ended > 0 && m_log.IsDebugEnabled)
                    m_log.DebugFormat("[WEBSESSION]: {0} browser session(s) of {1} ended after {2}.", ended, account, reason);
                return ended;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[WEBSESSION]: The browser sessions of {0} could not be ended after {1} ({2}).", account, reason, e.GetType().Name);
                return 0;
            }
        }
    }
}
