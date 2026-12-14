using System;
using System.Collections.Generic;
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
    /// <summary>
    /// The account page's forms that change something (ADR 0051 decision 11, brief 123 item C4 stage 3): change the password, accept the terms, make a code, revoke a code and clear a code. Five <c>POST</c> paths, each a
    /// <see cref="Halcyon.ServiceHost.TokenExemptionMode.Session"/> route of the host, and each handled in this order, the first failure ending it:
    /// <list type="number">
    /// <item>The post must come from this site (<see cref="PageSecurity.FromThisSite"/>): otherwise the one refusal sentence, <c>400</c>, nothing asked of anyone.</item>
    /// <item>The cookie must be a session the account service knows (<c>session/check</c>): otherwise the plain page, the same as any visitor with no session gets.</item>
    /// <item>The form must carry exactly one anti-forgery value and it must be the session's (fixed-time compare): otherwise the same refusal, <c>400</c>.</item>
    /// <item>The password must be typed: otherwise the account page with a sentence, and the account service is not asked.</item>
    /// <item>What the page can judge on its own (the lifetime, an id, two new passwords alike) is judged here; the account service is not asked about what is plainly wrong.</item>
    /// <item>The account service is asked with the session value, the visitor's address and the password, and <b>no account</b>: it finds the resident from the session and checks the password as a login's, with the login's
    /// throttle. Its answer is one of a fixed list of words and each has one sentence.</item>
    /// </list>
    /// A <c>GET</c> to any of the paths changes nothing and sends the visitor to the account page. The pages never echo what was typed, and a password field is never filled in.
    /// </summary>
    internal static class AccountEndpoints
    {
        public const string PasswordPath = "/account/password";
        public const string TermsPath = "/account/terms";
        public const string InvitesPath = "/account/invites";
        public const string RevokePath = "/account/invites/revoke";
        public const string ClearPath = "/account/invites/clear";

        /// <summary>Every path of a change form.</summary>
        public static readonly string[] ChangePaths = { PasswordPath, TermsPath, InvitesPath, RevokePath, ClearPath };

        private static readonly string[] AllMethods = { "GET", "HEAD", "POST" };

        /// <summary>How much of a field the pages will forward at all (in characters): far more than any rule takes (a password is 128, a label 64), so nothing a visitor posts is carried to the account service at any size.</summary>
        internal const int FieldLimit = 1000;

        /// <summary>The longest a terms version is, as the page reads it back from its own form.</summary>
        private const int VersionLimit = 128;

        internal const string PasswordNeeded = "Type your password to confirm the change.";
        internal const string NotRight = "That password is not right, or there have been too many tries. Wait a little and try again.";

        public static void Map(IEndpointRouteBuilder app, GridPagesSettings settings, AccountServiceClient client, UnknownSessions unknown, bool secure)
        {
            foreach (string path in ChangePaths)
            {
                string here = path;
                app.MapMethods(here, AllMethods, async (HttpContext context) =>
                {
                    if (!HttpMethods.IsPost(context.Request.Method))
                    {
                        RedirectToAccountPage(context, here);
                        return;
                    }

                    await Change(context, here, settings, client, unknown, secure);
                });
            }
        }

        /// <summary>What a change form has been admitted with: the session value and what the account service says about it, the form (read once) and the way up to the pages' root.</summary>
        internal sealed record Admitted(string Session, SessionCheckAnswer Who, IFormCollection Form, string Up);

        /// <summary>
        /// The first four steps every changing form takes (the origin, the session, the anti-forgery value, no field posted twice): null when one failed and the answer has been written (the refusal, the plain page), otherwise what
        /// the form was admitted with. Written once so that the forms of the account page, the two-factor forms included, cannot differ in it.
        /// </summary>
        internal static async Task<Admitted> Admit(HttpContext context, string path, GridPagesSettings settings, AccountServiceClient client, UnknownSessions unknown)
        {
            string up = SessionEndpoints.Up(path);

            if (!PageSecurity.FromThisSite(context, settings, "account"))
            {
                await SessionEndpoints.WritePage(context, StatusCodes.Status400BadRequest, settings, "Your account", "<h1>Your account</h1>\n<p>" + FormRefusal.Sentence + "</p>");
                return null;
            }

            string session = SessionCookie.FromRequest(context);
            SessionCheckAnswer who = session == null ? SessionCheckAnswer.NoSession : await SessionEndpoints.Check(session, client, unknown, context.RequestAborted);
            if (who.Outcome != "ok")
            {
                await SessionEndpoints.WritePlain(context, settings);
                return null;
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
            if (form == null || field.Count != 1 || !SessionCookie.FixedTimeEquals(field[0], who.AntiForgery))
            {
                PageSecurity.Refused(settings, "account", form == null ? "form_unreadable" : "anti_forgery_mismatch");
                await SessionEndpoints.WritePage(context, StatusCodes.Status400BadRequest, settings, "Your account", "<h1>Your account</h1>\n<p>" + FormRefusal.Sentence + "</p>");
                return null;
            }

            if (!SingleValued(form))
            {
                PageSecurity.Refused(settings, "account", "field_sent_twice");
                await SessionEndpoints.WritePage(context, StatusCodes.Status400BadRequest, settings, "Your account", "<h1>Your account</h1>\n<p>" + FormRefusal.Sentence + "</p>");
                return null;
            }

            return new Admitted(session, who, form, up);
        }

        /// <summary>A link to a changing address changes nothing: it goes to the account page, which shows whatever the visitor may see.</summary>
        internal static void RedirectToAccountPage(HttpContext context, string path)
        {
            PageSecurity.Harden(context);
            context.Response.StatusCode = StatusCodes.Status303SeeOther;
            context.Response.Headers.Location = SessionEndpoints.Up(path) + "account";
            context.Response.ContentLength = 0;
        }

        private static async Task Change(HttpContext context, string path, GridPagesSettings settings, AccountServiceClient client, UnknownSessions unknown, bool secure)
        {
            Admitted admitted = await Admit(context, path, settings, client, unknown);
            if (admitted == null)
                return;
            string up = admitted.Up;
            string session = admitted.Session;
            SessionCheckAnswer who = admitted.Who;
            IFormCollection form = admitted.Form;

            string password = Value(form, "password");
            if (password.Length == 0)
            {
                await Show(context, settings, client, session, who, up, PasswordNeeded);
                return;
            }

            if (password.Length > FieldLimit)
            {
                // Longer than any password: it is not right, and it is not carried anywhere.
                await Show(context, settings, client, session, who, up, NotRight);
                return;
            }

            string address = PageSecurity.Address(context, settings);
            ChangeAnswer answer;
            string made = null;
            switch (path)
            {
                case PasswordPath:
                {
                    // The code of an account that has two-factor login on; the account service asks for it of such an account only. Longer than any code or recovery code, it is not one.
                    string code = Value(form, "code").Trim();
                    if (code.Length > TwoFactorEndpoints.CodeLimit)
                    {
                        await Show(context, settings, client, session, who, up, Sentence("bad_code"));
                        return;
                    }

                    string newPassword = Value(form, "new_password");
                    if (!String.Equals(newPassword, Value(form, "new_password2"), StringComparison.Ordinal))
                    {
                        await Show(context, settings, client, session, who, up, "The two new passwords are not the same.");
                        return;
                    }
                    if (newPassword.Length > FieldLimit)
                    {
                        await Show(context, settings, client, session, who, up, Sentence("bad_new_password"));
                        return;
                    }

                    answer = await client.ChangePasswordAsync(session, address, password, newPassword, code, context.RequestAborted);
                    break;
                }
                case TermsPath:
                {
                    // The version the form showed: a post that names none, or a version too long to be one, is a form out of date.
                    string seen = Value(form, "terms_version");
                    if (seen.Length == 0 || seen.Length > VersionLimit)
                    {
                        await Show(context, settings, client, session, who, up, Sentence("stale"));
                        return;
                    }

                    answer = await client.AcceptTermsAsync(session, address, password, seen, context.RequestAborted);
                    break;
                }
                case InvitesPath:
                {
                    if (!TryLifetime(Value(form, "lifetime"), out int? hours))
                    {
                        await Show(context, settings, client, session, who, up, Sentence("bad_lifetime"));
                        return;
                    }

                    string label = Value(form, "label");
                    if (label.Length > FieldLimit)
                    {
                        await Show(context, settings, client, session, who, up, Sentence("bad_label"));
                        return;
                    }

                    answer = await client.MakeInviteAsync(session, address, password, hours, label, context.RequestAborted);
                    made = answer.Code;
                    break;
                }
                default:
                {
                    string id = Value(form, "id");
                    if (!Guid.TryParseExact(id, "D", out _))
                    {
                        await Show(context, settings, client, session, who, up, Sentence("not_found"));
                        return;
                    }

                    answer = await client.EndInviteAsync(session, address, password, id, path == ClearPath, context.RequestAborted);
                    break;
                }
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
                    await Show(context, settings, client, session, who, up, Sentence(answer.Outcome, answer.RetryAfter));
                    return;
            }

            if (path == PasswordPath)
            {
                // Every browser session of the account ended with the change, this one included: the cookie goes with it and nothing here needs the session any more.
                PageSecurity.Harden(context);
                context.Response.Headers.Append("Set-Cookie", SessionCookie.Cleared(secure));
                await WriteDone(context, settings, "<h1>Your account</h1>\n<p>Your password was changed.</p>\n"
                    + "<p>Every browser that was signed in to this account, this one too, has been signed out. Your viewer stays logged in until you log out of it. To come back to this page, log in to the grid with your viewer and open it there.</p>");
                return;
            }

            if (path == InvitesPath)
            {
                if (String.IsNullOrEmpty(made))
                {
                    // A code that was made and cannot be shown is not a success the page can describe.
                    await SessionEndpoints.WritePage(context, StatusCodes.Status503ServiceUnavailable, settings, "Your account", "<h1>Your account</h1>\n<p>That could not be done right now. Please try again in a moment.</p>");
                    return;
                }

                string ends = answer.Expires == 0 ? "It has no end date." : "It can be used until " + PageLayout.Encode(Date(answer.Expires)) + " (UTC).";
                await Show(context, settings, client, session, who, up,
                    "Your new code is <strong>" + PageLayout.Encode(made) + "</strong>. This is the only time it is shown, so copy it now. " + ends, trustedHtml: true);
                return;
            }

            PageSecurity.Harden(context);
            context.Response.StatusCode = StatusCodes.Status303SeeOther;
            context.Response.Headers.Location = up + "account";
            context.Response.ContentLength = 0;
        }

        /// <summary>No field of the changing forms is posted twice: a form that does it is not one of ours.</summary>
        private static bool SingleValued(IFormCollection form)
        {
            foreach (string name in new[] { "password", "new_password", "new_password2", "lifetime", "label", "id", "terms_version", "code" })
            {
                if (form[name].Count > 1)
                    return false;
            }
            return true;
        }

        internal static string Value(IFormCollection form, string name)
        {
            StringValues values = form[name];
            return values.Count == 1 ? values[0] ?? String.Empty : String.Empty;
        }

        /// <summary>A lifetime is <c>none</c> or a whole number of hours, from 1 to 999999. No sign, no point, no space.</summary>
        private static bool TryLifetime(string text, out int? hours)
        {
            hours = null;
            if (text == "none")
                return true;
            if (text.Length < 1 || text.Length > 6 || !text.All(c => c >= '0' && c <= '9'))
                return false;
            int value = Int32.Parse(text, CultureInfo.InvariantCulture);
            if (value < 1)
                return false;
            hours = value;
            return true;
        }

        /// <summary>The one sentence of an outcome word of the contract. The word itself is never shown.</summary>
        internal static string Sentence(string outcome, int retryAfter = 0)
        {
            switch (outcome)
            {
                case "bad_password": return NotRight;
                case "busy": return "The grid is busy checking passwords right now. Try again in a moment.";
                case "bad_new_password": return "The new password must be 8 to 128 characters, with no control character.";
                case "limit": return "You already hold the most codes you may have unused at once. Revoke one, or wait until one ends.";
                case "too_new": return "Your account is not old enough yet to make codes.";
                case "disabled": return "Codes for other residents are not available on this grid.";
                case "bad_lifetime": return "Choose a lifetime from the list, or a whole number of hours.";
                case "bad_label": return "A label is one line of at most 64 characters.";
                case "not_found": return "That code is no longer there.";
                case "still_usable": return "That code is still usable, so it cannot be cleared. Revoke it first.";
                case "ended": return "That code has already ended.";
                case "no_terms": return "There are no terms to accept right now.";
                case "code_required": return "Your account uses two-factor login. Type a current code from your authenticator app, or a recovery code, and try again.";
                case "bad_code": return "That code is not right. A code changes every 30 seconds: type the one your app shows now, or a recovery code.";
                case "locked": return "Too many wrong codes. Wait about " + Wait(retryAfter) + " and try again.";
                case "already_on": return "Two-factor login is already on.";
                case "not_pending": return "There is no set-up in progress. Turn two-factor login on again from the start.";
                case "not_on": return "Two-factor login is not on.";
                case "absent": return "Two-factor login is not available on this grid.";
                case "stale": return "The terms changed while this page was open. Read the version below, and accept it if you agree.";
                default: return "That could not be done right now. Please try again in a moment.";
            }
        }

        /// <summary>How long to wait, in words a resident reads: minutes, or hours from two hours up.</summary>
        internal static string Wait(int seconds)
        {
            int minutes = Math.Max(1, (seconds + 59) / 60);
            if (minutes >= 120)
                return (minutes / 60).ToString(CultureInfo.InvariantCulture) + " hours";
            return minutes == 1 ? "1 minute" : minutes.ToString(CultureInfo.InvariantCulture) + " minutes";
        }

        internal static string Date(long seconds)
        {
            try
            {
                return DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
            catch (ArgumentOutOfRangeException)
            {
                return "-";
            }
        }

        // The account page, with what the account service says about the terms and the codes

        /// <summary>The page <c>GET /account</c> answers a signed-in visitor with, and the one every refused change comes back to: with <paramref name="notice"/> (plain text, or trusted markup) above the forms.</summary>
        public static async Task<string> Body(AccountServiceClient client, string session, SessionCheckAnswer who, string up, string notice, bool trustedHtml, System.Threading.CancellationToken cancel)
        {
            Task<TermsAnswer> terms = client.ListTermsAsync(session, cancel);
            Task<InviteListAnswer> invites = client.ListInvitesAsync(session, cancel);
            Task<TwoFactorStatusAnswer> twoFactor = client.TwoFactorStatusAsync(session, cancel);
            TermsAnswer termsAnswer = await terms;
            InviteListAnswer inviteAnswer = await invites;
            TwoFactorStatusAnswer twoFactorAnswer = await twoFactor;

            StringBuilder html = new StringBuilder();
            html.Append("<h1>Your account</h1>\n");
            if (notice != null)
                html.Append("<p class=\"notice\">").Append(trustedHtml ? notice : PageLayout.Encode(notice)).Append("</p>\n");
            html.Append("<p>You are signed in as <strong>").Append(PageLayout.Encode(who.Name)).Append("</strong>.</p>\n");

            if (termsAnswer.Outcome == "ok" && termsAnswer.Version.Length > 0)
                AppendTerms(html, termsAnswer, who, up);

            AppendPassword(html, who, up, twoFactorAnswer);
            TwoFactorEndpoints.AppendSection(html, twoFactorAnswer, who, up);

            if (inviteAnswer.Outcome == "ok" && inviteAnswer.Allowed)
                AppendInvites(html, inviteAnswer, who, up);

            html.Append("<form method=\"post\" action=\"").Append(up).Append("account/sign-out\">\n")
                .Append(AntiForgery(who))
                .Append("<p><button type=\"submit\">Sign out of this browser</button></p>\n</form>\n")
                .Append("<p class=\"note\">Signing out ends this browser's session on the grid. Your viewer stays logged in.</p>");
            return html.ToString();
        }

        internal static string AntiForgery(SessionCheckAnswer who)
        {
            return "<input type=\"hidden\" name=\"" + SessionCookie.AntiForgeryField + "\" value=\"" + PageLayout.Encode(who.AntiForgery) + "\">\n";
        }

        internal static string PasswordField()
        {
            // Never filled in: no value attribute, whatever was typed before.
            return "<p><label>Your password <input type=\"password\" name=\"password\" autocomplete=\"current-password\" maxlength=\"128\" required></label></p>\n";
        }

        private static void AppendTerms(StringBuilder html, TermsAnswer terms, SessionCheckAnswer who, string up)
        {
            html.Append("<h2>Terms of service</h2>\n");
            if (terms.AcceptedCurrent)
                html.Append("<p>You have accepted the terms in force, version <strong>").Append(PageLayout.Encode(terms.Version)).Append("</strong>.</p>\n");
            else
                html.Append("<p>The terms in force are version <strong>").Append(PageLayout.Encode(terms.Version)).Append("</strong>. You have not accepted them yet. They are on the <a href=\"").Append(up).Append("terms\">Terms</a> page.</p>\n");

            if (terms.History.Count > 0)
            {
                html.Append("<table>\n<tr><th>Version</th><th>Accepted</th><th>Where</th></tr>\n");
                foreach (TermsEntry entry in terms.History)
                {
                    html.Append("<tr><td>").Append(PageLayout.Encode(entry.Version)).Append("</td><td>").Append(PageLayout.Encode(Date(entry.Accepted))).Append("</td><td>")
                        .Append(PageLayout.Encode(Via(entry.Via))).Append("</td></tr>\n");
                }
                html.Append("</table>\n");
            }

            if (!terms.AcceptedCurrent)
            {
                html.Append("<form method=\"post\" action=\"").Append(up).Append("account/terms\">\n").Append(AntiForgery(who))
                    .Append("<input type=\"hidden\" name=\"terms_version\" value=\"").Append(PageLayout.Encode(terms.Version)).Append("\">\n").Append(PasswordField())
                    .Append("<p><button type=\"submit\">Accept the terms</button></p>\n</form>\n");
            }
        }

        private static string Via(string word)
        {
            switch (word)
            {
                case "sign-up": return "at sign-up";
                case "login": return "at login";
                case "account-page": return "on this page";
                default: return word;
            }
        }

        private static void AppendPassword(StringBuilder html, SessionCheckAnswer who, string up, TwoFactorStatusAnswer twoFactor)
        {
            html.Append("<h2>Change your password</h2>\n<form method=\"post\" action=\"").Append(up).Append("account/password\">\n").Append(AntiForgery(who))
                .Append(PasswordField());
            // An account that has two-factor login on is asked a code as well, and so is one whose state could not be read (the account service refuses a change without it, and the box costs nothing).
            if (twoFactor.Outcome == "unavailable" || (twoFactor.Outcome == "ok" && twoFactor.State == "on"))
                html.Append(TwoFactorEndpoints.CodeField("Current code, from your authenticator app or a recovery code"));
            html
                .Append("<p><label>New password <input type=\"password\" name=\"new_password\" autocomplete=\"new-password\" maxlength=\"128\" required></label> <span class=\"note\">8 to 128 characters.</span></p>\n")
                .Append("<p><label>New password again <input type=\"password\" name=\"new_password2\" autocomplete=\"new-password\" maxlength=\"128\" required></label></p>\n")
                .Append("<p><button type=\"submit\">Change password</button></p>\n</form>\n")
                .Append("<p class=\"note\">Changing your password signs every browser out of this account, this one too.</p>\n");
        }

        private static void AppendInvites(StringBuilder html, InviteListAnswer invites, SessionCheckAnswer who, string up)
        {
            html.Append("<h2>Invitation codes</h2>\n<p>You may hold up to ").Append(invites.Limit.ToString(CultureInfo.InvariantCulture)).Append(" unused codes at once; you hold ")
                .Append(invites.Held.ToString(CultureInfo.InvariantCulture)).Append(". A code you make is shown once, when it is made.</p>\n");

            if (invites.Invites.Count > 0)
            {
                html.Append("<table>\n<tr><th>Label</th><th>State</th><th>Made</th><th>Ends</th><th></th></tr>\n");
                foreach (InviteEntry entry in invites.Invites)
                {
                    bool usable = entry.State == "live" || entry.State == "partly_used";
                    html.Append("<tr><td>").Append(entry.Label.Length == 0 ? "<span class=\"note\">(no label)</span>" : PageLayout.Encode(entry.Label)).Append("</td><td>")
                        .Append(PageLayout.Encode(entry.State.Replace('_', ' '))).Append("</td><td>").Append(PageLayout.Encode(Date(entry.Created))).Append("</td><td>")
                        .Append(entry.Expires == 0 ? "no end" : PageLayout.Encode(Date(entry.Expires))).Append("</td><td>");
                    html.Append("<form method=\"post\" action=\"").Append(up).Append(usable ? "account/invites/revoke" : "account/invites/clear").Append("\">")
                        .Append(AntiForgery(who).TrimEnd('\n'))
                        .Append("<input type=\"hidden\" name=\"id\" value=\"").Append(PageLayout.Encode(entry.Id)).Append("\">")
                        .Append("<input type=\"password\" name=\"password\" autocomplete=\"current-password\" maxlength=\"128\" required aria-label=\"Your password\"> ")
                        .Append("<button type=\"submit\">").Append(usable ? "Revoke" : "Remove from list").Append("</button></form></td></tr>\n");
                }
                html.Append("</table>\n");
            }

            html.Append("<h3>Make a code</h3>\n<form method=\"post\" action=\"").Append(up).Append("account/invites\">\n").Append(AntiForgery(who)).Append(PasswordField())
                .Append("<p><label>Lifetime <select name=\"lifetime\"><option value=\"24\">1 day</option><option value=\"168\" selected>1 week</option><option value=\"720\">30 days</option><option value=\"none\">No end</option></select></label></p>\n")
                .Append("<p><label>Label, for your own use <input type=\"text\" name=\"label\" maxlength=\"64\"></label></p>\n")
                .Append("<p><button type=\"submit\">Make a code</button></p>\n</form>\n");
        }

        /// <summary>The account page for the session, with a notice, as the answer to a post that changed nothing: <c>200</c>.</summary>
        internal static async Task Show(HttpContext context, GridPagesSettings settings, AccountServiceClient client, string session, SessionCheckAnswer who, string up, string notice, bool trustedHtml = false)
        {
            string body = await Body(client, session, who, up, notice, trustedHtml, context.RequestAborted);
            await SessionEndpoints.WritePage(context, StatusCodes.Status200OK, settings, "Your account", body);
        }

        internal static Task WriteDone(HttpContext context, GridPagesSettings settings, string body)
        {
            return SessionEndpoints.WritePage(context, StatusCodes.Status200OK, settings, "Your account", body);
        }
    }
}
