using System;
using System.Collections.Generic;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Halcyon.SharedStore;
using log4net;
using OpenSim.Framework.Servers;

namespace OpenSim.Grid.UserServer.Modules
{
    /// <summary>
    /// Where the messaging servers that registered with the user server are kept (handoff brief 35 stage 3, ADR 0032 point 2, ADR 0034). Two implementations: this
    /// process's memory (one copy of the user server, no shared store) and the grid's shared store (any number of copies). The methods are synchronous because every
    /// caller is a thread of the user server, not a request on a synchronization context.
    /// </summary>
    public interface IMessageServerStore
    {
        /// <summary>Writes or renews one server for <paramref name="lease"/>.</summary>
        /// <exception cref="SharedStoreUnavailableException">The store cannot be reached.</exception>
        void Put(MessageServerInfo server, TimeSpan lease);

        /// <summary>Forgets one server (no error when it is not there).</summary>
        /// <exception cref="SharedStoreUnavailableException">The store cannot be reached.</exception>
        void Remove(string uri);

        /// <summary>Every server whose lease has not ended, at most <see cref="MessageServerRules.MaxServers"/>.</summary>
        /// <exception cref="SharedStoreUnavailableException">The store cannot be reached.</exception>
        IReadOnlyList<MessageServerInfo> ListLive();
    }

    /// <summary>What a registration may hold and how it is named, in one place for both stores.</summary>
    public static class MessageServerRules
    {
        /// <summary>The most servers a list holds. A grid has a handful; a trusted peer cannot make a notice loop longer than this.</summary>
        public const int MaxServers = 64;

        /// <summary>The longest address and the longest key.</summary>
        public const int MaxLength = 256;

        /// <summary>Why a registration is refused, in words that quote nothing of it, or null when it is acceptable.</summary>
        public static string Check(MessageServerInfo server)
        {
            if (server == null)
                return "it carries no server";
            string problem = CheckUri(server.URI);
            if (problem != null)
                return problem;
            // An empty key is what a messaging server with no user_recv_key sends (an empty XML-RPC string arrives as null): a registration nobody could authenticate.
            if (String.IsNullOrEmpty(server.sendkey) || String.IsNullOrEmpty(server.recvkey))
                return "it has no send key or no receive key";
            if (server.sendkey.Length > MaxLength || server.recvkey.Length > MaxLength)
                return "a key is longer than " + MaxLength + " characters";
            if (Encoding.UTF8.GetByteCount(Serialize(server)) > SharedKeys.MessageServerMaxValueBytes)
                return "the registration is too large to store";
            return null;
        }

        /// <summary>Why an address is refused (a messaging server is called at it), or null.</summary>
        public static string CheckUri(string uri)
        {
            if (String.IsNullOrEmpty(uri))
                return "it has no address";
            if (uri.Length > MaxLength)
                return "the address is longer than " + MaxLength + " characters";
            foreach (char c in uri)
            {
                if (Char.IsControl(c) || Char.IsWhiteSpace(c))
                    return "the address has a space or a control character";
            }
            if (!Uri.TryCreate(uri, UriKind.Absolute, out Uri parsed) || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)
                || String.IsNullOrEmpty(parsed.Host) || !String.IsNullOrEmpty(parsed.UserInfo))
                return "the address is not a plain http or https address";

            // A messaging server is registered by where it is, not by a query or a fragment, and a colon in a path is what older URL builders read as a port.
            if (uri.IndexOf('?') >= 0 || uri.IndexOf('#') >= 0 || parsed.AbsolutePath.IndexOf(':') >= 0)
                return "the address has a query, a fragment or a colon in its path";

            // What is called must itself be a valid address with the scheme that was registered.
            if (!Uri.TryCreate(CallUri(uri, "login_to_simulator"), UriKind.Absolute, out Uri call) || call.Scheme != parsed.Scheme || call.Host != parsed.Host)
                return "the address cannot be called";
            return null;
        }

