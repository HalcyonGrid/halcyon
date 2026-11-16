using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenSim.Framework.Health;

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
        private readonly byte[] m_tokenDigest;
        private long m_refusedSinceReport;
        private long m_lastRefusalReport = Environment.TickCount64 - RefusalReportMilliseconds;

        public HostPipeline(string logTag, string token)
        {
            m_tag = logTag;
            m_tokenDigest = TokenGuard.Digest(token);
        }

        /// <summary>Adds the catch-all, routing and the token guard, and maps the health endpoints. The service maps its routes after this.</summary>
        public void Use(WebApplication app, HealthState health)
        {
            app.Use(CatchAll);
            app.UseRouting();
            app.Use(GuardToken);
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
                m_log.ErrorFormat("[{0}]: Unhandled {1} {2} in {3} {4} from {5}", m_tag, e.GetType().Name, WhereFrom(e), context.Request.Method,
                    RouteOf(context), context.Connection.RemoteIpAddress);
                if (!context.Response.HasStarted)
                    await Write(context, StatusCodes.Status500InternalServerError, ServiceResponses.InternalError);
            }
        }

        private async Task GuardToken(HttpContext context, RequestDelegate next)
        {
            // The health endpoints are open: a probe has no token, and they say nothing (ADR 0028). Everything else, including a path that
            // does not exist, needs it, so an unauthenticated caller cannot tell which routes there are.
            HealthCheckKind ignored;
            if (HealthResponse.TryGetKind(context.Request.Path.Value, out ignored))
            {
                await next(context);
                return;
            }

            // One Authorization header, exactly: two are as wrong as none, whatever they say.
            Microsoft.Extensions.Primitives.StringValues header = context.Request.Headers.Authorization;
            if (header.Count == 1 && TokenGuard.Matches(m_tokenDigest, header[0]))
            {
                await next(context);
                return;
            }

            NoteRefusal(context);
            await Write(context, StatusCodes.Status401Unauthorized, ServiceResponses.Unauthorized, challenge: true);
        }

        private void NoteRefusal(HttpContext context)
        {
            Interlocked.Increment(ref m_refusedSinceReport);

            long now = Environment.TickCount64;
            long last = Interlocked.Read(ref m_lastRefusalReport);
            if (now - last >= RefusalReportMilliseconds && Interlocked.CompareExchange(ref m_lastRefusalReport, now, last) == last)
            {
                long count = Interlocked.Exchange(ref m_refusedSinceReport, 0);
                m_log.WarnFormat("[{0}]: {1} call(s) refused because the token was missing or wrong; the latest was {2} {3} from {4}. "
                    + "Every region's token for this service must match the service's.", m_tag, count, context.Request.Method, RouteOf(context),
                    context.Connection.RemoteIpAddress);
            }
        }

        private static Task Write(HttpContext context, int status, byte[] body, bool challenge = false)
        {
            context.Response.Clear();
            context.Response.StatusCode = status;
            if (challenge)
                context.Response.Headers.WWWAuthenticate = "Bearer";
            context.Response.ContentType = ServiceResponses.ContentType;
            context.Response.ContentLength = body.Length;
            return HttpMethods.IsHead(context.Request.Method) ? Task.CompletedTask : context.Response.Body.WriteAsync(body).AsTask();
        }

        /// <summary>The route's template (<c>/offline/v1/claim</c>, <c>/x/{id}</c>), never the path that was asked for.</summary>
        private static string RouteOf(HttpContext context)
        {
            return (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "(no route)";
        }

        /// <summary>"at Type.Method": the top frame of the stack, which names code and no data.</summary>
        private static string WhereFrom(Exception e)
        {
            System.Reflection.MethodBase method = new StackTrace(e, false).GetFrame(0)?.GetMethod();
            return method == null ? String.Empty : "at " + method.DeclaringType?.Name + "." + method.Name;
        }
    }
}
