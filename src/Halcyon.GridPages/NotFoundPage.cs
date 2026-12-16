using System;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace Halcyon.GridPages
{
    /// <summary>
    /// The answer to a request that matches no route of the pages (the host's <c>AnswerUnknownPaths</c>, owner decision of 2026-12-16: a <c>404</c> for every unknown page or file). A browser asks for
    /// <c>/favicon.ico</c>, <c>/robots.txt</c> or a mistyped address; it gets a plain page in the layout of the other pages, and nothing about the request is repeated in it: no path, no query, no header, so there is
    /// nothing to encode and nothing for a stranger to plant. It carries the pages' security headers (<see cref="PageSecurity.Harden"/>) and may be kept by a cache for a minute, the same for everyone. Nothing is logged for it.
    /// </summary>
    internal static class NotFoundPage
    {
        /// <summary>How long a cache may keep the answer: the page is the same for every visitor and every unknown path, and a favicon request repeats on every page load.</summary>
        public const int MaxAgeSeconds = 60;

        private const int MaxLevels = 8;

        public static async Task Write(HttpContext context, GridPagesSettings settings)
        {
            PageSecurity.Harden(context);
            context.Response.Headers["Cache-Control"] = "public, max-age=" + MaxAgeSeconds;

            // The links climb from the path as asked for, but never more than MaxLevels: a made-up path of thousands of slashes must not make the page thousands of times longer than the request.
            string up = SessionEndpoints.Up(context.Request.Path.Value ?? "/");
            if (up.Length > MaxLevels * 3)
                up = up.Substring(0, MaxLevels * 3);

            string html = PageLayout.Wrap("Page not found - " + PageDefaults.Name(settings),
                "<h1>Page not found</h1>\n<p>There is no page at this address. Try one of the pages below.</p>", null, up);
            byte[] bytes = new UTF8Encoding(false).GetBytes(html);
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.ContentLength = bytes.Length;
            await context.Response.Body.WriteAsync(bytes, context.RequestAborted);
        }
    }
}
