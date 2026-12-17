using System;
using System.Linq;
using System.Net;
using System.Text;

namespace Halcyon.GridPages
{
    /// <summary>
    /// The built-in page layout: one small inline stylesheet (light and dark by <c>prefers-color-scheme</c>), no script, no external font, image or
    /// stylesheet, because the viewer's embedded browser is old and a page that needs more is a page that may not draw (brief 39 H4). Links between
    /// the pages are relative, so they work wherever a proxy serves the process (at the root or under a path).
    /// </summary>
    internal static class PageLayout
    {
        /// <summary>The policy sent with a page that uses this layout: nothing may load, only the inline style applies. A full document an operator wrote is served without it.</summary>
        public const string ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; img-src data:";

        private const string Style =
            ":root{color-scheme:light dark}" +
            "body{margin:0;font:16px/1.5 system-ui,sans-serif;background:#fff;color:#1b1b1b}" +
            "main{max-width:42rem;margin:0 auto;padding:1.5rem 1rem}" +
            "h1{font-size:1.6rem;margin:0 0 1rem}" +
            "a{color:#0b5cad}" +
            "nav{border-top:1px solid #ccc;margin-top:2rem;padding-top:.75rem;font-size:.9rem}" +
            "nav a{margin-right:1rem}" +
            "table{border-collapse:collapse}th,td{text-align:left;padding:.25rem .75rem .25rem 0}" +
            ".notice{border:2px solid #b36b00;padding:.5rem .75rem;background:#fff4e0}" +
            ".note{font-size:.9rem;color:#555}" +
            ".up{color:#1a7f37}.degraded{color:#9a6700}.down{color:#cf222e}" +
            "@media (prefers-color-scheme:dark){body{background:#121212;color:#e6e6e6}a{color:#6cb6ff}nav{border-color:#444}" +
            ".notice{background:#3a2a10;border-color:#d29922}.note{color:#aaa}.up{color:#3fb950}.degraded{color:#d29922}.down{color:#ff7b72}}";

        /// <summary>
        /// The way up from a request's path, as asked, to the pages' root: nothing for <c>/account</c>, <c>../</c> for <c>/account/password</c> and for <c>/terms/</c> (a trailing slash is one level further down, which routing
        /// ignores and a relative link does not), <c>../../</c> for <c>/account/invites/revoke</c>. The one rule for the depth of a page: every relative link and redirect the pages write is this in front of a target written
        /// from the root (<c>account/sign-in</c>), so that it is right for the page's own depth whether or not the address ended in a slash. Only <c>../</c> repeated, never text from a request.
        /// </summary>
        public static string Up(string path)
        {
            return String.Concat(System.Linq.Enumerable.Repeat("../", Math.Max(0, (path ?? "/").Count(c => c == '/') - 1)));
        }

        /// <summary><see cref="Up"/> for the path this request asked for.</summary>
        public static string UpFrom(Microsoft.AspNetCore.Http.HttpContext context)
        {
            return Up(context.Request.Path.Value);
        }

        /// <summary>
        /// A whole page of the built-in layout for the request, with every relative link and form target (the layout's own and the body's, which are written from the pages' root, <c>account/sign-in</c> and not
        /// <c>sign-in</c>) made right for the depth of the path as asked: <see cref="Wrap"/> then <see cref="Reroot"/>. A target that already climbs (<c>../</c>) is left as it is, so a body that worked out its own climb for
        /// this request (<see cref="UpFrom"/>) is not climbed twice.
        /// </summary>
        public static string Document(Microsoft.AspNetCore.Http.HttpContext context, string title, string bodyHtml, string accountBarHtml = null)
        {
            return Reroot(Wrap(title, bodyHtml, accountBarHtml), UpFrom(context));
        }

        /// <summary>Text as HTML text or an attribute value: every character that could start markup is an entity.</summary>
        public static string Encode(string text)
        {
            return WebUtility.HtmlEncode(text ?? String.Empty);
        }

        /// <summary>
        /// A whole document around a fragment, with the links to the other pages. <paramref name="bodyHtml"/> is trusted markup (built here, or the operator's). <paramref name="root"/> is the way up from the page's
        /// own path to the pages' root (<c>../</c> for a page one level down, see <c>SessionEndpoints.Up</c>), put in front of each link: the links are relative so that they work wherever a proxy serves the process, and
        /// a page that is not at the root (or that was asked for with a trailing slash) needs it. Only <c>../</c> repeated, never text from a request.
        /// </summary>
        public static string Wrap(string title, string bodyHtml, string accountBarHtml = null, string root = "")
        {
            StringBuilder page = new StringBuilder();
            page.Append("<!doctype html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n");
            page.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
            page.Append("<title>").Append(Encode(title)).Append("</title>\n<style>").Append(Style).Append("</style>\n</head>\n<body>\n<main>\n");
            if (accountBarHtml != null)
                page.Append(accountBarHtml).Append('\n');
            page.Append(bodyHtml);
            page.Append("\n<nav><a href=\"").Append(root).Append("splash\">Welcome</a><a href=\"").Append(root).Append("terms\">Terms</a><a href=\"").Append(root).Append("about\">About</a><a href=\"")
                .Append(root).Append("help\">Help</a><a href=\"").Append(root).Append("status\">Status</a><a href=\"").Append(root).Append("destinations\">Destinations</a></nav>\n</main>\n</body>\n</html>\n");
            return page.ToString();
        }

        // A link or a form target of the built-in layout that is relative to the pages' root: not an address with a scheme, not rooted, not a fragment, not already climbing.
        private static readonly System.Text.RegularExpressions.Regex RelativeTarget = new System.Text.RegularExpressions.Regex(
            "((?:href|action)=\")(?![a-zA-Z][a-zA-Z0-9+.\\-]*:|/|#|\\.\\./|\")", System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>
        /// A page of the built-in layout that was asked for with a trailing slash (<c>/terms/</c>, which routing sends to <c>/terms</c>) is one level further down than the links in it assume: every relative link and form target
        /// climbs <paramref name="root"/> (<c>../</c>, see <c>SessionEndpoints.Up</c>) first, so that <c>terms</c> still leads to <c>/terms</c> and not to <c>/terms/terms</c>. Nothing else of the page changes.
        /// </summary>
        public static string Reroot(string html, string root)
        {
            return String.IsNullOrEmpty(root) ? html : RelativeTarget.Replace(html, match => match.Groups[1].Value + root);
        }

        /// <summary>The sign-in line inserted at the top of a page that <see cref="Wrap"/> made (a cached one): after the first <c>&lt;main&gt;</c>. A page that has none is returned as it is.</summary>
        public static string WithAccountBar(string html, string accountBarHtml)
        {
            const string Marker = "<main>\n";
            int at = accountBarHtml == null ? -1 : html.IndexOf(Marker, StringComparison.Ordinal);
            return at < 0 ? html : html.Insert(at + Marker.Length, accountBarHtml + "\n");
        }

        /// <summary>True for a document the operator wrote whole: after any space or byte order mark it starts with a doctype or an <c>html</c> element.</summary>
        public static bool IsFullDocument(string text)
        {
            string start = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            return start.StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase) || start.StartsWith("<html", StringComparison.OrdinalIgnoreCase);
        }
    }
}
