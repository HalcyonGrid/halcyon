using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.ImBridge.Messaging;
using Halcyon.ServiceHost;
using log4net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.ImBridge.Offline
{
    /// <summary>
    /// The two URLs a region's offline module appends to <c>OfflineMessageURL</c> (brief 41 decision 4, docs/service-host.md "Writing a self-authenticated route"):
    /// <c>POST /offline-hook/{secret}/SaveMessage/</c> and <c>/RetrieveMessages/</c>. The module cannot send a header, so the secret is the second path segment. The host
    /// exempts the fixed prefix <c>/offline-hook/</c> from the token (declared in <see cref="ImBridgeService"/>) and each route here <b>checks the secret first</b>, with the host's
    /// constant-time comparison, <b>before it reads the body</b>, and refuses with the host's own 401 bytes; only then does it mark the connection authenticated. The secret is a
    /// route parameter, never in a declared template, so the host's log lines (which carry templates) never hold it. All operator routes live outside the prefix and keep the token.
    /// <para>
    /// <c>SaveMessage</c>: a plain text IM for a linked avatar is sent to the phone; then, with a <c>legacy</c> upstream, the same bytes are POSTed on and the upstream's answer is the
    /// answer (when the upstream does not answer, the bridge answers <c>true</c> only if the phone got it); with no upstream the answer is <c>true</c> only for an IM the phone got, so
    /// the region's existing behaviour (<c>Message not saved</c>) applies to the rest, and a stream that is down is simply <c>false</c>. <c>RetrieveMessages</c>: the empty list, or the
    /// upstream's list as it came. A body that is not what a region writes is a <c>400</c> (and, with an upstream, is still passed on unchanged). Nothing in a body is logged.
    /// </para>
    /// </summary>
    internal static class OfflineHook
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(OfflineHook));
        private const string XmlType = "text/xml";

        public static void Map(IEndpointRouteBuilder app, ImBridgeSettings settings, BridgeMessenger messenger, OfflineUpstream upstream)
        {
            app.MapPost(ImBridgeSettings.HookPrefix + "{secret}/SaveMessage/", (HttpContext context, string secret) => SaveAsync(context, secret, settings, messenger, upstream));
            app.MapPost(ImBridgeSettings.HookPrefix + "{secret}/RetrieveMessages/", (HttpContext context, string secret) => RetrieveAsync(context, secret, settings, upstream));
        }

        private static async Task<IResult> SaveAsync(HttpContext context, string secret, ImBridgeSettings settings, BridgeMessenger messenger, OfflineUpstream upstream)
        {
            // The credential first: nothing about the body is looked at, so a stranger learns nothing from it (and a malformed body is the same 401 as a good one).
            if (!TokenGuard.SecretMatches(secret, settings.OfflineSecret))
            {
                await ServiceResponses.WriteUnauthorizedAsync(context).ConfigureAwait(false);
                return Results.Empty;
            }

            context.MarkConnectionAuthenticated();
            CancellationToken cancel = context.RequestAborted;

            byte[] body = await ReadBodyAsync(context.Request.Body, cancel).ConfigureAwait(false);
            if (body == null)
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

            bool understood = GridImXml.TryParse(body, out SavedIm im);

            // An IM to the service avatar is a command (phone, unlink, status, help): the bridge handles it and answers true, so the region's "Message saved." is the only thing the
            // sender's viewer adds to the bridge's own reply. It is never relayed upstream: the service avatar never logs in, so nothing would ever read it. The source address is what
            // the pairing flood limit counts (behind a proxy that is the proxy's).
            if (understood && messenger.TryAcceptCommand(im, context.Connection.RemoteIpAddress?.ToString() ?? "unknown"))
                return Raw(StatusCodes.Status200OK, GridImXml.BooleanReply(true), XmlType);

            bool phone = understood && await messenger.AvatarToPhoneAsync(im, cancel).ConfigureAwait(false);

            if (upstream.Relays)
            {
                UpstreamReply reply = await upstream.SaveAsync(body, cancel).ConfigureAwait(false);
                if (reply != null)
                    return Raw(reply.Status, reply.Body, reply.ContentType);
                return Raw(StatusCodes.Status200OK, GridImXml.BooleanReply(phone), XmlType);
            }

            if (!understood)
            {
                Log.Warn("[IM BRIDGE] A SaveMessage body was not an instant message and was refused.");
                return Results.StatusCode(StatusCodes.Status400BadRequest);
            }

            return Raw(StatusCodes.Status200OK, GridImXml.BooleanReply(phone), XmlType);
        }

        private static async Task<IResult> RetrieveAsync(HttpContext context, string secret, ImBridgeSettings settings, OfflineUpstream upstream)
        {
            if (!TokenGuard.SecretMatches(secret, settings.OfflineSecret))
            {
                await ServiceResponses.WriteUnauthorizedAsync(context).ConfigureAwait(false);
                return Results.Empty;
            }

            context.MarkConnectionAuthenticated();
            CancellationToken cancel = context.RequestAborted;

            if (!upstream.Relays)
                return Raw(StatusCodes.Status200OK, GridImXml.EmptyMessageList(), XmlType);

            byte[] body = await ReadBodyAsync(context.Request.Body, cancel).ConfigureAwait(false);
            if (body == null)
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

            UpstreamReply reply = await upstream.RetrieveAsync(body, cancel).ConfigureAwait(false);
            return reply != null ? Raw(reply.Status, reply.Body, reply.ContentType) : Results.StatusCode(StatusCodes.Status502BadGateway);
        }

        /// <summary>A reply written whole, and then, once it has been written or could not be, <paramref name="after"/> is told which.</summary>
        internal sealed class AckAfterWriteResult : IResult
        {
            public AckAfterWriteResult(byte[] body, string contentType, Func<bool, Task> after)
            {
            }

            public Task ExecuteAsync(HttpContext httpContext)
            {
                throw new NotImplementedException();
            }
        }

        private static IResult Raw(int status, byte[] body, string contentType)
        {
            return new RawResult(status, body, contentType);
        }

        /// <summary>A reply written as it is: a status, a content type and bytes (the upstream's answer is relayed with its own status).</summary>
        private sealed class RawResult : IResult
        {
            private readonly int m_status;
            private readonly byte[] m_body;
            private readonly string m_contentType;

            public RawResult(int status, byte[] body, string contentType)
            {
                m_status = status;
                m_body = body;
                m_contentType = contentType;
            }

            public async Task ExecuteAsync(HttpContext httpContext)
            {
                httpContext.Response.StatusCode = m_status;
                httpContext.Response.ContentType = m_contentType;
                httpContext.Response.ContentLength = m_body.Length;
                await httpContext.Response.Body.WriteAsync(m_body, httpContext.RequestAborted).ConfigureAwait(false);
            }
        }

        /// <summary>The body, up to <see cref="GridImXml.MaxBodyBytes"/> (the host already refuses a larger one with a 413); null when it is larger.</summary>
        private static async Task<byte[]> ReadBodyAsync(Stream stream, CancellationToken cancellationToken)
        {
            using (MemoryStream buffer = new MemoryStream())
            {
                byte[] chunk = new byte[8192];
                int read;
                while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    if (buffer.Length + read > GridImXml.MaxBodyBytes)
                        return null;
                    buffer.Write(chunk, 0, read);
                }

                return buffer.ToArray();
            }
        }
    }
}
