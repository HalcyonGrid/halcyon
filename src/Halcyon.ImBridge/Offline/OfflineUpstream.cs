using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using log4net;

namespace Halcyon.ImBridge.Offline
{
    /// <summary>An upstream's answer, relayed as it came.</summary>
    internal sealed record UpstreamReply(int Status, byte[] Body, string ContentType);

    /// <summary>
    /// Where the region's offline messages go when the bridge does not consume them (ADR messaging/0001 point 3 and amendment 5): <c>none</c> (nowhere: the bridge answers for
    /// itself) or <c>legacy</c> (a store that speaks the legacy offline protocol, the website toolkit's page or an operator's own: <c>SaveMessage</c> and <c>RetrieveMessages</c> are POSTed
    /// <b>unchanged</b>, the same bytes and <c>text/xml</c>, and the store's answer is the answer). Halcyon's built-in offline message service is not an upstream: the two are exclusive on a
    /// grid. The bridge never stores a message body: with no upstream a message that is not for a phone is not stored at all. A <c>legacy</c> call that fails (a timeout of 15 seconds like
    /// the region's own, a refused connection, an answer over 4 MiB) is null, and the caller answers as if there were no upstream for that one request.
    /// <para>
    /// <see cref="StoreAsync"/> is for the bridge's own messages (a phone's message to an avatar who is not online): the same upstream the regions' messages go to, so the avatar has it at
    /// the next login. There is no store of the bridge's own (ADR messaging/0001 point 10).
    /// </para>
    /// </summary>
    internal sealed class OfflineUpstream : IDisposable
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(OfflineUpstream));
        private const int MaxReplyBytes = 4 * 1024 * 1024;

        private readonly HttpClient m_http;
        private readonly string m_base;

        public OfflineUpstream(ImBridgeSettings settings)
        {
            Relays = String.Equals(settings.OfflineUpstream, "legacy", StringComparison.Ordinal);
            m_base = Relays ? settings.OfflineUpstreamUrl.TrimEnd('/') : String.Empty;
            m_http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = MaxReplyBytes };
        }

        /// <summary>Whether the upstream is a store that speaks the legacy XML protocol (<c>legacy</c>): its calls are relayed unchanged.</summary>
        public bool Relays { get; }

        /// <summary>Whether the bridge can store a message upstream at all (<c>legacy</c>).</summary>
        public bool CanStore { get { return Relays; } }

        public Task<UpstreamReply> SaveAsync(byte[] body, CancellationToken cancellationToken)
        {
            return PostAsync("/SaveMessage/", body, cancellationToken);
        }

        public Task<UpstreamReply> RetrieveAsync(byte[] body, CancellationToken cancellationToken)
        {
            return PostAsync("/RetrieveMessages/", body, cancellationToken);
        }

        /// <summary>
        /// Stores a message the bridge made (a phone's message to an offline avatar). A <c>SaveMessage</c> to the store in the region's XML, with
        /// every ampersand written as an entity (the region's own compat rule for the page, see <see cref="GridImXml.SaveBody"/>); the page's <c>true</c> is stored and its <c>false</c>
        /// refused. Never retried: a store has no key. With no upstream it is <see cref="StoreOutcome.Unavailable"/>.
        /// </summary>
        public async Task<StoreOutcome> StoreAsync(OfflineIm im, CancellationToken cancellationToken)
        {
            if (!Relays)
                return StoreOutcome.Unavailable;

            UpstreamReply reply = await SaveAsync(GridImXml.SaveBody(im, true), cancellationToken).ConfigureAwait(false);
            if (reply == null || reply.Status < 200 || reply.Status > 299 || !GridImXml.TryReadBooleanReply(reply.Body, out bool stored))
                return StoreOutcome.Unavailable;
            return stored ? StoreOutcome.Stored : StoreOutcome.Refused;
        }

        private async Task<UpstreamReply> PostAsync(string path, byte[] body, CancellationToken cancellationToken)
        {
            if (!Relays)
                return null;

            try
            {
                using (ByteArrayContent content = new ByteArrayContent(body))
                {
                    content.Headers.ContentType = new MediaTypeHeaderValue("text/xml");
                    using (HttpResponseMessage response = await m_http.PostAsync(m_base + path, content, cancellationToken).ConfigureAwait(false))
                    {
                        byte[] reply = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
                        return new UpstreamReply((int)response.StatusCode, reply, response.Content.Headers.ContentType?.ToString() ?? "text/xml");
                    }
                }
            }
            catch (Exception e) when (e is HttpRequestException || e is IOException || e is TaskCanceledException || e is InvalidOperationException)
            {
                Log.Warn("[IM BRIDGE] The offline upstream did not answer (" + e.GetType().Name + ").");
                return null;
            }
        }

        public void Dispose()
        {
            m_http.Dispose();
        }
    }
}
