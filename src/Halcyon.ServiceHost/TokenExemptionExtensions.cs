using Microsoft.AspNetCore.Http;

namespace Halcyon.ServiceHost
{
    /// <summary>What a self-authenticated route tells the host about the request it has just checked (<see cref="TokenExemptionMode.SelfAuthenticated"/>).</summary>
    public static class TokenExemptionExtensions
    {
        /// <summary>
        /// The route has checked this request's credential and it was good: the connection it came on is now one of a caller, not a stranger's socket, and is never the
        /// one closed to make room when the connection cap is reached (<c>ConnectionLimiter</c>), as a connection that has shown the token is not. Call it <b>only after</b>
        /// the credential has been compared and has matched: until then the connection is a stranger's, and a route that called it early would hand every anonymous
        /// socket the protection. It does nothing for a <see cref="TokenExemptionMode.Public"/> route (there is nothing to prove), a request the guard did not exempt, or a
        /// service with no connection cap.
        /// </summary>
        public static void MarkConnectionAuthenticated(this HttpContext context)
        {
            context.Features.Get<ConnectionProof>()?.Apply();
        }
    }

    /// <summary>Set on the request of a self-authenticated route by the token guard: how to tell the connection limiter that this connection has proved itself.</summary>
    internal sealed class ConnectionProof
    {
        private readonly ConnectionLimiter m_limiter;
        private readonly string m_connectionId;
        private readonly System.Action<HttpContext> m_refused;

        /// <param name="refused">The host's refusal counter (one warning a minute, the route template, never the path), told when the route refuses with <see cref="ServiceResponses.WriteUnauthorizedAsync"/>.</param>
        public ConnectionProof(ConnectionLimiter limiter, string connectionId, System.Action<HttpContext> refused)
        {
            m_limiter = limiter;
            m_connectionId = connectionId;
            m_refused = refused;
        }

        public void Refused(HttpContext context)
        {
            m_refused?.Invoke(context);
        }

        public void Apply()
        {
            m_limiter?.Prove(m_connectionId);
        }
    }
}
