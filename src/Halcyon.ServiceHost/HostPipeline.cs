using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Halcyon.Framework.Health;

namespace Halcyon.ServiceHost
{
    /// <summary>
    /// The middleware every service gets, in the order it runs: the catch-all that never leaks (an exception becomes a fixed 500 and a log
    /// line with the route template, the method, the remote address and the exception's type), routing, then the token guard. The health
    /// endpoints (ADR 0028) are mapped here too. Nothing here logs a path, a header, a query string or a body: they carry identifiers,
    /// tokens and the data a service stores.
    /// </summary>
    internal sealed class HostPipeline
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        // At most one line a minute about refused tokens: a region with the wrong token calls on every message.
        private const long RefusalReportMilliseconds = 60_000;

        private readonly string m_tag;
        private readonly byte[][] m_tokenDigests;
        private readonly ConnectionLimiter m_limiter;
        private readonly TokenExemptRoute[] m_exempt;
        private readonly Func<HttpContext, Task> m_unknownPath;
        private long m_refusedSinceReport;
        private long m_lastRefusalReport = Environment.TickCount64 - RefusalReportMilliseconds;

        /// <param name="token">The service's token.</param>
        /// <param name="previousToken">The token it replaced, still accepted during a rotation, or empty.</param>
        /// <param name="limiter">The connection cap, told when a connection has shown the token; null when there is no cap.</param>
        /// <param name="exempt">The routes the service declared as needing no token (<see cref="ServiceAppBuilder.ExemptFromToken"/>), already validated; none by default.</param>
        /// <param name="unknownPath">What answers a request that matches no endpoint (<see cref="ServiceAppBuilder.AnswerUnknownPaths"/>), or null (the default): the <c>401</c> of every other path.</param>
        public HostPipeline(string logTag, string token, string previousToken = null, ConnectionLimiter limiter = null, IReadOnlyList<TokenExemptRoute> exempt = null,
            Func<HttpContext, Task> unknownPath = null)
        {
            m_tag = logTag;
            m_limiter = limiter;
            m_unknownPath = unknownPath;
            m_exempt = exempt == null ? Array.Empty<TokenExemptRoute>() : exempt.ToArray();
            m_tokenDigests = String.IsNullOrEmpty(previousToken)
                ? new[] { TokenGuard.Digest(token) }
                : new[] { TokenGuard.Digest(token), TokenGuard.Digest(previousToken) };
        }

        /// <summary>Adds the catch-all, routing and the token guard, and maps the health endpoints. The service maps its routes after this.</summary>
        /// <param name="requestTimeouts">Whether the request timeout is on: the timeout middleware runs after the token guard, so a stranger's
        /// request is refused at once and only a request that is let in has a clock.</param>
        public void Use(WebApplication app, HealthState health, bool requestTimeouts = false)
        {
            app.Use(CatchAll);
            app.UseRouting();
            app.Use(GuardToken);
            if (requestTimeouts)
                app.UseRequestTimeouts();
            MapHealth(app, HealthResponse.LivePath, HealthCheckKind.Live, health);
            MapHealth(app, HealthResponse.StartupPath, HealthCheckKind.Startup, health);
            MapHealth(app, HealthResponse.ReadyPath, HealthCheckKind.Ready, health);
        }

        private static void MapHealth(IEndpointRouteBuilder app, string path, HealthCheckKind kind, HealthState health)
        {
            app.MapMethods(path, new[] { HttpMethods.Get, HttpMethods.Head }, async (HttpContext context) =>
            {
                bool healthy = health.Evaluate(kind);
                byte[] body = HealthResponse.Body(healthy);

                context.Response.StatusCode = HealthResponse.StatusCode(healthy);
                context.Response.ContentType = HealthResponse.ContentType;
                context.Response.ContentLength = body.Length;

                if (!HttpMethods.IsHead(context.Request.Method))
                    await context.Response.Body.WriteAsync(body);
            });
        }

