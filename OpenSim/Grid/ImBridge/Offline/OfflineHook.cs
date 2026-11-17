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

            // The service upstream stores every field, so the whole message is read (a malformed optional field is refused, not guessed); the other modes need the reduced form only.
            OfflineIm whole = null;
            SavedIm im;
            bool understood;
            if (upstream.IsService)
            {
                understood = GridImXml.TryParseFull(body, out whole);
                im = understood ? new SavedIm(whole.FromAgentId, whole.FromAgentName, whole.ToAgentId, whole.Dialog, whole.FromGroup, whole.Message, whole.ImSessionId) : null;
            }
            else
            {
                understood = GridImXml.TryParse(body, out im);
            }

            // An IM to the service avatar is a command (phone, unlink, status, help): the bridge handles it and answers true, so the region's "Message saved." is the only thing the
            // sender's viewer adds to the bridge's own reply. It is never relayed upstream: the service avatar never logs in, so nothing would ever read it. The source address is what
            // the pairing flood limit counts (behind a proxy that is the proxy's).
            if (understood && messenger.TryAcceptCommand(im, context.Connection.RemoteIpAddress?.ToString() ?? "unknown"))
                return Raw(StatusCodes.Status200OK, GridImXml.BooleanReply(true), XmlType);

            bool phone = understood && await messenger.AvatarToPhoneAsync(im, cancel).ConfigureAwait(false);

            if (upstream.IsService)
            {
                if (!understood)
                {
                    Log.Warn("[IM BRIDGE] A SaveMessage body was not an instant message the offline service can store and was refused.");
                    return Results.StatusCode(StatusCodes.Status400BadRequest);
                }

                // store, once, never retried (it has no key). The answer is the service's: stored is true. A refusal (a full mailbox, a rate limit) is false so the sender is told "Message not
                // saved", unless the phone has the message, which is then what the sender's IM did. No answer at all leaves the phone to decide, as it does with the toolkit's page.
                StoreOutcome outcome = await upstream.StoreAsync(whole, cancel).ConfigureAwait(false);
                return Raw(StatusCodes.Status200OK, GridImXml.BooleanReply(outcome == StoreOutcome.Stored || phone), XmlType);
            }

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

            if (!upstream.Relays && !upstream.IsService)
                return Raw(StatusCodes.Status200OK, GridImXml.EmptyMessageList(), XmlType);

            byte[] body = await ReadBodyAsync(context.Request.Body, cancel).ConfigureAwait(false);
            if (body == null)
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

            if (upstream.IsService)
                return await RetrieveFromServiceAsync(body, upstream, cancel).ConfigureAwait(false);

            UpstreamReply reply = await upstream.RetrieveAsync(body, cancel).ConfigureAwait(false);
            return reply != null ? Raw(reply.Status, reply.Body, reply.ContentType) : Results.StatusCode(StatusCodes.Status502BadGateway);
        }

        /// <summary>The most claims one retrieval makes: a mailbox holds 200 messages by default and a claim hands out up to 100, so three is the mailbox and a margin, and a reply stays far under the region's 4 MiB limit.</summary>
        private const int MaxClaimRounds = 3;

        /// <summary>How long the claims of one retrieval may take altogether: the region waits 15 seconds for the reply.</summary>
        internal static TimeSpan ClaimBudget = TimeSpan.FromSeconds(12);

        /// <summary>One claim of a retrieval and what is to be reported about its rows once the reply has been written.</summary>
        private sealed record ClaimRound(string ClaimId, long[] Delivered, long[] Failed);

        /// <summary>
        /// <c>RetrieveMessages</c> on the <c>service</c> upstream: <c>claim</c> (again while the last claim was not empty, at most <see cref="MaxClaimRounds"/> times), the messages as the
        /// region's XML, and <c>ack</c> of exactly what the reply held, <b>after</b> the reply has been written to the region (<see cref="AckAfterWriteResult"/>). A reply that could not be written
        /// releases the claim instead of deleting messages the region never got; a message the bridge could not build is reported failed so the service releases it. The legacy page's
        /// guarantee is that it deletes what it returns; this one never deletes before the reply is out, and at worst repeats a message after a crash between the write and the acknowledgement.
        /// </summary>
        private static async Task<IResult> RetrieveFromServiceAsync(byte[] body, OfflineUpstream upstream, CancellationToken cancel)
        {
            if (!GridImXml.TryParseRetrieve(body, out Guid agent))
            {
                Log.Warn("[IM BRIDGE] A RetrieveMessages body did not name an agent and was refused.");
                return Results.StatusCode(StatusCodes.Status400BadRequest);
            }

            System.Collections.Generic.List<ClaimRound> rounds = new System.Collections.Generic.List<ClaimRound>();
            System.Collections.Generic.List<OfflineIm> messages = new System.Collections.Generic.List<OfflineIm>();
            try
            {
                using (CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                {
                    budget.CancelAfter(ClaimBudget);
                    for (int round = 0; round < MaxClaimRounds; round++)
                    {
                        Claim claim;
                        try
                        {
                            claim = await upstream.ClaimAsync(agent, budget.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                        {
                            claim = null;   // the 12-second budget ran out: what was claimed so far goes out, what this claim leased comes back when its lease lapses
                        }

                        if (claim == null)
                        {
                            // Nothing claimed at all is the service not answering; a later round that fails still lets the earlier ones' messages go out.
                            if (rounds.Count == 0)
                                return Results.StatusCode(StatusCodes.Status502BadGateway);
                            break;
                        }

                        if (claim.Messages.Count == 0)
                            break;

                        System.Collections.Generic.List<long> delivered = new System.Collections.Generic.List<long>();
                        System.Collections.Generic.List<long> failed = new System.Collections.Generic.List<long>();
                        foreach (ClaimedMessage message in claim.Messages)
                        {
                            if (message.Im == null)
                            {
                                failed.Add(message.Id);
                                continue;
                            }

                            messages.Add(message.Im);
                            delivered.Add(message.Id);
                        }

                        rounds.Add(new ClaimRound(claim.ClaimId, delivered.ToArray(), failed.ToArray()));
                    }
                }
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                // The region went away mid-retrieval: the rounds already claimed would stay leased until the lease lapses; release them now (the attempt each claim counted stays counted).
                // A claim the service executed whose answer was cut by the budget or by the region's going away leaves its own rows leased until the lease lapses: this class never saw its id.
                Log.Warn("[IM BRIDGE] The region went away during a retrieval; " + rounds.Count + " claim(s) are released.");
                await AckAsync(upstream, agent, rounds, false).ConfigureAwait(false);
                throw;
            }

            if (rounds.Count == 0)
                return Raw(StatusCodes.Status200OK, GridImXml.EmptyMessageList(), XmlType);

            byte[] reply;
            try
            {
                reply = GridImXml.MessageList(messages);
            }
            catch (Exception e) when (e is System.Xml.XmlException || e is ArgumentException || e is InvalidOperationException)
            {
                // Nothing to hand over that can be written: everything claimed is released, and the region is told it was not the service's fault it got nothing.
                Log.Warn("[IM BRIDGE] The messages claimed for an agent could not be written as the region's XML (" + e.GetType().Name + "); they are released.");
                await AckAsync(upstream, agent, rounds, false).ConfigureAwait(false);
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }

            return new AckAfterWriteResult(reply, XmlType, written => AckAsync(upstream, agent, rounds, written));
        }

        /// <summary>
        /// One acknowledgement for each claim: with <paramref name="written"/> the rows the reply held are <c>delivered</c> and the unbuildable ones <c>failed</c>; without it every row is
        /// <c>failed</c> (released, the attempt the claim counted stays counted), because the region did not get them. A failed acknowledgement is the client's one log line and costs a repeat.
        /// </summary>
        private static async Task AckAsync(OfflineUpstream upstream, Guid agent, System.Collections.Generic.List<ClaimRound> rounds, bool written)
        {
            // Concurrently: each is its own claim, and the request stays open until all are done (at most three, each bounded by the client's 5-second timeout).
            await Task.WhenAll(System.Linq.Enumerable.Select(rounds, round =>
            {
                long[] delivered = written ? round.Delivered : Array.Empty<long>();
                long[] failed = written ? round.Failed : System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Concat(round.Delivered, round.Failed));
                return upstream.AckAsync(agent, round.ClaimId, delivered, failed, CancellationToken.None);
            })).ConfigureAwait(false);
        }

        /// <summary>
        /// A reply written whole and finished, and then, once it has been written or could not be (the region went away), <paramref name="after"/> is told which. This is the place the
        /// acknowledgement of a claim is made: never before the bytes are out. An exception from <paramref name="after"/> is logged by its type and does not fail a request whose reply the
        /// region already has.
        /// </summary>
        internal sealed class AckAfterWriteResult : IResult
        {
            private readonly byte[] m_body;
            private readonly string m_contentType;
            private readonly Func<bool, Task> m_after;

            public AckAfterWriteResult(byte[] body, string contentType, Func<bool, Task> after)
            {
                m_body = body;
                m_contentType = contentType;
                m_after = after;
            }

            public async Task ExecuteAsync(HttpContext httpContext)
            {
                bool written = false;
                try
                {
                    httpContext.Response.StatusCode = StatusCodes.Status200OK;
                    httpContext.Response.ContentType = m_contentType;
                    httpContext.Response.ContentLength = m_body.Length;
                    await httpContext.Response.Body.WriteAsync(m_body, httpContext.RequestAborted).ConfigureAwait(false);
                    await httpContext.Response.CompleteAsync().ConfigureAwait(false);
                    written = !httpContext.RequestAborted.IsCancellationRequested;
                }
                catch (Exception e) when (e is OperationCanceledException || e is IOException || e is InvalidOperationException || e is ObjectDisposedException)
                {
                    Log.Warn("[IM BRIDGE] The reply to a retrieval could not be written to the region (" + e.GetType().Name + "); the claim is released.");
                }

                try
                {
                    await m_after(written).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    Log.Warn("[IM BRIDGE] The acknowledgement after a retrieval failed (" + e.GetType().Name + ").");
                }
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
