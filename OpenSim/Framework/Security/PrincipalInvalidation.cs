using System;
using LibreMetaverse;

namespace Halcyon.Security
{
    /// <summary>
    /// Revokes every admin API token of a user whose access changed (ADR 0019 point 3, ADR 0036 point 5): a scope removed
    /// (a god-level change is not one: god level plays no part in the admin API), an estate-role change, a password reset. The admin API's
    /// token store implements it by writing the user's not-valid-before marker, so the next login reads the new access. It lives here, not in the admin API, because the code that
    /// changes permissions (the user server, the region) does not reference the API.
    /// </summary>
    public interface IPrincipalInvalidator
    {
        /// <summary>Revokes the user's tokens issued until now. Must not throw.</summary>
        /// <param name="reason">For the log: what changed. Never a credential.</param>
        void InvalidateUser(UUID userId, string reason);
    }

    /// <summary>
    /// The process's <see cref="IPrincipalInvalidator"/>: set by a host whose admin API has a token store, null otherwise. Call
    /// <see cref="User"/> <b>after</b> the change is stored, so that a login that reads the account after the marker sees it.
    /// </summary>
    public static class PrincipalInvalidation
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private static volatile IPrincipalInvalidator s_current;

        public static IPrincipalInvalidator Current
        {
            get { return s_current; }
            set { s_current = value; }
        }

        /// <summary>Revokes the user's admin API tokens if this process has a token store; otherwise only logs, at debug level.</summary>
        public static void User(UUID userId, string reason)
        {
            if (userId == UUID.Zero)
                return;

            IPrincipalInvalidator current = s_current;
            if (current == null)
            {
                if (m_log.IsDebugEnabled)
                    m_log.DebugFormat("[ADMIN API]: {0} of {1}: no token store in this process, so no admin API token is revoked here.", reason, userId);
                return;
            }

            try
            {
                current.InvalidateUser(userId, reason);
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[ADMIN API]: Could not revoke the admin API tokens of {0} after {1} ({2}).", userId, reason, e.GetType().Name);
            }
        }
    }
}
