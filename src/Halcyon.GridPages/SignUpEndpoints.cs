using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Primitives;

namespace Halcyon.GridPages
{
    /// <summary>The one sentence every refused form post is answered with (ADR 0051 decision 4.6): whatever was wrong, a stranger is told nothing about which check failed, and what was posted is not repeated.</summary>
    internal static class FormRefusal
    {
        public const string Sentence = "That form could not be checked. Open the page again and try once more.";
    }

    /// <summary>
    /// <c>/signup</c> (ADR 0051 decisions 1.2 and 4, brief 123 item C1 stage 1): the page that says what the account service says is open, behind the form token. The host lets <c>GET</c>, <c>HEAD</c> and
    /// <c>POST</c> through with no token (a <see cref="Halcyon.ServiceHost.TokenExemptionMode.PublicForm"/>, so a body is bounded and typed before this code sees it); everything the pages decide is here.
    /// <list type="bullet">
    /// <item>A <c>GET</c> asks the account service which modes are in force. None, or any failure to ask, is the one plain page "Sign-up is closed.", <c>200</c>, no cookie. Otherwise the form page: it sets the
    /// form cookie and holds the form token as a hidden field, and carries the headers of ADR 4.7 (no store, no sniffing, no referrer, no framing, a policy that allows nothing but its own form).</item>
    /// <item>A <c>POST</c> is refused with one <c>400</c> page, setting nothing and asking the account service nothing, unless it came from this site (the <c>Origin</c> is the pages' own, and a
    /// <c>Sec-Fetch-Site</c> that is there says <c>same-origin</c>) and carries the cookie and the one field that go together for this form and this hour. A missing <c>Origin</c> is refused: every browser sends it on a form post.</item>
    /// <item>This stage's form takes no details yet, so a post that passes every check does nothing but say so.</item>
    /// </list>
    /// No script, no query string read, and nothing a visitor typed is ever echoed or logged.
    /// </summary>
    internal static class SignUpEndpoints
    {
        public const string Path = "/signup";
        public const string FormName = "signup";
        public const string FieldName = "form_token";
        public const string ClosedSentence = "Sign-up is closed.";

        private static readonly string[] Methods = { "GET", "HEAD", "POST" };

        private const string Policy = "default-src 'none'; style-src 'unsafe-inline'; img-src data:; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";

        public static void Map(IEndpointRouteBuilder app, GridPagesSettings settings, AccountServiceClient client, FormTokens tokens)
        {
            bool secure = settings.PublicUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            string cookieName = (secure ? "__Host-" : String.Empty) + "halcyon_form";

            app.MapMethods(Path, Methods, async (HttpContext context) =>
            {
                if (HttpMethods.IsHead(context.Request.Method))
                {
                    // The status is 200 whichever page a GET would give; a HEAD asks nobody and sets nothing.
                    Harden(context);
                    context.Response.StatusCode = StatusCodes.Status200OK;
                    context.Response.ContentType = "text/html; charset=utf-8";
                    return;
                }

                if (HttpMethods.IsPost(context.Request.Method))
                {
                    await Post(context, settings, client, tokens, cookieName);
                    return;
                }

                SignUpOptions options = tokens == null ? SignUpOptions.Closed : await client.GetSignUpOptionsAsync(Address(context, settings), context.RequestAborted);
                if (options.Modes.Count == 0)
                {
                    await WritePage(context, StatusCodes.Status200OK, settings, "<p>" + ClosedSentence + "</p>");
                    return;
                }

                FormIssue issue = tokens.Issue(FormName);
                context.Response.Headers.Append("Set-Cookie", cookieName + "=" + issue.Cookie + "; path=/; samesite=strict; httponly" + (secure ? "; secure" : String.Empty));
                await WritePage(context, StatusCodes.Status200OK, settings,
                    "<form method=\"post\" action=\"signup\">\n"
                    + "<input type=\"hidden\" name=\"" + FieldName + "\" value=\"" + issue.Field + "\">\n"
                    + "<p>This form takes no details yet.</p>\n"
                    + "<p><button type=\"submit\">Continue</button></p>\n"
                    + "</form>");
            });
        }