        private async Task CatchAll(HttpContext context, RequestDelegate next)
        {
            try
            {
                await next(context);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                // The caller hung up.
            }
            catch (BadHttpRequestException e)
            {
                // A body over the limit, or a request the web server could not read: its own refusal, with its status and a fixed body.
                m_log.DebugFormat("[{0}]: Refused a request to {1} {2} from {3}: {4}", m_tag, context.Request.Method, RouteOf(context), context.Connection.RemoteIpAddress, e.StatusCode);
                if (!context.Response.HasStarted)
                    await Write(context, e.StatusCode, ServiceResponses.ForStatus(e.StatusCode));
            }
            catch (Exception e)
            {
                // The exception's type and where it came from, never its message: a database error carries the SQL and the values.
                m_log.ErrorFormat("[{0}]: Unhandled {1} {2} in {3} {4} from {5}", m_tag, ExceptionText.TypeOf(e), ExceptionText.WhereFrom(e), context.Request.Method,
                    RouteOf(context), context.Connection.RemoteIpAddress);
                if (!context.Response.HasStarted)
                    await Write(context, StatusCodes.Status500InternalServerError, ServiceResponses.InternalError);
            }
        }

        private async Task GuardToken(HttpContext context, RequestDelegate next)
        {
            // The health endpoints are open: a probe has no token, and they say nothing (ADR 0028). Everything else, including a path that
            // does not exist, needs it, so an unauthenticated caller cannot tell which routes there are.
            if (IsHealthPath(context.Request.Path.Value))
            {
                await next(context);
                return;
            }

            // A request that routing matched to no endpoint at all, on a service that declared that its unknown paths are 404 (the grid pages, whose browsers ask for pages and files
            // that are not there): the service's own 404, with no token asked, nothing counted as a refusal and no line logged. A path that matches an endpoint, a token-protected one
            // included, never comes here, in any spelling routing accepts: it is the 401 below. The 405 that routing gives a known path with another method is an endpoint too.
            if (m_unknownPath != null && context.GetEndpoint() == null)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                await m_unknownPath(context);
                return;
            }

            // A route the service declared in its code as needing no token: when routing matched the request to an endpoint that the declaration describes (TokenExemptRoute.Describes).
            // Everything the host does around the guard still applies to it: the limits, the timeouts, the catch-all, the logging rules.
            TokenExemptRoute exempt = FindExemption(context);
            if (exempt != null)
            {
                // A self-authenticated route that has checked its credential can say so (MarkConnectionAuthenticated); a public one cannot, and nothing else proves the connection.
                if (exempt.Mode == TokenExemptionMode.SelfAuthenticated)
                    context.Features.Set(new ConnectionProof(m_limiter, context.Connection.Id, NoteRefusal));

                // A public form's POST (and a session page's, which carries a cookie in place of a form token) is bounded before the route reads a byte: one content type, and a body of at most 16 KiB
                // (ADR 0051 decisions 1.4 and 10.7). A session page's GET needs nothing from the host: the cookie is the route's, and a visitor with none is the route's to answer, never refused here.
                if ((exempt.Mode == TokenExemptionMode.PublicForm || exempt.Mode == TokenExemptionMode.Session) && HttpMethods.IsPost(context.Request.Method) && !await BoundFormPost(context))
                    return;
                await next(context);
                return;
            }

            // One Authorization header, exactly: two are as wrong as none, whatever they say.
            Microsoft.Extensions.Primitives.StringValues header = context.Request.Headers.Authorization;
            if (header.Count == 1 && TokenGuard.Matches(m_tokenDigests, header[0]))
            {
                // This connection is a caller's, not a stranger's socket: it is never the one closed to make room (ConnectionLimiter).
                m_limiter?.Prove(context.Connection.Id);
                await next(context);
                return;
            }

