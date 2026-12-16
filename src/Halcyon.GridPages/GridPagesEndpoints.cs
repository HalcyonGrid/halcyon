using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Halcyon.ServiceHost;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.GridPages
{
    /// <summary>
    /// The routes (brief 39 decision 2). The six HTML paths are for viewers and browsers and are <b>URLs in other people's <c>[GridInfo]</c></b>, so they keep
    /// their names for ever (a change is a breaking change with a release note). Every one is a plain <c>GET</c> or <c>HEAD</c> with no cookie, no redirect, no
    /// CORS header and no use of the query string; a request never names a file. They are declared exempt from the region token in
    /// <see cref="GridPagesService"/>, each for the endpoint mapped at its path (the host follows the router, so <c>/Terms/</c> is <c>/terms</c>); every other route that exists is the host's one <c>401</c>, the one JSON route (<see cref="ServicePath"/>)
    /// included unless the request carries the token, and a path that matches no route is the pages' <c>404</c> (<see cref="NotFoundPage"/>).
    /// </summary>
    internal static class GridPagesEndpoints
    {
        private static readonly string[] GetAndHead = { "GET", "HEAD" };

        /// <summary>The page routes, in the order the contract lists them. <c>/status</c> is the status page, the rest are the named pages.</summary>
        public static readonly IReadOnlyList<string> HtmlPaths = new[] { "/splash", "/terms", "/about", "/help", "/destinations", "/status" };

        public const string ServicePath = "/gridpages/v1/service";

        /// <summary>A page of the grid: an hour of public caching is too long for a page an operator edits, a minute is what <c>cache_seconds</c> can live with.</summary>
        private const int PageMaxAgeSeconds = 60;

        /// <summary>The status changes with the services: a few seconds.</summary>
        private const int StatusMaxAgeSeconds = 5;

        public static void Map(IEndpointRouteBuilder app, GridPagesSettings settings, PageStore pages, StatusService status)
        {
            foreach (string name in PageNames.All.Where(n => n != PageNames.StatusMessage))
            {
                string pageName = name;
                app.MapMethods("/" + pageName, GetAndHead, async (HttpContext context) =>
                {
                    PageContent page = await pages.GetAsync(pageName, context.RequestAborted);
                    await WriteHtml(context, page.Body, page.IsBuiltInLayout, PageMaxAgeSeconds, "/" + pageName);
                });
            }

            app.MapMethods("/status", GetAndHead, async (HttpContext context) =>
            {
                StatusReply reply = await status.GetAsync(context.RequestAborted);
                await WriteHtml(context, PageLayout.Wrap(PageDefaults.Title("status", settings), PageDefaults.StatusPage(reply)), true, StatusMaxAgeSeconds, "/status");
            });

            // The one route behind the region token: who answers and which contract it speaks. It gives the host's token machinery something real to guard
            // and tells an operator's tooling that this is the grid pages process.
            app.MapGet(ServicePath, () => Results.Json(new ServiceReply("grid-pages", GridPagesService.Contract)));
        }

        private static void Harden(HttpContext context, int maxAgeSeconds)
        {
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["Cache-Control"] = "public, max-age=" + maxAgeSeconds.ToString(CultureInfo.InvariantCulture);
        }

        private static async Task WriteHtml(HttpContext context, string html, bool builtInLayout, int maxAgeSeconds, string path)
        {
            Harden(context, maxAgeSeconds);
            if (builtInLayout)
                context.Response.Headers["Content-Security-Policy"] = PageLayout.ContentSecurityPolicy;

            // The sign-in line (ADR 0051, the note of 2026-12-15): only while the user server says the sign-in page is on, only in the built-in layout (a document an operator wrote whole is theirs), and only a request that
            // carries a cookie costs a session check. With the switch off, nothing here changes a byte or a header.
            AccountBar bar = builtInLayout ? AccountBar.Of(context) : null;
            AccountBarState state = bar == null ? null : await bar.StateAsync(context, path);
            if (state != null)
            {
                html = PageLayout.WithAccountBar(html, state.Html);
                AccountBar.VaryOnCookie(context);
                if (state.SignedIn)
                {
                    // A page that names a resident and holds the sign-out form is never kept by a cache, and has the policy that lets that form post to this site.
                    PageSecurity.Harden(context);
                }
            }

            // Routing also sends /terms/ to the terms page, one level further down than the page's relative links assume.
            if (builtInLayout)
                html = PageLayout.Reroot(html, SessionEndpoints.Up(context.Request.Path.Value ?? path));

            byte[] bytes = new UTF8Encoding(false).GetBytes(html);
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.ContentLength = bytes.Length;
            await context.Response.Body.WriteAsync(bytes, context.RequestAborted);
        }

        internal sealed record ServiceReply(string Service, int Contract);
    }
}
