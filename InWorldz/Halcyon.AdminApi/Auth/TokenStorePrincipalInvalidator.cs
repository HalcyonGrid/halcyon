using System;
using Halcyon.AdminApi.Tokens;
using Halcyon.Security;
using LibreMetaverse;

namespace Halcyon.AdminApi.Auth
{
    /// <summary>
    /// The permission-change hook (brief 10 stage 3 item 4) on the token store: writes the user's not-valid-before marker, so
    /// every token they hold, and every service token they made, is refused from now on in every process sharing the store.
    /// </summary>
    public sealed class TokenStorePrincipalInvalidator : IPrincipalInvalidator
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private readonly ITokenStore m_store;

        public TokenStorePrincipalInvalidator(ITokenStore store)
        {
            m_store = store ?? throw new ArgumentNullException(nameof(store));
        }

        public void InvalidateUser(UUID userId, string reason)
        {
            try
            {
                DateTimeOffset marker = m_store.RevokeAllAsync(userId.Guid).GetAwaiter().GetResult();
                m_log.InfoFormat("[ADMIN API]: Revoked the tokens of {0} issued before {1:O}: {2}.", userId, marker, reason);
            }
            catch (TokenStoreUnavailableException)
            {
                // The change is made; its tokens keep their old permissions until they lapse. Said loudly, so it can be done by hand.
                m_log.ErrorFormat("[ADMIN API]: {0} of {1}, but the token store cannot be reached: revoke that user's tokens once it is back "
                    + "(POST /v1/tokens/revoke-all?user={1}).", reason, userId);
            }
        }
    }
}
