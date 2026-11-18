using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Tokens;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Hosting;

namespace Halcyon.AdminApi.Events
{
    /// <summary>
    /// The server-sent event stream of the admin API (ADR 0019 stage 4, generalised by ADR 0037 decision 6): the console stream and the job event
    /// stream both run through <see cref="RunAsync{T}"/>. <c>id: &lt;run&gt;-&lt;n&gt;</c> and <c>data: &lt;JSON&gt;</c> per event (under <c>event: &lt;name&gt;</c>
    /// when the stream has one), <c>event: gap</c> with <c>data: {"missed": n}</c> where events were dropped (n is null when unknown), and a comment as heartbeat.
    /// It ends when the client goes, the process stops, or the token is no longer valid when checked at a heartbeat (revoked, expired, the scope gone,
    /// or the store down); a reconnect with that token then gets the usual 401.
    /// </summary>
    internal static class ServerSentEvents
    {
        public const string ContentType = "text/event-stream";

        /// <summary>The most event streams one administrator holds open at once (all of this process's: a login and its service tokens count together).</summary>
        public const int MaxStreamsPerAdministrator = 3;

        /// <summary>How long a stream lives at most: a script that never reconnects cannot hold a place for ever. The client resumes with <c>Last-Event-ID</c>.</summary>
        public static readonly TimeSpan DefaultMaxLifetime = TimeSpan.FromHours(1);

        /// <param name="scope">The scope the stream's token must still hold at each heartbeat.</param>
        /// <param name="noun">What the stream carries, for the refusal when too many are open ("console", "event").</param>
        /// <param name="eventName">The <c>event:</c> name of an event, or null for the default <c>message</c> event.</param>
        /// <param name="data">The event's JSON.</param>
        /// <param name="maxLifetime">How long a stream lives at most; it then ends and the client resumes with <c>Last-Event-ID</c>.</param>
        public static async Task RunAsync<T>(HttpContext context, EventFeed<T> feed, ITokenStore store, IHostApplicationLifetime lifetime, TimeSpan heartbeat,
            string scope, string noun, string openingComment, string eventName, Func<T, string> data, TimeSpan maxLifetime) where T : class
        {
            string lastEventId = context.Request.Headers["Last-Event-ID"].Count == 1 ? context.Request.Headers["Last-Event-ID"][0] : null;

            // Per administrator (a service token carries its creator's id, so a login and the tokens it made share one budget).
            string owner = context.Principal()?.UserId.ToString("N");
            OpenResult opened = feed.TryOpen(lastEventId, owner, out EventStream<T> stream);
            if (opened == OpenResult.TooManyForOwner)
            {
                context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                context.Response.Headers.RetryAfter = "5";
                await context.Response.WriteAsJsonAsync(new ApiError(ApiError.TooManyRequests, "This administrator already has the most " + noun + " streams one may hold open; close one."));
                return;
            }
            if (stream == null)
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                context.Response.Headers.RetryAfter = "5";
                await context.Response.WriteAsJsonAsync(new ApiError(ApiError.Unavailable, "Too many " + noun + " streams are open on this process; try again later."));
                return;
            }

            using (stream)
            using (CancellationTokenSource ended = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping))
            {
                ended.CancelAfter(maxLifetime);
                CancellationToken cancel = ended.Token;
                HttpResponse response = context.Response;
                response.StatusCode = StatusCodes.Status200OK;
                response.ContentType = ContentType + "; charset=utf-8";
                response.Headers["X-Accel-Buffering"] = "no";
                context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

                // The token as sent, to check again at each heartbeat; it is never logged or written anywhere.
                string token = BearerHandler.BearerValue(context.Request.Headers.Authorization.ToString()) ?? String.Empty;

                StringBuilder text = new StringBuilder();
                text.Append(": ").Append(openingComment).Append("\n\n");
                // A resume from another run of the process: what was missed is unknown. Otherwise the first event's gap says it.
                if (stream.MissedAtStart == null)
                    Gap(text, null);
                foreach (T item in stream.Backlog)
                    Event(text, feed, stream, item, eventName, data);

                try
                {
                    await Send(response, text, cancel);

                    DateTime nextHeartbeat = DateTime.UtcNow + heartbeat;
                    while (!cancel.IsCancellationRequested)
                    {
                        TimeSpan untilHeartbeat = nextHeartbeat - DateTime.UtcNow;
                        if (untilHeartbeat > TimeSpan.Zero)
                        {
                            using CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                            wait.CancelAfter(untilHeartbeat);
                            try
                            {
                                if (!await stream.Reader.WaitToReadAsync(wait.Token))
                                    return; // the feed closed: the process is stopping
                            }
                            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                            {
                                // The heartbeat is due.
                            }

                            while (text.Length < 64 * 1024 && stream.Reader.TryRead(out T item))
                                Event(text, feed, stream, item, eventName, data);
                        }

                        if (DateTime.UtcNow >= nextHeartbeat)
                        {
                            if (!await StillValid(store, token, scope))
                                return;
                            text.Append(": heartbeat\n\n");
                            nextHeartbeat = DateTime.UtcNow + heartbeat;
                        }

                        if (text.Length > 0)
                            await Send(response, text, cancel);
                    }
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                {
                    // The client went, or the process is stopping.
                }
            }
        }

        /// <summary>Whether the stream's token still holds (not revoked, not expired, the scope still in it); a store that is down ends the stream too.</summary>
        internal static async Task<bool> StillValid(ITokenStore store, string token, string scope)
        {
            try
            {
                // A look, not a use: it must not slide the token's idle timeout (review F4), so an open stream does not keep a login alive.
                TokenCheck check = await store.PeekAsync(token);
                return check.IsValid && check.Principal.HasScope(scope);
            }
            catch (TokenStoreUnavailableException)
            {
                return false;
            }
        }

        private static void Event<T>(StringBuilder text, EventFeed<T> feed, EventStream<T> stream, T item, string eventName, Func<T, string> data) where T : class
        {
            long? gap = stream.Gap(item);
            if (gap == null)
                return;
            if (gap > 0)
                Gap(text, gap);
            text.Append("id: ").Append(feed.EventId(item)).Append('\n');
            if (eventName != null)
                text.Append("event: ").Append(eventName).Append('\n');
            text.Append("data: ").Append(data(item)).Append("\n\n");
        }

        private static void Gap(StringBuilder text, long? missed)
        {
            text.Append("event: gap\n");
            text.Append("data: {\"missed\":").Append(missed == null ? "null" : missed.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("}\n\n");
        }

        private static async Task Send(HttpResponse response, StringBuilder text, CancellationToken cancel)
        {
            await response.WriteAsync(text.ToString(), Encoding.UTF8, cancel);
            await response.Body.FlushAsync(cancel);
            text.Clear();
        }
    }
}