        private static async Task Post(HttpContext context, GridPagesSettings settings, AccountServiceClient client, FormTokens tokens, string cookieName)
        {
            if (tokens == null || !FromThisSite(context, settings) || !(await CarriesTheFormToken(context, tokens, cookieName)))
            {
                await WritePage(context, StatusCodes.Status400BadRequest, settings, "<p>" + FormRefusal.Sentence + "</p>");
                return;
            }

            SignUpOptions options = await client.GetSignUpOptionsAsync(Address(context, settings), context.RequestAborted);
            await WritePage(context, StatusCodes.Status200OK, settings,
                options.Modes.Count == 0 ? "<p>" + ClosedSentence + "</p>" : "<p>This form takes no details yet, so nothing was done.</p>");
        }

        private static async Task<bool> CarriesTheFormToken(HttpContext context, FormTokens tokens, string cookieName)
        {
            string cookie = context.Request.Cookies[cookieName];
            if (String.IsNullOrEmpty(cookie))
                return false;

            Microsoft.AspNetCore.Http.IFormCollection form;
            try
            {
                form = await context.Request.ReadFormAsync(context.RequestAborted);
            }
            catch (InvalidDataException)
            {
                return false;
            }

            StringValues field = form[FieldName];
            return field.Count == 1 && tokens.Verify(FormName, cookie, field[0]);
        }

        /// <summary>
        /// A form post from a page of this site. The <c>Origin</c> must be there and be the pages' own: the address in <c>public_url</c> when it is set, otherwise the host the request was addressed to. A
        /// <c>Sec-Fetch-Site</c> header, where the browser sends one, must say <c>same-origin</c>.
        /// </summary>
        private static bool FromThisSite(HttpContext context, GridPagesSettings settings)
        {
            StringValues fetchSite = context.Request.Headers["Sec-Fetch-Site"];
            if (fetchSite.Count > 0 && !(fetchSite.Count == 1 && String.Equals(fetchSite[0], "same-origin", StringComparison.OrdinalIgnoreCase)))
                return false;

            StringValues origins = context.Request.Headers.Origin;
            if (origins.Count != 1 || !Uri.TryCreate(origins[0], UriKind.Absolute, out Uri origin)
                || (origin.Scheme != Uri.UriSchemeHttp && origin.Scheme != Uri.UriSchemeHttps) || origin.AbsolutePath != "/" || origins[0].EndsWith("/", StringComparison.Ordinal))
            {
                return false;
            }

            if (settings.PublicUrl.Length > 0)
            {
                return Uri.TryCreate(settings.PublicUrl, UriKind.Absolute, out Uri own)
                    && String.Equals(own.Scheme, origin.Scheme, StringComparison.OrdinalIgnoreCase)
                    && String.Equals(own.Authority, origin.Authority, StringComparison.OrdinalIgnoreCase);
            }

            return Uri.TryCreate(origin.Scheme + "://" + context.Request.Host.Value, UriKind.Absolute, out Uri addressed)
                && String.Equals(addressed.Authority, origin.Authority, StringComparison.OrdinalIgnoreCase);
        }

        private static string Address(HttpContext context, GridPagesSettings settings)
        {
            return ClientAddress.Of(context.Connection.RemoteIpAddress, context.Request.Headers[Halcyon.Framework.ForwardedAddress.HeaderName].ToArray(), settings.TrustedProxies);
        }

        private static void Harden(HttpContext context)
        {
            IHeaderDictionary headers = context.Response.Headers;
            headers["Cache-Control"] = "no-store";
            headers["X-Content-Type-Options"] = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            headers["X-Frame-Options"] = "DENY";
            headers["Content-Security-Policy"] = Policy;
        }

        private static async Task WritePage(HttpContext context, int status, GridPagesSettings settings, string bodyHtml)
        {
            Harden(context);
            string html = PageLayout.Wrap("Sign up - " + PageDefaults.Name(settings), "<h1>Sign up</h1>\n" + bodyHtml);
            byte[] bytes = new UTF8Encoding(false).GetBytes(html);
            context.Response.StatusCode = status;
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.ContentLength = bytes.Length;
            await context.Response.Body.WriteAsync(bytes, context.RequestAborted);
        }
    }
}
