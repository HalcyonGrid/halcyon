using System;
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
    /// <summary>
    /// The viewer's browser session, from the pages' side (ADR 0051 decisions 10 and 11, brief 123 item C4 stage 2). Three paths, each a <see cref="Halcyon.ServiceHost.TokenExemptionMode.Session"/> route of the host:
    /// <list type="bullet">
    /// <item><c>POST /session</c>: what the viewer posts after a login. The body is the <c>openid_token</c> as the login answer gave it (<c>token=</c> and 43 characters), with the form content type, from the viewer's
    /// own HTTP stack: no <c>Origin</c> and no <c>Sec-Fetch-*</c> header (a post that has either is a browser's and is refused, <see cref="FromABrowser"/>), no form token. The pages take the token to the account service, which reads and deletes it in one step, and answer with <b>exactly one</b>
    /// <c>Set-Cookie</c> (<see cref="SessionCookie.Header"/>). A token that cannot be used is a <c>400</c> with no cookie and no body; an account service that cannot be asked is a <c>503</c> the same way. A browser that opens the address
    /// is told to use the viewer.</item>
    /// <item><c>GET /account</c>: the first page. With a session the resident's name and the way to sign out of this browser; with none, whatever the reason (no cookie, a cookie of the wrong shape, one the account service does
    /// not know, an account service that cannot be asked), the plain page that says to open it in the viewer: <c>200</c>, never an error, never a form that asks for a password, the same bytes for every one of those.</item>
    /// <item><c>POST /account/sign-out</c>: the one change that asks for no password. It does nothing unless the post came from this site (the origin check of decision 4.6) <b>and</b> carries the session's anti-forgery value
    /// (decision 11.2), which only the page of that session holds. A <c>GET</c> to the address changes nothing and sends the visitor to <c>/account</c>.</item>
    /// </list>
    /// The pages keep no state (decision 17): every page asks the account service, except that a cookie the service has just said it does not know is remembered for one second by <see cref="UnknownSessions"/> so that a flood
    /// of one made-up cookie costs one call a second. No script, no query string read, and nothing a visitor typed is ever echoed.
    /// </summary>
    internal static class SessionEndpoints
    {
        public const string SessionPath = "/session";
        public const string AccountPath = "/account";
        public const string SignOutPath = "/account/sign-out";

        private static readonly string[] AllMethods = { "GET", "HEAD", "POST" };
        private static readonly string[] PageMethods = { "GET", "HEAD" };

        /// <summary>The words of the plain page: no word of it depends on why the visitor has no session.</summary>
        private const string PlainSentence = "<p>This page is for residents who are signed in. Log in to the grid with your viewer and open this page in the viewer's built-in browser.</p>";

        public static void Map(IEndpointRouteBuilder app, GridPagesSettings settings, AccountServiceClient client, UnknownSessions unknown)
        {
            bool secure = SessionCookie.IsSecure(settings);

            app.MapMethods(SessionPath, AllMethods, async (HttpContext context) =>
            {
                if (HttpMethods.IsHead(context.Request.Method))
                {
                    Head(context);
                    return;
                }

                if (HttpMethods.IsPost(context.Request.Method))
                {
                    await Exchange(context, settings, client, secure);
                    return;
                }

                await WritePage(context, StatusCodes.Status200OK, settings, "Sign in", "<h1>Sign in</h1>\n" + PlainSentence);
            });

            app.MapMethods(AccountPath, PageMethods, async (HttpContext context) =>
            {
                if (HttpMethods.IsHead(context.Request.Method))
                {
                    Head(context);
                    return;
                }

                string session = SessionCookie.FromRequest(context);
                SessionCheckAnswer who = session == null ? SessionCheckAnswer.NoSession : await Check(session, client, unknown, context.RequestAborted);
                if (who.Outcome != "ok")
                {
                    await WritePlain(context, settings);
                    return;
                }

                await WritePage(context, StatusCodes.Status200OK, settings, "Your account",
                    await AccountEndpoints.Body(client, session, who, String.Empty, null, false, context.RequestAborted));
            });

            AccountEndpoints.Map(app, settings, client, unknown, secure);
            TwoFactorEndpoints.Map(app, settings, client, unknown);

            app.MapMethods(SignOutPath, AllMethods, async (HttpContext context) =>
            {
                if (!HttpMethods.IsPost(context.Request.Method))
                {
                    // A link to this address changes nothing: it goes to the account page, which shows whatever the visitor may see.
                    Harden(context);
                    context.Response.StatusCode = StatusCodes.Status303SeeOther;
                    context.Response.Headers.Location = "../account";
                    context.Response.ContentLength = 0;
                    return;
                }

                await SignOut(context, settings, client, unknown, secure);
            });
        }

        /// <summary>The way up from a page's path to the root of the pages, as relative links need it: nothing for <c>/account</c>, <c>../</c> for <c>/account/password</c>, <c>../../</c> for <c>/account/invites/revoke</c>.</summary>
        internal static string Up(string path)
        {
            return String.Concat(Enumerable.Repeat("../", path.Count(c => c == '/') - 1));
        }

        private static void Head(HttpContext context)
        {
            Harden(context);
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "text/html; charset=utf-8";
        }

        /// <summary>One question to the account service about a cookie of the right shape, unless this very cookie was answered "no session" a moment ago. Only "no session" is remembered, never "could not ask".</summary>
        internal static async Task<SessionCheckAnswer> Check(string session, AccountServiceClient client, UnknownSessions unknown, System.Threading.CancellationToken cancel)
        {
            if (unknown.IsUnknown(session))
                return SessionCheckAnswer.NoSession;

            SessionCheckAnswer answer = await client.CheckSessionAsync(session, cancel);
            if (answer.Outcome == "no_session")
                unknown.Remember(session);
            return answer;
        }

        private static async Task Exchange(HttpContext context, GridPagesSettings settings, AccountServiceClient client, bool secure)
        {
            // The viewer's own post carries none of these; a browser's always carries Origin and, in any current one, Sec-Fetch-*. A page of another site that posts a token it holds would sign the visitor in as its
            // owner (review M1 of item C4), so such a post is refused before the body is read and costs the account service nothing. Cookie and Referer are not asked: the viewer's HTTP library may send either.
            if (FromABrowser(context))
            {
                await Empty(context, StatusCodes.Status400BadRequest);
                return;
            }

            string token = await TokenOf(context);
            if (token == null || !client.Configured)
            {
                await Empty(context, StatusCodes.Status400BadRequest);
                return;
            }

            SessionExchangeAnswer answer = await client.ExchangeSessionAsync(token, PageSecurity.Address(context, settings), context.RequestAborted);
            switch (answer.Outcome)
            {
                case "ok":
                    // The one header the viewer reads. Nothing else on this answer sets a cookie.
                    Harden(context);
                    context.Response.Headers.Append("Set-Cookie", SessionCookie.Header(answer.Session, secure));
                    context.Response.StatusCode = StatusCodes.Status200OK;
                    context.Response.ContentLength = 0;
                    return;
                case "refused":
                    await Empty(context, StatusCodes.Status400BadRequest);
                    return;
                default:
                    await Empty(context, StatusCodes.Status503ServiceUnavailable);
                    return;
            }
        }

        /// <summary>Whether the request carries <c>Origin</c> or any <c>Sec-Fetch-*</c> header: the marks of a browser, which the viewer's token post never has.</summary>
        internal static bool FromABrowser(HttpContext context)
        {
            IHeaderDictionary headers = context.Request.Headers;
            if (headers.ContainsKey("Origin"))
                return true;
            foreach (string name in headers.Keys)
            {
                if (name.StartsWith("Sec-Fetch-", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>The 43 characters after <c>token=</c>, when the body is exactly that and nothing else; otherwise null.</summary>
        private static async Task<string> TokenOf(HttpContext context)
        {
            IFormCollection form;
            try
            {
                form = await context.Request.ReadFormAsync(context.RequestAborted);
            }
            catch (InvalidDataException)
            {
                return null;
            }

            StringValues token = form["token"];
            return form.Count == 1 && token.Count == 1 && SessionCookie.LooksLikeValue(token[0]) ? token[0] : null;
        }

        private static async Task SignOut(HttpContext context, GridPagesSettings settings, AccountServiceClient client, UnknownSessions unknown, bool secure)
        {
            // The origin first: a post from another site, or from nobody, costs nobody a question.
            if (!PageSecurity.FromThisSite(context, settings, "sign-out"))
            {
                await WritePage(context, StatusCodes.Status400BadRequest, settings, "Your account", "<h1>Your account</h1>\n<p>" + FormRefusal.Sentence + "</p>");
                return;
            }

            string session = SessionCookie.FromRequest(context);
            SessionCheckAnswer who = session == null ? SessionCheckAnswer.NoSession : await Check(session, client, unknown, context.RequestAborted);
            if (who.Outcome != "ok")
            {
                // No session: nothing to end, and the visitor is told what any visitor with no session is told.
                await WritePlain(context, settings);
                return;
            }

            IFormCollection form = null;
            try
            {
                form = await context.Request.ReadFormAsync(context.RequestAborted);
            }
            catch (InvalidDataException)
            {
            }

            StringValues field = form == null ? default : form[SessionCookie.AntiForgeryField];
            bool rightValue = form != null && field.Count == 1 && SessionCookie.FixedTimeEquals(field[0], who.AntiForgery);
            if (!rightValue || form.Count != 1)
            {
                // The sign-out form holds the anti-forgery field and nothing else: anything more is not the form this page made.
                PageSecurity.Refused(settings, "sign-out", form == null ? "form_unreadable" : rightValue ? "field_sent_twice" : "anti_forgery_mismatch");
                await WritePage(context, StatusCodes.Status400BadRequest, settings, "Your account", "<h1>Your account</h1>\n<p>" + FormRefusal.Sentence + "</p>");
                return;
            }

            if (!await client.EndSessionAsync(session, context.RequestAborted))
            {
                await WritePage(context, StatusCodes.Status503ServiceUnavailable, settings, "Your account", "<h1>Your account</h1>\n<p>You could not be signed out right now. Try again in a moment.</p>");
                return;
            }

            Harden(context);
            SessionCookie.Clear(context, secure);
            context.Response.StatusCode = StatusCodes.Status303SeeOther;
            context.Response.Headers.Location = "../account";
            context.Response.ContentLength = 0;
        }

        /// <summary>
        /// The page of a visitor with no session, the same bytes for every reason there is for it. While the sign-in page is on it points at the form (ADR 0051, the note of 2026-12-15); with it off it is the sentence it always was.
        /// </summary>
        internal static async Task WritePlain(HttpContext context, GridPagesSettings settings)
        {
            AccountBar bar = AccountBar.Of(context);
            string sentence = PlainSentence;
            if (bar != null && await bar.SignInIsOnAsync(context.RequestAborted))
            {
                sentence = "<p>This page is for residents who are signed in. <a href=\"" + Up(context.Request.Path.Value ?? AccountPath) + "account/sign-in?next=" + Uri.EscapeDataString(AccountPath) + "\">Sign in</a> with the name and password of your account.</p>";
            }

            await WritePage(context, StatusCodes.Status200OK, settings, "Your account", "<h1>Your account</h1>\n" + sentence);
        }

        /// <summary>An answer with the headers of the design, no cookie and no body: the viewer reads only the status and the cookie, and a stranger is told nothing.</summary>
        private static Task Empty(HttpContext context, int status)
        {
            Harden(context);
            context.Response.StatusCode = status;
            context.Response.ContentLength = 0;
            return Task.CompletedTask;
        }

        private static void Harden(HttpContext context)
        {
            PageSecurity.Harden(context);
        }

        internal static async Task WritePage(HttpContext context, int status, GridPagesSettings settings, string title, string bodyHtml)
        {
            Harden(context);
            // The layout's links are relative to the page's declared path. Routing also accepts a trailing slash (/account/), which is one level further down: the links climb that one level.
            string asked = context.Request.Path.Value;
            string html = PageLayout.Wrap(title + " - " + PageDefaults.Name(settings), bodyHtml, null, asked != null && asked.Length > 1 && asked.EndsWith('/') ? "../" : String.Empty);
            byte[] bytes = new UTF8Encoding(false).GetBytes(html);
            context.Response.StatusCode = status;
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.ContentLength = bytes.Length;
            await context.Response.Body.WriteAsync(bytes, context.RequestAborted);
        }
    }
}