        private static readonly System.Text.Json.JsonSerializerOptions s_json = new System.Text.Json.JsonSerializerOptions
        {
            // Quotes and accents are written as themselves or one escape, not as six-character \u sequences, so the stored size is what the limit says it is.
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        /// <summary>What the shared store holds for a registration: its address and its two keys as JSON.</summary>
        public static string Serialize(MessageServerInfo server)
        {
            return System.Text.Json.JsonSerializer.Serialize(new { uri = server.URI, sendkey = server.sendkey, recvkey = server.recvkey }, s_json);
        }

        /// <summary>
        /// The address a call to a registered messaging server goes to: the address it registered, with the scheme and the host name it registered (an https server is called over
        /// https, and a certificate is for a name), and the XML-RPC path. Not <c>Util.XmlRpcRequestURI</c>, which rewrites a host to an address, drops the scheme to http and
        /// takes the third colon-separated piece of the text for the port.
        /// </summary>
        public static string CallUri(string uri, string methodName)
        {
            return uri.TrimEnd('/') + OpenSim.Framework.Util.XmlRpcRequestPrefix(methodName);
        }

        /// <summary>The first 32 hex digits of the SHA-256 of the address: what the key is named by, so an address is never in a key.</summary>
        public static string IdOf(string uri)
        {
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uri))).ToLowerInvariant().Substring(0, 32);
        }
    }

    /// <summary>The settings' defaults and limits (<c>[UserServer] message_server_lease_seconds</c> and <c>message_server_cache_seconds</c>).</summary>
    public static class MessageServerDefaults
    {
        /// <summary>Three of the messaging server's 60-second renewals.</summary>
        public const int LeaseSeconds = 180;
        public const int MinLeaseSeconds = 5;
        public const int MaxLeaseSeconds = 3600;

        /// <summary>The longest a registered or deregistered server goes unnoticed by another copy.</summary>
        public const int CacheSeconds = 5;
        public const int MaxCacheSeconds = 60;
    }

    public enum RegistryOutcome
    {
        /// <summary>Written (or, for a deregistration, forgotten or never there).</summary>
        Done,

        /// <summary>Refused: the registration is not acceptable. Nothing was written.</summary>
        Invalid,

        /// <summary>The shared store could not be reached. Nothing was written, and nothing is kept in this process instead.</summary>
        Unavailable,
    }

    /// <summary>
    /// The list of messaging servers a copy of the user server sends its notices to (login, logoff, region down). The truth is the <see cref="IMessageServerStore"/>; this
    /// class adds what ADR 0032 point 4 asks of a cache and what ADR 0034 point 7 asks of a consumer:
    /// <list type="bullet">
    /// <item><b>A lease.</b> A server that does not register again within <c>lease</c> (180 seconds by default; the messaging server registers every 60) is forgotten.</item>
    /// <item><b>A cache of the list for <c>cacheFor</c></b> (5 seconds by default), on this process's monotonic clock, so a server registered or deregistered through any copy is
    /// known to every copy within that time. The copy that took a write forgets its own cache at once, and a read that began before a write finished does not install its answer.</item>
    /// <item><b>The store being away.</b> A read that fails uses the last list for as long as the lease (a server it knows of could still be registered, and is still called), then none:
    /// notices are not sent, which for presence is best effort. A registration or deregistration that fails is refused as <see cref="RegistryOutcome.Unavailable"/>: nothing is kept in
    /// this copy's memory instead, which is the defect ADR 0034 point 8 names. The store is asked again after a short gap, not at every notice. One warning for the outage
    /// and one line when it ends; none of them names an address or a key.</item>
    /// <item><b>A store that comes back empty is the truth</b>: the list is empty until the messaging servers register again (within a minute).</item>
    /// </list>
    /// Nothing here throws for a store's failure.
    /// </summary>
    public sealed class MessageServerRegistry
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>After a read failed, the store is not asked again for this long (the last list is used meanwhile).</summary>
        private static readonly TimeSpan RetryGap = TimeSpan.FromSeconds(2);

        private readonly IMessageServerStore m_store;
        private readonly TimeSpan m_lease;
        private readonly TimeSpan m_cacheFor;
        private readonly TimeProvider m_time;

        private readonly object m_lock = new object();
        private IReadOnlyList<MessageServerInfo> m_list = Array.Empty<MessageServerInfo>();
        private bool m_haveList;
        private bool m_cacheFresh;
        private long m_listAt;
        private long m_lastGoodAt;
        private long m_nextAttemptAt;
        private int m_generation;
        private bool m_inOutage;
        private bool m_dropped;

        /// <param name="lease">How long a registration lives without renewal (at most 400 days: the store's limit).</param>
        /// <param name="cacheFor">How long a list read from the store is used before it is read again; zero reads it every time.</param>
        public MessageServerRegistry(IMessageServerStore store, TimeSpan lease, TimeSpan cacheFor, TimeProvider time = null)
        {
            m_store = store ?? throw new ArgumentNullException(nameof(store));
            if (lease <= TimeSpan.Zero || lease > SharedKeys.MaxTtl)
                throw new ArgumentOutOfRangeException(nameof(lease), "A lease is more than zero and at most 400 days.");
            if (cacheFor < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(cacheFor));
            m_lease = lease;
            m_cacheFor = cacheFor;
            m_time = time ?? TimeProvider.System;
        }

        /// <summary>Records one registration (or its renewal).</summary>
        public RegistryOutcome Register(MessageServerInfo server)
        {
            string problem = MessageServerRules.Check(server);
            if (problem != null)
            {
                m_log.WarnFormat("[MSGCONNECTOR]: A message server registration was refused: {0}.", problem);
                return RegistryOutcome.Invalid;
            }

            try
            {
                m_store.Put(server, m_lease);
            }
            catch (SharedStoreUnavailableException)
            {
                NoteFailure();
                return RegistryOutcome.Unavailable;
            }
            catch (ArgumentException)
            {
                // A store's own limits (a value too large for it): the registration is not acceptable, and nothing may escape to the handler.
                m_log.Warn("[MSGCONNECTOR]: A message server registration was refused: the store would not take it.");
                return RegistryOutcome.Invalid;
            }
            finally
            {
                // After the write has finished either way, so a read that was already under way cannot put its older answer in the cache.
                Invalidate();
            }

            NoteSuccess();
            return RegistryOutcome.Done;
        }

        /// <summary>Forgets one server at once (it is leaving); a server the store never had is Done.</summary>
        public RegistryOutcome Deregister(string uri)
        {
            string problem = MessageServerRules.CheckUri(uri);
            if (problem != null)
            {
                // Nothing with such an address was ever registered, so there is nothing to forget.
                m_log.WarnFormat("[MSGCONNECTOR]: A message server deregistration was refused: {0}.", problem);
                return RegistryOutcome.Invalid;
            }

            try
            {
                m_store.Remove(uri);
            }
            catch (SharedStoreUnavailableException)
            {
                // The lease ends it.
                NoteFailure();
                return RegistryOutcome.Unavailable;
            }
            finally
            {
                Invalidate();
            }

            NoteSuccess();
            return RegistryOutcome.Done;
        }

        /// <summary>The servers to send a notice to now. A list already handed out is never changed.</summary>
        public IReadOnlyList<MessageServerInfo> Current()
        {
            int generation;
            long now = m_time.GetTimestamp();
            lock (m_lock)
            {
                if (m_haveList && m_cacheFresh && m_time.GetElapsedTime(m_listAt, now) < m_cacheFor)
                    return m_list;
                if (m_inOutage && now < m_nextAttemptAt)
                    return StaleLocked(now);
                generation = m_generation;
            }

            IReadOnlyList<MessageServerInfo> read;
            try
            {
                read = m_store.ListLive();
            }
            catch (SharedStoreUnavailableException)
            {
                lock (m_lock)
                {
                    // From the end of the failure, not from before the call: a store that takes seconds to fail would otherwise be asked again at once by the next notice.
                    long failedAt = m_time.GetTimestamp();
                    m_nextAttemptAt = failedAt + (long)(RetryGap.TotalSeconds * m_time.TimestampFrequency);
                    NoteFailureLocked();
                    return StaleLocked(failedAt);
                }
            }

            lock (m_lock)
            {
                if (generation == m_generation)
                {
                    m_list = read;
                    m_haveList = true;
                    m_cacheFresh = true;
                    m_listAt = now;
                }
                m_lastGoodAt = now;
                m_dropped = false;
                NoteSuccessLocked();
                return read;
            }
        }

        private IReadOnlyList<MessageServerInfo> StaleLocked(long now)
        {
            if (m_haveList && m_time.GetElapsedTime(m_lastGoodAt, now) < m_lease)
                return m_list;

            if (!m_dropped && m_haveList)
            {
                m_dropped = true;
                m_log.InfoFormat("[MSGCONNECTOR]: The last list of message servers is more than {0} seconds old and is no longer used: no notices are sent until the shared store is back.", (int)m_lease.TotalSeconds);
            }
            return Array.Empty<MessageServerInfo>();
        }

        private void Invalidate()
        {
            lock (m_lock)
            {
                m_generation++;
                m_cacheFresh = false;
            }
        }

        private void NoteFailure()
        {
            lock (m_lock)
                NoteFailureLocked();
        }

        private void NoteSuccess()
        {
            lock (m_lock)
                NoteSuccessLocked();
        }

        private void NoteFailureLocked()
        {
            if (m_inOutage)
                return;
            m_inOutage = true;
            m_log.WarnFormat("[MSGCONNECTOR]: The shared store cannot be reached, so the registry of message servers cannot be read or written. This copy uses the last list it read for up to {0} seconds and then sends no notices; "
                + "a message server's registration is refused until the store is back (it registers again every minute). This is the only warning for this outage.", (int)m_lease.TotalSeconds);
        }

        private void NoteSuccessLocked()
        {
            if (!m_inOutage)
                return;
            m_inOutage = false;
            m_log.Info("[MSGCONNECTOR]: The registry of message servers can be reached again.");
        }
    }
}
