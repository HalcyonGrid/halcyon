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
    /// <item>The form (stage 2, ADR 4.3 and 4.4) takes the first name, the last name (which may be left empty: a single-name account), the password and the password again. A post that passes every check and whose two
    /// passwords agree is sent to the account service's <c>signup/create</c> with the browser's address; the answer is one of a fixed list of words and each has one sentence. A refusal shows the form again with a fresh
    /// token; a failure to get an answer is one <c>503</c> sentence that never says why. The names are not filled in again and the password never is.</item>
    /// </list>
    /// No script, no query string read, and nothing a visitor typed is ever echoed or logged.
    /// </summary>
    internal static class SignUpEndpoints
    {
        public const string Path = "/signup";
        public const string FormName = "signup";
        public const string FieldName = "form_token";
        public const string ClosedSentence = "Sign-up is closed.";
        public const string UnavailableSentence = "Sign-up is not available right now. Try again later.";
        public const string BusySentence = "Sign-up is busy. Try again later.";
        public const string NameUnavailableSentence = "That name is not available.";
        public const string FirstNameSentence = "The first name must be 1 to 32 letters, marks or digits, with no space or dot.";
        public const string LastNameSentence = "The last name must be 1 to 32 letters, marks or digits with no space, or left empty.";
        public const string PasswordSentence = "The password must be 8 to 128 characters, with no control character.";
        public const string MismatchSentence = "The two passwords are not the same.";
        public const string CodeSentence = "That invitation code is not valid.";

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
                    await Post(context, settings, client, tokens, cookieName, secure);
                    return;
                }

                SignUpOptions options = tokens == null ? SignUpOptions.Closed : await client.GetSignUpOptionsAsync(Address(context, settings), context.RequestAborted);
                if (options.Modes.Count == 0)
                {
                    await WritePage(context, StatusCodes.Status200OK, settings, "<p>" + ClosedSentence + "</p>");
                    return;
                }

                await WriteForm(context, settings, tokens, cookieName, secure, StatusCodes.Status200OK, null, options);
            });
        }

        private static async Task Post(HttpContext context, GridPagesSettings settings, AccountServiceClient client, FormTokens tokens, string cookieName, bool secure)
        {
            IFormCollection form = null;
            if (tokens == null || !FromThisSite(context, settings) || (form = await FormWithTheToken(context, tokens, cookieName)) == null)
            {
                await WritePage(context, StatusCodes.Status400BadRequest, settings, "<p>" + FormRefusal.Sentence + "</p>");
                return;
            }

            // A field sent twice is not a form this page made: the same plain refusal, and nobody is asked.
            if (Fields.Any(name => form[name].Count > 1))
            {
                await WritePage(context, StatusCodes.Status400BadRequest, settings, "<p>" + FormRefusal.Sentence + "</p>");
                return;
            }

            string password = form["password"].ToString();
            if (!String.Equals(password, form["password2"].ToString(), StringComparison.Ordinal))
            {
                await Redisplay(context, settings, client, tokens, cookieName, secure, MismatchSentence);
                return;
            }

            SignUpCreateAnswer answer = await client.CreateAccountAsync(Address(context, settings), form["first"].ToString(), form["last"].ToString(), password, form["code"].ToString(), context.RequestAborted);
            switch (answer.Outcome)
            {
                case "created":
                    await WritePage(context, StatusCodes.Status200OK, settings,
                        "<p>The account <strong>" + PageLayout.Encode(answer.Name) + "</strong> is made. Open your viewer and log in with that name and the password you chose.</p>");
                    return;
                case "closed":
                    await WritePage(context, StatusCodes.Status200OK, settings, "<p>" + ClosedSentence + "</p>");
                    return;
                case "busy":
                    await Redisplay(context, settings, client, tokens, cookieName, secure, BusySentence);
                    return;
                case "name_unavailable":
                    await Redisplay(context, settings, client, tokens, cookieName, secure, NameUnavailableSentence);
                    return;
                case "bad_first_name":
                    await Redisplay(context, settings, client, tokens, cookieName, secure, FirstNameSentence);
                    return;
                case "bad_last_name":
                    await Redisplay(context, settings, client, tokens, cookieName, secure, LastNameSentence);
                    return;
                case "bad_password":
                    await Redisplay(context, settings, client, tokens, cookieName, secure, PasswordSentence);
                    return;
                case "bad_code":
                    await Redisplay(context, settings, client, tokens, cookieName, secure, CodeSentence);
                    return;
                default:
                    // Any failure to get an answer, whatever the cause: one sentence, and the cause is not said.
                    await WritePage(context, StatusCodes.Status503ServiceUnavailable, settings, "<p>" + UnavailableSentence + "</p>");
                    return;
            }
        }

        private static readonly string[] Fields = { FieldName, "code", "first", "last", "password", "password2" };

        /// <summary>
        /// The form again after a refusal that was decided: what the service says is in force now decides whether it asks for a code (the form does not remember it: a mode may have changed since the page was made), and
        /// when nothing is in force any more, the closed page. Nothing that was typed is filled in again.
        /// </summary>
        private static async Task Redisplay(HttpContext context, GridPagesSettings settings, AccountServiceClient client, FormTokens tokens, string cookieName, bool secure, string sentence)
        {
            SignUpOptions options = await client.GetSignUpOptionsAsync(Address(context, settings), context.RequestAborted);
            if (options.Modes.Count == 0)
            {
                await WritePage(context, StatusCodes.Status200OK, settings, "<p>" + ClosedSentence + "</p>");
                return;
            }

            await WriteForm(context, settings, tokens, cookieName, secure, StatusCodes.Status200OK, sentence, options);
        }

        /// <summary>The form page: a fresh cookie and token, the one sentence (if any) above the fields. The names are not filled in again, and the password never is.</summary>
        private static async Task WriteForm(HttpContext context, GridPagesSettings settings, FormTokens tokens, string cookieName, bool secure, int status, string sentence, SignUpOptions options)
        {
            // A code is asked for when invite is a mode, and required when it is the only way in: with open (or approval, which a code is not needed for) in force the field is there for those who have one.
            bool asksForCode = options.Modes.Contains("invite");
            bool codeRequired = asksForCode && options.Modes.Count == 1;
            string codeField = asksForCode
                ? "<p><label for=\"code\">Invitation code</label><br><input id=\"code\" name=\"code\" type=\"text\"" + (codeRequired ? " required" : String.Empty) + " autocomplete=\"off\" autocapitalize=\"characters\" spellcheck=\"false\"><br>"
                    + "<span class=\"note\">" + (codeRequired ? "You need a code to make an account here." : "If you have a code, enter it.") + " Upper or lower case, with or without dashes.</span></p>\n"
                : String.Empty;
            FormIssue issue = tokens.Issue(FormName);
            context.Response.Headers.Append("Set-Cookie", cookieName + "=" + issue.Cookie + "; path=/; samesite=strict; httponly" + (secure ? "; secure" : String.Empty));
            await WritePage(context, status, settings,
                (sentence == null ? String.Empty : "<p role=\"alert\">" + sentence + "</p>\n")
                + "<form method=\"post\" action=\"signup\">\n"
                + "<input type=\"hidden\" name=\"" + FieldName + "\" value=\"" + issue.Field + "\">\n"
                + codeField
                + "<p><label for=\"first\">First name</label><br><input id=\"first\" name=\"first\" type=\"text\" required autocomplete=\"off\" autocapitalize=\"off\" spellcheck=\"false\"></p>\n"
                + "<p><label for=\"last\">Last name</label><br><input id=\"last\" name=\"last\" type=\"text\" autocomplete=\"off\" autocapitalize=\"off\" spellcheck=\"false\"><br>"
                + "<span class=\"note\">Leave this empty for a single name.</span></p>\n"
                + "<p><label for=\"password\">Password</label><br><input id=\"password\" name=\"password\" type=\"password\" required autocomplete=\"new-password\"><br>"
                + "<span class=\"note\">8 to 128 characters.</span></p>\n"
                + "<p><label for=\"password2\">Password again</label><br><input id=\"password2\" name=\"password2\" type=\"password\" required autocomplete=\"new-password\"></p>\n"
                + "<p><button type=\"submit\">Make my account</button></p>\n"
                + "</form>");
        }

        /// <summary>The posted form when the cookie and the token field go together for this form and this hour; otherwise null.</summary>
        private static async Task<IFormCollection> FormWithTheToken(HttpContext context, FormTokens tokens, string cookieName)
        {
            string cookie = context.Request.Cookies[cookieName];
            if (String.IsNullOrEmpty(cookie))
                return null;

            IFormCollection form;
            try
            {
                form = await context.Request.ReadFormAsync(context.RequestAborted);
            }
            catch (InvalidDataException)
            {
                return null;
            }

            StringValues field = form[FieldName];
            return field.Count == 1 && tokens.Verify(FormName, cookie, field[0]) ? form : null;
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
