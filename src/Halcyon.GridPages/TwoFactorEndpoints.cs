using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.GridPages
{
    /// <summary>
    /// The account page's two-factor forms (ADR 0051 decisions 11 and 12, brief 123 item C5 stage 3). Six <c>POST</c> paths under <c>/account/two-factor/</c>, each a
    /// <see cref="Halcyon.ServiceHost.TokenExemptionMode.Session"/> route of the host, each admitted as the other account forms are (<see cref="AccountEndpoints.Admit"/>: the origin, the session, the one anti-forgery value) and then:
    /// <list type="bullet">
    /// <item><c>begin</c>: the password. The answer is the one page that shows the key, as text in groups of four and as an <c>otpauth://</c> link, once; it is <c>no-store</c>, and nothing afterwards shows the key again (a reload asks the
    /// password again and makes a new key). It carries the form that confirms.</item>
    /// <item><c>confirm</c>: a code from the new key, and no password (nothing is on until the code proves the key; the account service says so too). The answer is the page that shows the ten recovery codes, once.</item>
    /// <item><c>off</c> and <c>recovery-codes</c>: the password and a code (a recovery code does for one). A change that is not done is the account page with one sentence; new recovery codes are shown once.</item>
    /// <item><c>forget</c> (the password, one computer's id) and <c>forget-all</c> (the password).</item>
    /// </list>
    /// What the page can judge on its own is judged here: the account service is not asked for a change whose password or code was not typed. A <c>GET</c> to any path changes nothing and goes to the account page. A key, a code,
    /// a recovery code or a password is never repeated in an answer except where the service has just made a key or recovery codes, which are shown once and in no log.
    /// </summary>
    internal static class TwoFactorEndpoints
    {
        public const string BeginPath = "/account/two-factor/begin";
        public const string ConfirmPath = "/account/two-factor/confirm";
        public const string OffPath = "/account/two-factor/off";
        public const string RecoveryPath = "/account/two-factor/recovery-codes";
        public const string ForgetPath = "/account/two-factor/forget";
        public const string ForgetAllPath = "/account/two-factor/forget-all";

        /// <summary>Every path of a two-factor form.</summary>
        public static readonly string[] Paths = { BeginPath, ConfirmPath, OffPath, RecoveryPath, ForgetPath, ForgetAllPath };

        /// <summary>The longest a typed code may be (in characters): a recovery code with its spaces is 19, so a field longer than this is not a code, and is not carried anywhere.</summary>
        public const int CodeLimit = 64;

        private static readonly string[] AllMethods = { "GET", "HEAD", "POST" };

        private const string CodeNeeded = "Type a current code from your authenticator app, or a recovery code, to confirm the change.";
        private const string NewCodeNeeded = "Type the code your authenticator app shows now.";

        public static void Map(IEndpointRouteBuilder app, GridPagesSettings settings, AccountServiceClient client, UnknownSessions unknown)
        {
            foreach (string path in Paths)
            {
                string here = path;
                app.MapMethods(here, AllMethods, async (HttpContext context) =>
                {
                    if (!HttpMethods.IsPost(context.Request.Method))
                    {
                        AccountEndpoints.RedirectToAccountPage(context, here);
                        return;
                    }

                    await Change(context, here, settings, client, unknown);
                });
            }
        }

        private static async Task Change(HttpContext context, string path, GridPagesSettings settings, AccountServiceClient client, UnknownSessions unknown)
        {
            AccountEndpoints.Admitted admitted = await AccountEndpoints.Admit(context, path, settings, client, unknown);
            if (admitted == null)
                return;

            string up = admitted.Up;
            string session = admitted.Session;
            SessionCheckAnswer who = admitted.Who;

            // A code is typed text of any shape; one longer than any code is not one. The spaces a resident types in the middle of a code are the check's to forgive.
            string code = AccountEndpoints.Value(admitted.Form, "code").Trim();
            string password = AccountEndpoints.Value(admitted.Form, "password");
            bool needsPassword = path != ConfirmPath;
            bool needsCode = path == ConfirmPath || path == OffPath || path == RecoveryPath;

            if (needsPassword)
            {
                if (password.Length == 0)
                {
                    await AccountEndpoints.Show(context, settings, client, session, who, up, AccountEndpoints.PasswordNeeded);
                    return;
                }
                if (password.Length > AccountEndpoints.FieldLimit)
                {
                    await AccountEndpoints.Show(context, settings, client, session, who, up, AccountEndpoints.NotRight);
                    return;
                }
            }

            if (needsCode)
            {
                if (code.Length == 0)
                {
                    await AccountEndpoints.Show(context, settings, client, session, who, up, path == ConfirmPath ? NewCodeNeeded : CodeNeeded);
                    return;
                }
                if (code.Length > CodeLimit)
                {
                    await AccountEndpoints.Show(context, settings, client, session, who, up, AccountEndpoints.Sentence("bad_code"));
                    return;
                }
            }

            string id = null;
            if (path == ForgetPath)
            {
                id = AccountEndpoints.Value(admitted.Form, "id");
                if (!Guid.TryParseExact(id, "D", out _))
                {
                    await AccountEndpoints.Show(context, settings, client, session, who, up, AccountEndpoints.Sentence("not_found"));
                    return;
                }
            }

            string address = PageSecurity.Address(context, settings);
            TwoFactorAnswer answer;
            switch (path)
            {
                case BeginPath:
                    answer = await client.TwoFactorBeginAsync(session, address, password, context.RequestAborted);
                    break;
                case ConfirmPath:
                    answer = await client.TwoFactorConfirmAsync(session, address, code, context.RequestAborted);
                    break;
                case OffPath:
                    answer = await client.TwoFactorTurnOffAsync(session, address, password, code, context.RequestAborted);
                    break;
                case RecoveryPath:
                    answer = await client.TwoFactorNewRecoveryCodesAsync(session, address, password, code, context.RequestAborted);
                    break;
                case ForgetPath:
                    answer = await client.TwoFactorForgetAsync(session, address, password, id, context.RequestAborted);
                    break;
                default:
                    answer = await client.TwoFactorForgetAllAsync(session, address, password, context.RequestAborted);
                    break;
            }

            switch (answer.Outcome)
            {
                case "unavailable":
                    await SessionEndpoints.WritePage(context, StatusCodes.Status503ServiceUnavailable, settings, "Your account", "<h1>Your account</h1>\n<p>That could not be done right now. Please try again in a moment.</p>");
                    return;
                case "no_session":
                    // The session ended while the form was open.
                    await SessionEndpoints.WritePlain(context, settings);
                    return;
                case "ok":
                    break;
                default:
                    await AccountEndpoints.Show(context, settings, client, session, who, up, AccountEndpoints.Sentence(answer.Outcome, answer.RetryAfter));
                    return;
            }

            switch (path)
            {
                case BeginPath:
                    await AccountEndpoints.WriteDone(context, settings, KeyPage(settings, who, up, answer.Secret));
                    return;
                case ConfirmPath:
                    await AccountEndpoints.WriteDone(context, settings, RecoveryPage(up, answer.RecoveryCodes, "Two-factor login is on. Turning it on signs your other browsers out."));
                    return;
                case RecoveryPath:
                    await AccountEndpoints.WriteDone(context, settings, RecoveryPage(up, answer.RecoveryCodes, "Your old recovery codes no longer work."));
                    return;
            }

            PageSecurity.Harden(context);
            context.Response.StatusCode = StatusCodes.Status303SeeOther;
            context.Response.Headers.Location = up + "account";
            context.Response.ContentLength = 0;
        }

        /// <summary>A box for a code. <paramref name="required"/> false for the password form's, where the box is for the accounts that have it on and the account service says whether it is needed.</summary>
        internal static string CodeField(string label, bool required = false)
        {
            // Never filled in. A one-time code is not a password, and a browser may offer a stored one: it is typed by the resident.
            return "<p><label>" + PageLayout.Encode(label) + " <input type=\"text\" name=\"code\" inputmode=\"numeric\" autocomplete=\"one-time-code\" maxlength=\"" + CodeLimit.ToString(CultureInfo.InvariantCulture) + "\""
                + (required ? " required" : String.Empty) + "></label></p>\n";
        }

        /// <summary>The page that shows the key, once. Everything on it is built here from the key (checked for its shape by the client) and the account's name, escaped.</summary>
        private static string KeyPage(GridPagesSettings settings, SessionCheckAnswer who, string up, string secret)
        {
            string link = TwoFactorPages.OtpAuthUri(PageDefaults.Name(settings), who.Name, secret);
            StringBuilder html = new StringBuilder();
            html.Append("<h1>Turn on two-factor login</h1>\n")
                .Append("<p class=\"notice\">This is the only time the key is shown. If you leave this page, start again from your account page: that makes a new key.</p>\n")
                .Append("<p>In your authenticator app, add an account by typing this key. The spaces do not matter.</p>\n")
                .Append("<p><code>").Append(PageLayout.Encode(TwoFactorPages.Groups(secret))).Append("</code></p>\n")
                .Append("<p>On a device that has the app, this link adds the account for you: <a href=\"").Append(PageLayout.Encode(link)).Append("\">add to my authenticator app</a>.</p>\n")
                .Append("<p>Then type the code the app shows to finish. Two-factor login is not on until you do.</p>\n")
                .Append("<form method=\"post\" action=\"").Append(up).Append("account/two-factor/confirm\">\n").Append(AccountEndpoints.AntiForgery(who))
                .Append(CodeField("Code from the app", required: true))
                .Append("<p><button type=\"submit\">Turn on two-factor login</button></p>\n</form>\n")
                .Append("<p><a href=\"").Append(up).Append("account\">Back to your account</a></p>");
            return html.ToString();
        }

        /// <summary>The page that shows recovery codes, once: sixteen characters of base 32 in groups of four, one to a line.</summary>
        private static string RecoveryPage(string up, IReadOnlyList<string> codes, string lead)
        {
            StringBuilder html = new StringBuilder();
            html.Append("<h1>Your recovery codes</h1>\n<p>").Append(PageLayout.Encode(lead)).Append("</p>\n")
                .Append("<p class=\"notice\">This is the only time these codes are shown. Each one works once, in place of a code from your app, if you lose your phone. Write them down and keep them somewhere safe.</p>\n<ul>\n");
            foreach (string code in codes)
                html.Append("<li><code>").Append(PageLayout.Encode(TwoFactorPages.Groups(code))).Append("</code></li>\n");
            html.Append("</ul>\n<p><a href=\"").Append(up).Append("account\">Back to your account</a></p>");
            return html.ToString();
        }

        /// <summary>The account page's section of two-factor login: nothing on a grid that does not have it, a note when its state could not be read.</summary>
        internal static void AppendSection(StringBuilder html, TwoFactorStatusAnswer status, SessionCheckAnswer who, string up)
        {
            if (status.Outcome == "unavailable")
            {
                html.Append("<h2>Two-factor login</h2>\n<p>Its state could not be read right now. Reload this page in a moment.</p>\n");
                return;
            }
            if (status.Outcome != "ok")
                return;

            html.Append("<h2>Two-factor login</h2>\n");
            if (status.State == "off" || status.State == "pending")
            {
                if (status.State == "pending")
                {
                    html.Append("<p>You started turning on two-factor login but have not finished: it is not on yet. Type the code your app shows for the key you added to finish, or start again for a new key.</p>\n")
                        .Append("<form method=\"post\" action=\"").Append(up).Append("account/two-factor/confirm\">\n").Append(AccountEndpoints.AntiForgery(who))
                        .Append(CodeField("Code from the app", required: true))
                        .Append("<p><button type=\"submit\">Finish turning it on</button></p>\n</form>\n");
                }
                else
                {
                    html.Append("<p>Two-factor login is off. When it is on, logging in asks for a code from an authenticator app as well as your password.</p>\n");
                }

                html.Append("<form method=\"post\" action=\"").Append(up).Append("account/two-factor/begin\">\n").Append(AccountEndpoints.AntiForgery(who)).Append(AccountEndpoints.PasswordField())
                    .Append("<p><button type=\"submit\">").Append(status.State == "pending" ? "Start again with a new key" : "Turn on two-factor login").Append("</button></p>\n</form>\n");
                return;
            }

            html.Append("<p>Two-factor login is <strong>on</strong>.");
            if (status.RecoveryCodesLost > 0)
            {
                // Made under a key the user server no longer holds: they cannot be used, so they are not counted as left, and new ones end the loss.
                html.Append(' ').Append(status.RecoveryCodesLost.ToString(CultureInfo.InvariantCulture)).Append(" of your recovery codes can no longer be used; make new recovery codes below.");
                if (status.RecoveryCodesLeft > 0)
                    html.Append(" You have ").Append(status.RecoveryCodesLeft.ToString(CultureInfo.InvariantCulture)).Append(status.RecoveryCodesLeft == 1 ? " that still works." : " that still work.");
            }
            else
            {
                html.Append(" You have ").Append(status.RecoveryCodesLeft.ToString(CultureInfo.InvariantCulture)).Append(status.RecoveryCodesLeft == 1 ? " recovery code" : " recovery codes").Append(" left.");
            }
            html.Append("</p>\n");

            html.Append("<h3>New recovery codes</h3>\n<form method=\"post\" action=\"").Append(up).Append("account/two-factor/recovery-codes\">\n").Append(AccountEndpoints.AntiForgery(who)).Append(AccountEndpoints.PasswordField())
                .Append(CodeField("Current code, or a recovery code", required: true))
                .Append("<p><button type=\"submit\">Make new recovery codes</button></p>\n</form>\n<p class=\"note\">New codes replace all the old ones.</p>\n");

            html.Append("<h3>Turn it off</h3>\n<form method=\"post\" action=\"").Append(up).Append("account/two-factor/off\">\n").Append(AccountEndpoints.AntiForgery(who)).Append(AccountEndpoints.PasswordField())
                .Append(CodeField("Current code, or a recovery code", required: true))
                .Append("<p><button type=\"submit\">Turn off two-factor login</button></p>\n</form>\n");

            html.Append("<h3>Remembered computers</h3>\n");
            if (status.Computers.Count == 0)
            {
                html.Append("<p>No computer is remembered. After a login with a code, the viewer may offer to remember a computer for a while, and it is listed here.</p>\n");
                return;
            }

            html.Append("<p>These computers log in without a code until their time is up.</p>\n<table>\n<tr><th>Viewer</th><th>Remembered</th><th>Last used</th><th></th></tr>\n");
            foreach (RememberedComputerEntry computer in status.Computers)
            {
                html.Append("<tr><td>").Append(computer.Viewer.Length == 0 ? "<span class=\"note\">(unknown)</span>" : PageLayout.Encode(computer.Viewer)).Append("</td><td>")
                    .Append(PageLayout.Encode(AccountEndpoints.Date(computer.Created))).Append("</td><td>")
                    .Append(computer.LastUsed == 0 ? "<span class=\"note\">never</span>" : PageLayout.Encode(AccountEndpoints.Date(computer.LastUsed))).Append("</td><td>")
                    .Append("<form method=\"post\" action=\"").Append(up).Append("account/two-factor/forget\">").Append(AccountEndpoints.AntiForgery(who).TrimEnd('\n'))
                    .Append("<input type=\"hidden\" name=\"id\" value=\"").Append(PageLayout.Encode(computer.Id)).Append("\">")
                    .Append("<input type=\"password\" name=\"password\" autocomplete=\"current-password\" maxlength=\"128\" required aria-label=\"Your password\"> ")
                    .Append("<button type=\"submit\">Forget</button></form></td></tr>\n");
            }
            html.Append("</table>\n<form method=\"post\" action=\"").Append(up).Append("account/two-factor/forget-all\">\n").Append(AccountEndpoints.AntiForgery(who)).Append(AccountEndpoints.PasswordField())
                .Append("<p><button type=\"submit\">Forget every computer</button></p>\n</form>\n");
        }
    }
}
