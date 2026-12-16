using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.GridPages
{
    /// <summary>
    /// <c>/account/sign-in</c> (ADR 0051, the note of 2026-12-15, brief 123 item C6): a resident signs in from any browser with the account's name and password, and a second step asks a code where the account has two-factor
    /// login. It is a public form like <c>/signup</c> (the host lets <c>GET</c>, <c>HEAD</c> and <c>POST</c> through as a <see cref="Halcyon.ServiceHost.TokenExemptionMode.PublicForm"/>) and follows its rules: the form token
    /// and the site check of decision 4.6, the headers of decision 4.7, no script, nothing a visitor typed echoed, and <b>one sentence</b> for every refusal.
    /// <list type="bullet">
    /// <item>The user server decides everything about the account (its password check is the viewer login's, with the same counters, and the second factor's own limits apply); the pages only carry the words. A wrong name, a
    /// wrong password, a wrong code, a blocked account, a login level that refuses, a throttled try and an account that could not be looked up are one answer, <see cref="RefusedSentence"/>.</item>
    /// <item>The page is on only while the user server says so (<c>session/options</c>). Off, or any failure to ask, is the plain page "Signing in on this page is closed.", <c>200</c>, no cookie, as sign-up's closed page is.</item>
    /// <item>The second step is a second form carrying a <b>step</b> the user server made: single use, short-lived, never holding a password. The pages keep nothing.</item>
    /// <item>A good sign-in sets exactly one cookie, <c>__Host-halcyon_session</c> on an https grid and <c>halcyon_session</c> on a plain-http one, as <see cref="SessionCookie.PageHeader"/> makes it, and answers <c>303</c> to the page asked for. That page is a hidden field the form carries and is always one
    /// of the pages' own <c>GET</c> pages (<see cref="AccountBar.ReturnPath"/>): the one exception to decision 4.7's "no query string is read" is the optional <c>next</c> of a <c>GET</c> to this form, which is looked up in that list
    /// and never printed, redirected to or kept as the visitor wrote it.</item>
    /// <item>A visitor that already has a good session of either kind is taken straight to the page asked for.</item>
    /// </list>
    /// </summary>
    internal static class SignInEndpoints
    {
        public const string Path = "/account/sign-in";
        public const string FormName = "sign-in";
        public const string ClosedSentence = "Signing in on this page is closed.";
        public const string RefusedSentence = "That name, password or code cannot be used.";
        public const string UnavailableSentence = "Signing in is not available right now. Try again later.";

        /// <summary>The longest name part, password and code the form takes (the user server's own bounds): a field past it is refused here, with the one sentence, and the user server is not asked.</summary>
        public const int NameBound = 64;

        public const int PasswordBound = 256;

        public const int CodeBound = 64;

        private const string NextField = "next";
        private const string StepField = "step";

        private static readonly string[] Methods = { "GET", "HEAD", "POST" };

        public static void Map(IEndpointRouteBuilder app, GridPagesSettings settings, AccountServiceClient client, FormTokens tokens, UnknownSessions unknown)
        {
            bool secure = SessionCookie.IsSecure(settings);
            bool formSecure = settings.PublicUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            string cookieName = (formSecure ? "__Host-" : String.Empty) + "halcyon_form";

            app.MapMethods(Path, Methods, async (HttpContext context) =>
            {
                if (HttpMethods.IsHead(context.Request.Method))
                {
                    PageSecurity.Harden(context);
                    context.Response.StatusCode = StatusCodes.Status200OK;
                    context.Response.ContentType = "text/html; charset=utf-8";
                    return;
                }

                if (HttpMethods.IsPost(context.Request.Method))
                {
                    await Post(context, settings, client, tokens, cookieName, formSecure, secure);
                    return;
                }

                AccountBar bar = AccountBar.Of(context);
                if (tokens == null || bar == null || !await bar.SignInIsOnAsync(context.RequestAborted))
                {
                    await WritePage(context, StatusCodes.Status200OK, settings, "<p>" + ClosedSentence + "</p>");
                    return;
                }

                // Read for one thing only: which of the pages' own pages to come back to. Never printed, never kept as written.
                string next = AccountBar.ReturnPath(context.Request.Query[NextField].Count == 1 ? context.Request.Query[NextField][0] : null);

                // A visitor who is signed in already (a page-made session or the viewer's) has nothing to type.
                string session = SessionCookie.FromRequest(context);
                if (session != null && (await SessionEndpoints.Check(session, client, unknown, context.RequestAborted)).Outcome == "ok")
                {
                    Redirect(context, next);
                    return;
                }

                await WriteForm(context, settings, tokens, cookieName, formSecure, next, null);
            });
        }

        private static async Task Post(HttpContext context, GridPagesSettings settings, AccountServiceClient client, FormTokens tokens, string cookieName, bool formSecure, bool secure)
        {
            IFormCollection form = await SignUpEndpoints.AdmitTheForm(context, settings, tokens, cookieName, FormName, "sign-in", Union());
            if (form == null)
            {
                await WritePage(context, StatusCodes.Status400BadRequest, settings, "<p>" + FormRefusal.Sentence + "</p>");
                return;
            }

            string next = AccountBar.ReturnPath(form[NextField].Count == 1 ? form[NextField][0] : null);
            string address = PageSecurity.Address(context, settings);

            // The browser that was given the form: the form cookie was checked with the token, and it is the same cookie all through the chain (the second form reuses it), so a step that the user server keeps for its binding can be taken
            // back only by a post that carries it (review L3 of item C6).
            string formCookie = context.Request.Cookies[cookieName];
            string bind = Binding(formCookie);

            // A value no resident could have typed is refused here, as any wrong one is, and the user server is not asked (review M1 of item C6).
            bool secondStep = form.ContainsKey(StepField);
            if (secondStep ? form["code"].ToString().Length > CodeBound
                : form["first"].ToString().Length == 0 || form["first"].ToString().Length > NameBound || form["last"].ToString().Length > NameBound || form["password"].ToString().Length > PasswordBound)
            {
                await WriteForm(context, settings, tokens, cookieName, formSecure, next, RefusedSentence);
                return;
            }

            SignInAnswer answer;
            string step = null;
            if (secondStep)
            {
                // The second step: a step and a code, nothing else. Every other field of the first form is not part of it.
                step = form[StepField].ToString();
                answer = await client.SignInCodeAsync(address, bind, step, form["code"].ToString(), context.RequestAborted);
            }
            else
            {
                // The first step.
                answer = await client.SignInAsync(address, bind, form["first"].ToString(), form["last"].ToString(), form["password"].ToString(), context.RequestAborted);
            }

            switch (answer.Outcome)
            {
                case "ok":
                    // Exactly one cookie; nothing else on this answer sets one that names a session. The form's own cookie is left to lapse with its token.
                    PageSecurity.Harden(context);
                    context.Response.Headers.Append("Set-Cookie", SessionCookie.PageHeader(answer.Session, formSecure, secure));
                    context.Response.StatusCode = StatusCodes.Status303SeeOther;
                    context.Response.Headers.Location = AccountBar.RedirectTo(next);
                    context.Response.ContentLength = 0;
                    return;
                case "second_factor":
                    await WriteCodeForm(context, settings, tokens, formCookie, next, answer.Step, step == null ? null : RefusedSentence);
                    return;
                case "refused":
                    await WriteForm(context, settings, tokens, cookieName, formSecure, next, RefusedSentence);
                    return;
                case "closed":
                    await WritePage(context, StatusCodes.Status200OK, settings, "<p>" + ClosedSentence + "</p>");
                    return;
                default:
                    await WritePage(context, StatusCodes.Status503ServiceUnavailable, settings, "<p>" + UnavailableSentence + "</p>");
                    return;
            }
        }

        /// <summary>
        /// What the user server keeps with a step to know the browser again: the SHA-256 of the form cookie, in 64 lower-case hex digits, under a name of its own. The form cookie is 32 random bytes that only that browser holds
        /// (<c>HttpOnly</c>, <c>SameSite=Strict</c>), so a step leaked by a proxy log, an extension or a page source cannot be used from another browser, and the hash is no way back to the cookie.
        /// </summary>
        internal static string Binding(string formCookie)
        {
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("halcyon sign-in step binding v1\n" + (formCookie ?? String.Empty))));
        }

        /// <summary>The fields that may come once, whichever step posted.</summary>
        private static string[] Union()
        {
            return new[] { SignUpEndpoints.FieldName, "first", "last", "password", NextField, StepField, "code" };
        }

        private static void Redirect(HttpContext context, string next)
        {
            PageSecurity.Harden(context);
            context.Response.StatusCode = StatusCodes.Status303SeeOther;
            context.Response.Headers.Location = AccountBar.RedirectTo(next);
            context.Response.ContentLength = 0;
        }

        /// <summary>The first form: a fresh cookie and token, the one sentence (if any) above the fields. Nothing that was typed is filled in again, and the password never is.</summary>
        private static async Task WriteForm(HttpContext context, GridPagesSettings settings, FormTokens tokens, string cookieName, bool formSecure, string next, string sentence)
        {
            FormIssue issue = tokens.Issue(FormName);
            context.Response.Headers.Append("Set-Cookie", SignUpEndpoints.CookieValue(cookieName, issue.Cookie, formSecure));
            await WritePage(context, StatusCodes.Status200OK, settings,
                (sentence == null ? String.Empty : "<p role=\"alert\">" + sentence + "</p>\n")
                + "<p>Sign in with the name and password of your account. Type your password only here, on a page whose address in the browser is this grid's own, and never on anything you are shown inside the virtual world.</p>\n"
                + "<form method=\"post\" action=\"sign-in\">\n"
                + Hidden(SignUpEndpoints.FieldName, issue.Field) + Hidden(NextField, next)
                + "<p><label for=\"first\">First name</label><br><input id=\"first\" name=\"first\" type=\"text\" required autocomplete=\"username\" autocapitalize=\"off\" spellcheck=\"false\"></p>\n"
                + "<p><label for=\"last\">Last name</label><br><input id=\"last\" name=\"last\" type=\"text\" autocomplete=\"off\" autocapitalize=\"off\" spellcheck=\"false\"><br>"
                + "<span class=\"note\">Leave this empty for a single name.</span></p>\n"
                + "<p><label for=\"password\">Password</label><br><input id=\"password\" name=\"password\" type=\"password\" required autocomplete=\"current-password\"></p>\n"
                + "<p><button type=\"submit\">Sign in</button></p>\n"
                + "</form>\n"
                + "<p class=\"note\">Forgot your password? <a href=\"password-reset\">Ask for a reset</a>.</p>");
        }

        /// <summary>
        /// The second form: the step the user server made (the password is not in it), a fresh token for the <b>same</b> form cookie the browser holds (no new cookie: the step is bound to that cookie, so the form that carries it must
        /// be posted with it), and the code or recovery code.
        /// </summary>
        private static async Task WriteCodeForm(HttpContext context, GridPagesSettings settings, FormTokens tokens, string formCookie, string next, string step, string sentence)
        {
            FormIssue issue = new FormIssue(formCookie, tokens.FieldFor(FormName, formCookie));
            await WritePage(context, StatusCodes.Status200OK, settings,
                (sentence == null ? String.Empty : "<p role=\"alert\">" + sentence + "</p>\n")
                + "<p>Your account asks for a second step. Type the code your authenticator app shows, or one of your recovery codes.</p>\n"
                + "<form method=\"post\" action=\"sign-in\">\n"
                + Hidden(SignUpEndpoints.FieldName, issue.Field) + Hidden(NextField, next) + Hidden(StepField, step)
                + "<p><label for=\"code\">Code</label><br><input id=\"code\" name=\"code\" type=\"text\" required autocomplete=\"one-time-code\" autocapitalize=\"characters\" spellcheck=\"false\"><br>"
                + "<span class=\"note\">Six digits, or a recovery code with or without dashes.</span></p>\n"
                + "<p><button type=\"submit\">Sign in</button></p>\n"
                + "</form>\n"
                + "<p class=\"note\">The step lasts a few minutes. If it runs out, <a href=\"sign-in\">start again</a>.</p>");
        }

        private static string Hidden(string name, string value)
        {
            return "<input type=\"hidden\" name=\"" + name + "\" value=\"" + PageLayout.Encode(value) + "\">\n";
        }

        private static async Task WritePage(HttpContext context, int status, GridPagesSettings settings, string bodyHtml)
        {
            PageSecurity.Harden(context);
            string html = PageLayout.Wrap("Sign in - " + PageDefaults.Name(settings), "<h1>Sign in</h1>\n" + bodyHtml);
            byte[] bytes = new UTF8Encoding(false).GetBytes(html);
            context.Response.StatusCode = status;
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.ContentLength = bytes.Length;
            await context.Response.Body.WriteAsync(bytes, context.RequestAborted);
        }
    }
}
