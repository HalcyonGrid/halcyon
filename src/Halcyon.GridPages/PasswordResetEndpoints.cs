using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.GridPages
{
    /// <summary>
    /// <c>/password-reset</c> (ADR 0051 decision 9, brief 123 item C3 stage 2): where a resident who was given a reset code by an operator sets a new password. It is a public form like <c>/signup</c> (the host lets <c>GET</c>,
    /// <c>HEAD</c> and <c>POST</c> through as a <see cref="Halcyon.ServiceHost.TokenExemptionMode.PublicForm"/>) and follows its rules: the form token and the site check of ADR 4.6, the headers of ADR 4.7, no script, no
    /// query string read, nothing a visitor typed echoed and one fixed sentence for each kind of refusal.
    /// <list type="bullet">
    /// <item>A <c>GET</c> asks the account service whether the feature is on (stage 1 made no options route: the question is a <c>password-reset/redeem</c> call with no fields, and the route's absence, a <c>404</c>, is "off").
    /// Off, or any failure to ask, is the one plain page "Password reset is closed.", <c>200</c>, no cookie.</item>
    /// <item>A <c>POST</c> that passes the token and site checks, and whose two passwords agree, is sent to <c>password-reset/redeem</c> with the browser's address. <b>The answer is one sentence per class</b>: <c>refused</c> is
    /// "That name and code cannot be used." for every reason there is, an unknown name and a wrong code alike, so the page tells a stranger nothing of whether a name exists; a bad new password names the password rule (decided by
    /// the service from the password alone); busy and a failure to answer are their own sentences, and the cause of a failure is never said. A refusal shows the form again with a fresh token and nothing filled in.</item>
    /// <item>The new password goes to the account service and nowhere else: it is not logged, kept or shown again, and the operator never sees it.</item>
    /// </list>
    /// </summary>
    internal static class PasswordResetEndpoints
    {
        public const string Path = "/password-reset";
        public const string FormName = "password-reset";
        public const string ClosedSentence = "Password reset is closed.";
        public const string RefusedSentence = "That name and code cannot be used.";
        public const string PasswordSentence = "The password must be 8 to 128 characters, with no control character.";
        public const string MismatchSentence = "The two passwords are not the same.";
        public const string BusySentence = "Password reset is busy. Try again later.";
        public const string UnavailableSentence = "Password reset is not available right now. Try again later.";

        private static readonly string[] Methods = { "GET", "HEAD", "POST" };
        private static readonly string[] Fields = { SignUpEndpoints.FieldName, "first", "last", "code", "password", "password2" };

        public static void Map(IEndpointRouteBuilder app, GridPagesSettings settings, AccountServiceClient client, FormTokens tokens)
        {
            bool secure = settings.PublicUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            string cookieName = (secure ? "__Host-" : String.Empty) + "halcyon_form";

            app.MapMethods(Path, Methods, async (HttpContext context) =>
            {
                if (HttpMethods.IsHead(context.Request.Method))
                {
                    // Nobody is asked and nothing is set: the status is 200 whichever page a GET would give.
                    PageSecurity.Harden(context);
                    context.Response.StatusCode = StatusCodes.Status200OK;
                    context.Response.ContentType = "text/html; charset=utf-8";
                    return;
                }

                if (HttpMethods.IsPost(context.Request.Method))
                {
                    await Post(context, settings, client, tokens, cookieName, secure);
                    return;
                }

                if (tokens == null || !await client.PasswordResetIsOnAsync(context.RequestAborted))
                {
                    await WritePage(context, StatusCodes.Status200OK, settings, "<p>" + ClosedSentence + "</p>");
                    return;
                }

                await WriteForm(context, settings, tokens, cookieName, secure, null);
            });
        }

        private static async Task Post(HttpContext context, GridPagesSettings settings, AccountServiceClient client, FormTokens tokens, string cookieName, bool secure)
        {
            IFormCollection form = null;
            if (tokens == null || !PageSecurity.FromThisSite(context, settings) || (form = await SignUpEndpoints.FormWithTheToken(context, tokens, cookieName, FormName)) == null
                || Fields.Any(name => form[name].Count > 1))
            {
                await WritePage(context, StatusCodes.Status400BadRequest, settings, "<p>" + FormRefusal.Sentence + "</p>");
                return;
            }

            string first = form["first"].ToString();
            string last = form["last"].ToString();
            string code = form["code"].ToString();
            string password = form["password"].ToString();

            // Decided here, with nobody asked: a field no real form could hold cannot be a name or a code of anyone, so it gets the sentence of any name and code that cannot be used.
            if (first.Length > SignUpEndpoints.NameBound || last.Length > SignUpEndpoints.NameBound || code.Length > SignUpEndpoints.CodeBound)
            {
                await WriteForm(context, settings, tokens, cookieName, secure, RefusedSentence);
                return;
            }

            if (password.Length > SignUpEndpoints.PasswordBound || form["password2"].ToString().Length > SignUpEndpoints.PasswordBound)
            {
                await WriteForm(context, settings, tokens, cookieName, secure, PasswordSentence);
                return;
            }

            if (!String.Equals(password, form["password2"].ToString(), StringComparison.Ordinal))
            {
                await WriteForm(context, settings, tokens, cookieName, secure, MismatchSentence);
                return;
            }

            PasswordResetAnswer answer = await client.RedeemPasswordResetAsync(PageSecurity.Address(context, settings), first, last, code, password, context.RequestAborted);
            switch (answer.Outcome)
            {
                case "ok":
                    await WritePage(context, StatusCodes.Status200OK, settings,
                        "<p>Your password is changed.</p>\n"
                        + "<p>Open your viewer and log in with your name and the new password. If your account uses two-factor login, you will still be asked for a code.</p>");
                    return;
                case "refused":
                    await WriteForm(context, settings, tokens, cookieName, secure, RefusedSentence);
                    return;
                case "bad_new_password":
                    await WriteForm(context, settings, tokens, cookieName, secure, PasswordSentence);
                    return;
                case "busy":
                    await WriteForm(context, settings, tokens, cookieName, secure, BusySentence);
                    return;
                case "closed":
                    await WritePage(context, StatusCodes.Status200OK, settings, "<p>" + ClosedSentence + "</p>");
                    return;
                default:
                    // Any failure to get an answer, whatever the cause: one sentence, and the cause is not said.
                    await WritePage(context, StatusCodes.Status503ServiceUnavailable, settings, "<p>" + UnavailableSentence + "</p>");
                    return;
            }
        }

        /// <summary>The form page: a fresh cookie and token, the one sentence (if any) above the fields. Nothing that was typed is filled in again, and the password never is.</summary>
        private static async Task WriteForm(HttpContext context, GridPagesSettings settings, FormTokens tokens, string cookieName, bool secure, string sentence)
        {
            FormIssue issue = tokens.Issue(FormName);
            context.Response.Headers.Append("Set-Cookie", SignUpEndpoints.CookieValue(cookieName, issue.Cookie, secure));
            await WritePage(context, StatusCodes.Status200OK, settings,
                (sentence == null ? String.Empty : "<p role=\"alert\">" + sentence + "</p>\n")
                + "<p>To set a new password you need a reset code. Ask the grid's operator for one (the <a href=\"help\">help page</a> says how to reach them). The operator makes the code and never sees the password you choose here.</p>\n"
                + "<form method=\"post\" action=\"password-reset\">\n"
                + "<input type=\"hidden\" name=\"" + SignUpEndpoints.FieldName + "\" value=\"" + issue.Field + "\">\n"
                + "<p><label for=\"first\">First name</label><br><input id=\"first\" name=\"first\" type=\"text\" required autocomplete=\"username\" autocapitalize=\"off\" spellcheck=\"false\"></p>\n"
                + "<p><label for=\"last\">Last name</label><br><input id=\"last\" name=\"last\" type=\"text\" autocomplete=\"off\" autocapitalize=\"off\" spellcheck=\"false\"><br>"
                + "<span class=\"note\">Leave this empty for a single name.</span></p>\n"
                + "<p><label for=\"code\">Reset code</label><br><input id=\"code\" name=\"code\" type=\"text\" required autocomplete=\"off\" autocapitalize=\"characters\" spellcheck=\"false\"><br>"
                + "<span class=\"note\">Upper or lower case, with or without dashes.</span></p>\n"
                + "<p><label for=\"password\">New password</label><br><input id=\"password\" name=\"password\" type=\"password\" required autocomplete=\"new-password\"><br>"
                + "<span class=\"note\">8 to 128 characters.</span></p>\n"
                + "<p><label for=\"password2\">New password again</label><br><input id=\"password2\" name=\"password2\" type=\"password\" required autocomplete=\"new-password\"></p>\n"
                + "<p><button type=\"submit\">Set my password</button></p>\n"
                + "</form>");
        }

        private static async Task WritePage(HttpContext context, int status, GridPagesSettings settings, string bodyHtml)
        {
            PageSecurity.Harden(context);
            string html = PageLayout.Wrap("Reset your password - " + PageDefaults.Name(settings), "<h1>Reset your password</h1>\n" + bodyHtml);
            byte[] bytes = new UTF8Encoding(false).GetBytes(html);
            context.Response.StatusCode = status;
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.ContentLength = bytes.Length;
            await context.Response.Body.WriteAsync(bytes, context.RequestAborted);
        }
    }
}
