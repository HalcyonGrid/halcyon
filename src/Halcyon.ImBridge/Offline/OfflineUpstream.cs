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
    /// Where the region's offline messages go when the bridge does not consume them (ADR messaging/0001 point 3, brief 41 decision 5): <c>none</c> (nowhere: the bridge answers for
    /// itself), <c>legacy</c> (the website toolkit's page, which speaks the same XML protocol: <c>SaveMessage</c> and <c>RetrieveMessages</c> are POSTed <b>unchanged</b>, the same bytes
    /// and <c>text/xml</c>, and the page's answer is the answer) or <c>service</c> (the offline message service, brief 37: <c>SaveMessage</c> becomes <c>store</c> and
    /// <c>RetrieveMessages</c> becomes <c>claim</c> followed by <c>ack</c>, through <see cref="OfflineServiceClient"/>; <see cref="OfflineHook"/> decides when the acknowledgement is made).
    /// The bridge never stores a message body: with no upstream a message that is not for a phone is not stored at all. A <c>legacy</c> call that fails (a timeout of 15 seconds like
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
        private readonly OfflineServiceClient m_service;

        public OfflineUpstream(ImBridgeSettings settings)
        {
            Relays = String.Equals(settings.OfflineUpstream, "legacy", StringComparison.Ordinal);
            IsService = String.Equals(settings.OfflineUpstream, "service", StringComparison.Ordinal);
            m_base = Relays ? settings.OfflineUpstreamUrl.TrimEnd('/') : String.Empty;
            m_http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = MaxReplyBytes };
            if (IsService)
                m_service = new OfflineServiceClient(settings.OfflineUpstreamUrl, settings.OfflineUpstreamToken);
        }

        /// <summary>Whether the upstream is the website toolkit's XML page (<c>legacy</c>): its calls are relayed unchanged.</summary>
        public bool Relays { get; }

        /// <summary>Whether the upstream is the offline message service (<c>service</c>): its JSON protocol, not relayed bytes.</summary>
        public bool IsService { get; }

        /// <summary>Whether the bridge can store a message upstream at all (<c>legacy</c> or <c>service</c>).</summary>
        public bool CanStore { get { return Relays || IsService; } }

        public Task<UpstreamReply> SaveAsync(byte[] body, CancellationToken cancellationToken)
        {
            return PostAsync("/SaveMessage/", body, cancellationToken);
        }

        public Task<UpstreamReply> RetrieveAsync(byte[] body, CancellationToken cancellationToken)
        {
            return PostAsync("/RetrieveMessages/", body, cancellationToken);
        }

        /// <summary>
        /// Stores a message the bridge made (a phone's message to an offline avatar). <c>service</c>: <c>store</c>. <c>legacy</c>: a <c>SaveMessage</c> to the page in the region's XML, with
        /// every ampersand written as an entity (the region's own compat rule for the page, see <see cref="GridImXml.SaveBody"/>); the page's <c>true</c> is stored and its <c>false</c>
        /// refused. Never retried: a store has no key. With no upstream it is <see cref="StoreOutcome.Unavailable"/>.
        /// </summary>
        public async Task<StoreOutcome> StoreAsync(OfflineIm im, CancellationToken cancellationToken)
        {
            if (IsService)
                return await m_service.StoreAsync(im, cancellationToken).ConfigureAwait(false);
            if (!Relays)
                return StoreOutcome.Unavailable;

            UpstreamReply reply = await SaveAsync(GridImXml.SaveBody(im, true), cancellationToken).ConfigureAwait(false);
            if (reply == null || reply.Status < 200 || reply.Status > 299 || !GridImXml.TryReadBooleanReply(reply.Body, out bool stored))
                return StoreOutcome.Unavailable;
            return stored ? StoreOutcome.Stored : StoreOutcome.Refused;
        }

        /// <summary><c>claim</c> on the offline message service; null when it did not answer (or this is not the <c>service</c> mode).</summary>
        public Task<Claim> ClaimAsync(Guid agent, CancellationToken cancellationToken)
        {
            return IsService ? m_service.ClaimAsync(agent, cancellationToken) : Task.FromResult<Claim>(null);
        }

        /// <summary><c>ack</c> on the offline message service; false when it did not answer (or this is not the <c>service</c> mode).</summary>
        public Task<bool> AckAsync(Guid agent, string claimId, IReadOnlyCollection<long> delivered, IReadOnlyCollection<long> failed, CancellationToken cancellationToken)
        {
            return IsService ? m_service.AckAsync(agent, claimId, delivered, failed, cancellationToken) : Task.FromResult(false);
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
            m_service?.Dispose();
        }
    }
}
