using System;
using System.Reflection;
using log4net;
using Halcyon.Framework;

namespace Halcyon.Region.Framework
{
    /// <summary>
    /// What a viewer-facing inventory handler does when the store does not complete a write (handoff brief 36; the policy is
    /// docs/inventory/write-failures.md). A failed write throws the plain <see cref="InventoryStorageException"/>; a refusal
    /// (a rule, an owner check, a missing row) is one of its three subclasses and is not handled here
    /// (<see cref="InventoryStorageException.IsRefusal"/>).
    /// </summary>
    public static class InventoryWriteGuard
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The one text the viewer is shown, here and nowhere else.</summary>
        public const string AlertText = "Your inventory could not be updated. Please try again later.";

        /// <summary>True for the plain exception a failed write throws, false for a refusal or anything else.</summary>
        public static bool IsFailure(Exception e)
        {
            return e is InventoryStorageException && !InventoryStorageException.IsRefusal(e);
        }

        /// <summary>
        /// Runs a write. A refusal propagates, as it always has. A failed write is logged once, with the ids in
        /// <paramref name="what"/> and never the exception, the viewer (when there is one) is told with
        /// <see cref="AlertText"/>, and false comes back.
        /// </summary>
        /// <param name="client">The viewer to tell; null when the write was not made for a viewer (nothing is sent).</param>
        /// <param name="what">A verb and the ids, such as "Moving folder {id}": no names, no text a resident wrote.</param>
        /// <param name="write">The write.</param>
        /// <returns>True when the write completed.</returns>
        public static bool Run(IClientAPI client, string what, Action write)
        {
            try
            {
                write();
                return true;
            }
            catch (InventoryStorageException e) when (IsFailure(e))
            {
                Failed(client, what);
                return false;
            }
        }

        /// <summary>
        /// A scope for one request that makes several writes (a viewer's message naming many items or folders): within it, a failed
        /// write for this client is logged each time but the alert is sent once, when the scope ends (review of brief 36, A8).
        /// Per thread; the handler's loop runs on one thread.
        /// </summary>
        public static IDisposable OneAlertPerRequest(IClientAPI client)
        {
            RequestScope scope = new RequestScope(client, t_scope);
            t_scope = scope;
            return scope;
        }

        [ThreadStatic]
        private static RequestScope t_scope;

        private sealed class RequestScope : IDisposable
        {
            private readonly IClientAPI m_client;
            private readonly RequestScope m_outer;
            private bool m_failed;

            public RequestScope(IClientAPI client, RequestScope outer)
            {
                m_client = client;
                m_outer = outer;
            }

            public bool Covers(IClientAPI client)
            {
                if (client == null)
                    return false;
                if (ReferenceEquals(client, m_client))
                {
                    m_failed = true;
                    return true;
                }
                return m_outer != null && m_outer.Covers(client);
            }

            public void Dispose()
            {
                t_scope = m_outer;
                if (m_failed && m_client != null)
                    m_client.SendAgentAlertMessage(AlertText, false);
            }
        }

        /// <summary>
        /// The log line and the alert of a failed write, for a caller that catches the exception itself (it must put the
        /// failure back in its own way, such as a take that leaves the object in the scene).
        /// </summary>
        /// <param name="alert">False for a caller that alerts once for a whole request (several objects, several items).</param>
        public static void Failed(IClientAPI client, string what, bool alert = true)
        {
            m_log.ErrorFormat("[AGENT INVENTORY]: {0} failed for {1}", what, client != null ? client.AgentId.ToString() : "no viewer");
            if (alert && client != null && !(t_scope != null && t_scope.Covers(client)))
                client.SendAgentAlertMessage(AlertText, false);
        }
    }
}
