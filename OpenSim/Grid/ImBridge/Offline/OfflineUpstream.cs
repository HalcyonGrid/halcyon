using System;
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
    /// itself) or <c>legacy</c> (the website toolkit's page, which speaks the same XML protocol: <c>SaveMessage</c> and <c>RetrieveMessages</c> are POSTed <b>unchanged</b>, the same bytes
    /// and <c>text/xml</c>, and the page's answer is the answer). The bridge never stores a message body: with no upstream a message that is not for a phone is not stored at all.
    /// A call that fails (a timeout of 15 seconds like the region's own, a refused connection, an answer over 4 MiB) is null, and the caller answers as if there were no upstream
    /// for that one request. The <c>service</c> mode (the offline message service's JSON protocol) is a later stage.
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

        /// <summary>Whether there is an upstream to relay to (<c>legacy</c>).</summary>
        public bool Relays { get; }

        public Task<UpstreamReply> SaveAsync(byte[] body, CancellationToken cancellationToken)
        {
            return PostAsync("/SaveMessage/", body, cancellationToken);
        }

        public Task<UpstreamReply> RetrieveAsync(byte[] body, CancellationToken cancellationToken)
        {
            return PostAsync("/RetrieveMessages/", body, cancellationToken);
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