            NoteRefusal(context);
            await ServiceResponses.WriteUnauthorizedAsync(context);
        }

        /// <summary>
        /// The bounds of a <see cref="TokenExemptionMode.PublicForm"/> or <see cref="TokenExemptionMode.Session"/> <c>POST</c>. False when the answer (<c>415</c> for another content type or none, <c>413</c> for a declared length over
        /// <see cref="TokenExemptRoute.MaximumFormBytes"/>) has been written. Otherwise the web server's own limit for this request is lowered to the bound, so that a chunked body that runs past it
        /// is cut off with its <c>413</c> (the catch-all) when the route reads it.
        /// </summary>
        private static async Task<bool> BoundFormPost(HttpContext context)
        {
            if (!IsFormContentType(context.Request.ContentType))
            {
                await Write(context, StatusCodes.Status415UnsupportedMediaType, ServiceResponses.ForStatus(415));
                return false;
            }

            if (context.Request.ContentLength > TokenExemptRoute.MaximumFormBytes)
            {
                await Write(context, StatusCodes.Status413PayloadTooLarge, ServiceResponses.ForStatus(413));
                return false;
            }

            Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature limit = context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
            if (limit != null && !limit.IsReadOnly)
                limit.MaxRequestBodySize = TokenExemptRoute.MaximumFormBytes;
            return true;
        }

        private static bool IsFormContentType(string contentType)
        {
            return !String.IsNullOrEmpty(contentType)
                && System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(contentType, out System.Net.Http.Headers.MediaTypeHeaderValue parsed)
                && String.Equals(parsed.MediaType, TokenExemptRoute.FormContentType, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The declared route this request is, or null (the usual case, and always when the service declared none). An exemption follows what the router decided: the route
        /// whose declaration describes the route endpoint that routing matched to this request (<see cref="TokenExemptRoute.Describes(RouteEndpoint, string, string)"/>), whatever case or trailing
        /// <c>/</c> the visitor typed, and only for a clean path. A path under a prefix that nothing serves, or a method the endpoint does not take (routing's 405 is not a route endpoint), is the
        /// <c>401</c> of every other path, not a 404 or a 405.
        /// </summary>
        private TokenExemptRoute FindExemption(HttpContext context)
        {
            if (m_exempt.Length == 0 || context.GetEndpoint() is not RouteEndpoint endpoint)
                return null;

            string method = context.Request.Method;
            string path = context.Request.Path.Value;
            foreach (TokenExemptRoute route in m_exempt)
            {
                if (route.Describes(endpoint, method, path))
                    return route;
            }

            return null;
        }

        /// <summary>
        /// Exactly one of the three health paths, compared as the decoded path routing sees. <c>HealthResponse.TryGetKind</c> cuts at a
        /// <c>?</c>, which suits a raw request target; here the path is already decoded and a <c>?</c> in it came from <c>%3F</c>, so
        /// <c>/health/live%3Fx</c> is the path <c>/health/live?x</c>: not a health path, and refused like any other that does not exist.
        /// </summary>
        private static bool IsHealthPath(string decodedPath)
        {
            return String.Equals(decodedPath, HealthResponse.LivePath, StringComparison.Ordinal)
                || String.Equals(decodedPath, HealthResponse.StartupPath, StringComparison.Ordinal)
                || String.Equals(decodedPath, HealthResponse.ReadyPath, StringComparison.Ordinal);
        }

        private void NoteRefusal(HttpContext context)
        {
            Interlocked.Increment(ref m_refusedSinceReport);

            long now = Environment.TickCount64;
            long last = Interlocked.Read(ref m_lastRefusalReport);
            if (now - last >= RefusalReportMilliseconds && Interlocked.CompareExchange(ref m_lastRefusalReport, now, last) == last)
            {
                long count = Interlocked.Exchange(ref m_refusedSinceReport, 0);
                m_log.WarnFormat("[{0}]: {1} call(s) refused because the token (or, on a route that checks its own, the secret) was missing or wrong; the latest was {2} {3} from {4}. "
                    + "Every region's token for this service must match the service's.", m_tag, count, context.Request.Method, RouteOf(context),
                    context.Connection.RemoteIpAddress);
            }
        }

        private static Task Write(HttpContext context, int status, byte[] body)
        {
            context.Response.Clear();
            context.Response.StatusCode = status;
            context.Response.ContentType = ServiceResponses.ContentType;
            context.Response.ContentLength = body.Length;
            return HttpMethods.IsHead(context.Request.Method) ? Task.CompletedTask : context.Response.Body.WriteAsync(body).AsTask();
        }

        /// <summary>The route's template (<c>/offline/v1/claim</c>, <c>/x/{id}</c>), never the path that was asked for.</summary>
        private static string RouteOf(HttpContext context)
        {
            return (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "(no route)";
        }
    }
}
