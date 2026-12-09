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
    /// <para><b>Approval</b> (stage 4, ADR 0051 decision 6): with <c>approval</c> in force the page also holds the form that asks to join (a name and, when the service says to, a note of up to 500 characters; no password).
    /// Its answer is the <b>application code</b>, shown once on a page that is never stored, with how long the application waits and where to come back. <c>/signup/status</c> is a form of its own for that code (its own
    /// form token: one form's proves nothing for another): <c>waiting</c>, one sentence for everything that is not an approval, and, for an approved application, the name and the rest of the sign-up form, which the
    /// service finishes through <c>signup/create</c> with the same code. A name taken meanwhile ends the application, and the page says so and offers the form to apply again.</para>
    /// No script, no query string read, and nothing a visitor typed is ever echoed or logged: the one place a posted value comes back is the hidden fields of the form that finishes an application (code and name), escaped,
    /// to the visitor who posted them.
    /// </summary>
    internal static class SignUpEndpoints
    {
        public const string Path = "/signup";
        public const string StatusPath = "/signup/status";
        public const string FormName = "signup";
        public const string StatusFormName = "signup-status";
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
        public const string FullSentence = "Applications are closed for now. Try again later.";
        public const string NotApprovedSentence = "That application code cannot be used. Check that you typed it as it was shown.";
        public const string TermsSentence = "To make an account you need to agree to the terms.";
        public const string NoteSentence = "The note is too long: 2,000 characters at most.";
        public const string NameGoneSentence = "That name is no longer available, so the application is over. You can apply again with another name.";

        private static readonly string[] Methods = { "GET", "HEAD", "POST" };

        /// <summary>
        /// What a field may hold before the pages forward it (review N4), in characters: far more than any account rule takes (a name is 32, a password 128, a code about 30, a note is cut at 500 by the service), so a real
        /// visitor never meets one, and little enough that the 16 KiB body of the account service's channel is never reached by a single field. A field past its bound gets the form's own sentence for it, not a call.
        /// </summary>
        public const int NameBound = 64;
        public const int PasswordBound = 256;
        public const int CodeBound = 256;
        public const int NoteBound = 2000;

        private const string Policy = "default-src 'none'; style-src 'unsafe-inline'; img-src data:; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";

        public static void Map(IEndpointRouteBuilder app, GridPagesSettings settings, AccountServiceClient client, FormTokens tokens)
        {
            bool secure = settings.PublicUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            string cookieName = (secure ? "__Host-" : String.Empty) + "halcyon_form";

            app.MapMethods(Path, Methods, async (HttpContext context) =>
            {
                if (HttpMethods.IsHead(context.Request.Method))
                {
                    Head(context);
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

            app.MapMethods(StatusPath, Methods, async (HttpContext context) =>
            {
                if (HttpMethods.IsHead(context.Request.Method))
                {
                    Head(context);
                    return;
                }

                if (HttpMethods.IsPost(context.Request.Method))
                {
                    await PostStatus(context, settings, client, tokens, cookieName, secure);
                    return;
                }

                await WriteStatusForm(context, settings, client, tokens, cookieName, secure, StatusCodes.Status200OK, null);
            });
        }

        /// <summary>The status is 200 whichever page a GET would give; a HEAD asks nobody and sets nothing.</summary>
        private static void Head(HttpContext context)
        {
            Harden(context);
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "text/html; charset=utf-8";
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

            // The form that asks to join says so in its step; the form that finishes an approved application says finish; the sign-up form itself says nothing.
            string step = form["step"].ToString();
            if (String.Equals(step, "apply", StringComparison.Ordinal))
            {
                await Apply(context, settings, client, tokens, cookieName, secure, form);
                return;
            }

            bool finishing = String.Equals(step, "finish", StringComparison.Ordinal);
            string tooLong = FirstFieldPastItsBound(form);
            if (tooLong != null)
            {
                if (finishing && String.Equals(tooLong, CodeSentence, StringComparison.Ordinal))
                    await WriteStatusForm(context, settings, client, tokens, cookieName, secure, StatusCodes.Status200OK, NotApprovedSentence);
                else
                    await Redisplay(context, settings, client, tokens, cookieName, secure, tooLong);
                return;
            }

            string password = form["password"].ToString();
            if (!String.Equals(password, form["password2"].ToString(), StringComparison.Ordinal))
            {
                if (finishing)
                    await WriteApprovedForm(context, settings, client, tokens, cookieName, secure, StatusCodes.Status200OK, MismatchSentence, form["code"].ToString(), form["first"].ToString(), form["last"].ToString());
                else
                    await Redisplay(context, settings, client, tokens, cookieName, secure, MismatchSentence);
                return;
            }

            SignUpCreateAnswer answer = await client.CreateAccountAsync(Address(context, settings), form["first"].ToString(), form["last"].ToString(), password, form["code"].ToString(), String.Equals(form["agree_to_terms"].ToString(), "1", StringComparison.Ordinal), context.RequestAborted);
            if (finishing && await Finishing(context, settings, client, tokens, cookieName, secure, form, answer))
                return;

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
                case "terms_required":
                    await Redisplay(context, settings, client, tokens, cookieName, secure, TermsSentence);
                    return;
                default:
                    // Any failure to get an answer, whatever the cause: one sentence, and the cause is not said.
                    await WritePage(context, StatusCodes.Status503ServiceUnavailable, settings, "<p>" + UnavailableSentence + "</p>");
                    return;
            }
        }

        private static readonly string[] Fields = { FieldName, "step", "code", "first", "last", "note", "password", "password2", "agree_to_terms" };

        private static readonly string[] StatusFields = { FieldName, "code" };

        /// <summary>
        /// What the answer to the form that finishes an approved application means where it differs from the sign-up form's: the approved form again (not the sign-up form, which would ask for the code a second time) for
        /// a refusal the visitor can mend, the end of the application for a name lost meanwhile, and the not-approved sentence for a code that no longer works. True when this handled the answer.
        /// </summary>
        private static async Task<bool> Finishing(HttpContext context, GridPagesSettings settings, AccountServiceClient client, FormTokens tokens, string cookieName, bool secure, IFormCollection form, SignUpCreateAnswer answer)
        {
            string code = form["code"].ToString();
            string first = form["first"].ToString();
            string last = form["last"].ToString();
            switch (answer.Outcome)
            {
                case "busy":
                    await WriteApprovedForm(context, settings, client, tokens, cookieName, secure, StatusCodes.Status200OK, BusySentence, code, first, last);
                    return true;
                case "bad_password":
                    await WriteApprovedForm(context, settings, client, tokens, cookieName, secure, StatusCodes.Status200OK, PasswordSentence, code, first, last);
                    return true;
                case "terms_required":
                    await WriteApprovedForm(context, settings, client, tokens, cookieName, secure, StatusCodes.Status200OK, TermsSentence, code, first, last);
                    return true;
                case "bad_first_name":
                case "bad_last_name":
                case "name_unavailable":
                    // The name was taken after an operator said yes to it: the application is over (the service ended it), and the visitor may apply again.
                    await Redisplay(context, settings, client, tokens, cookieName, secure, NameGoneSentence);
                    return true;
                case "bad_code":
                    await WriteStatusForm(context, settings, client, tokens, cookieName, secure, StatusCodes.Status200OK, NotApprovedSentence);
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>The sentence for the first sign-up field past its bound (in the order the form has them), or null when every one is within it. What was typed is not in the sentence.</summary>
        private static string FirstFieldPastItsBound(IFormCollection form)
        {
            if (form["first"].ToString().Length > NameBound)
                return FirstNameSentence;
            if (form["last"].ToString().Length > NameBound)
                return LastNameSentence;
            if (form["password"].ToString().Length > PasswordBound || form["password2"].ToString().Length > PasswordBound)
                return PasswordSentence;
            if (form["code"].ToString().Length > CodeBound)
                return CodeSentence;
            return null;
        }

        private static async Task Apply(HttpContext context, GridPagesSettings settings, AccountServiceClient client, FormTokens tokens, string cookieName, bool secure, IFormCollection form)
        {
            string note = form["note"].ToString();
            string tooLong = form["first"].ToString().Length > NameBound ? FirstNameSentence
                : form["last"].ToString().Length > NameBound ? LastNameSentence
                : note.Length > NoteBound ? NoteSentence
                : null;
            if (tooLong != null)
            {
                await Redisplay(context, settings, client, tokens, cookieName, secure, tooLong);
                return;
            }

            SignUpApplyAnswer answer = await client.ApplyAsync(Address(context, settings), form["first"].ToString(), form["last"].ToString(), form["note"].ToString(), context.RequestAborted);
            switch (answer.Outcome)
            {
                case "applied":
                    // The code is shown here and nowhere else: this page is never stored, sets no cookie, and the service keeps only a hash.
                    await WritePage(context, StatusCodes.Status200OK, settings,
                        "<p>Your application is in. Your application code is:</p>\n"
                        + "<p><strong class=\"code\">" + PageLayout.Encode(answer.Code) + "</strong></p>\n"
                        + "<p>This is the only time it will be shown. Write it down: it is the only way to see the answer.</p>\n"
                        + "<p>An operator will read your application. It waits " + answer.Days.ToString(CultureInfo.InvariantCulture) + " days. Come back to <a href=\"signup/status\">the status page</a> with your code to see whether it was approved; if it was, you choose your password there.</p>");
                    return;
                case "closed":
                    await WritePage(context, StatusCodes.Status200OK, settings, "<p>" + ClosedSentence + "</p>");
                    return;
                case "busy":
                    await Redisplay(context, settings, client, tokens, cookieName, secure, BusySentence);
                    return;
                case "full":
                    await Redisplay(context, settings, client, tokens, cookieName, secure, FullSentence);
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
                default:
                    await WritePage(context, StatusCodes.Status503ServiceUnavailable, settings, "<p>" + UnavailableSentence + "</p>");
                    return;
            }
        }

        private static async Task PostStatus(HttpContext context, GridPagesSettings settings, AccountServiceClient client, FormTokens tokens, string cookieName, bool secure)
        {
            IFormCollection form = null;
            if (tokens == null || !FromThisSite(context, settings) || (form = await FormWithTheToken(context, tokens, cookieName, StatusFormName)) == null || StatusFields.Any(name => form[name].Count > 1))
            {
                await WritePage(context, StatusCodes.Status400BadRequest, settings, "<p>" + FormRefusal.Sentence + "</p>");
                return;
            }

            string code = form["code"].ToString();
            if (code.Length > CodeBound)
            {
                // Nothing that long was ever shown to anybody: the same answer as any other code that cannot be used, and nobody is asked.
                await WriteStatusForm(context, settings, client, tokens, cookieName, secure, StatusCodes.Status200OK, NotApprovedSentence);
                return;
            }

            SignUpStatusAnswer answer = await client.StatusAsync(Address(context, settings), code, context.RequestAborted);
            switch (answer.Outcome)
            {
                case "waiting":
                    await WriteStatusForm(context, settings, client, tokens, cookieName, secure, StatusCodes.Status200OK, "Your application is still waiting for an operator. Come back later with the same code.");
                    return;
                case "not_approved":
                    await WriteStatusForm(context, settings, client, tokens, cookieName, secure, StatusCodes.Status200OK, NotApprovedSentence);
                    return;
                case "busy":
                    await WriteStatusForm(context, settings, client, tokens, cookieName, secure, StatusCodes.Status200OK, BusySentence);
                    return;
                case "closed":
                    await WritePage(context, StatusCodes.Status200OK, settings, "<p>" + ClosedSentence + "</p>");
                    return;
                case "approved":
                    await WriteApprovedForm(context, settings, client, tokens, cookieName, secure, StatusCodes.Status200OK, null, code, answer.First, answer.Last);
                    return;
                default:
                    await WritePage(context, StatusCodes.Status503ServiceUnavailable, settings, "<p>" + UnavailableSentence + "</p>");
                    return;
            }
        }

        /// <summary>The page of the status form: a fresh cookie and the token of this form. With approval not a mode (or no service to ask) it is the closed page and sets nothing.</summary>
        private static async Task WriteStatusForm(HttpContext context, GridPagesSettings settings, AccountServiceClient client, FormTokens tokens, string cookieName, bool secure, int status, string sentence)
        {
            SignUpOptions options = tokens == null ? SignUpOptions.Closed : await client.GetSignUpOptionsAsync(Address(context, settings), context.RequestAborted);
            if (!options.Modes.Contains("approval"))
            {
                await WritePage(context, StatusCodes.Status200OK, settings, "<p>" + ClosedSentence + "</p>");
                return;
            }

            FormIssue issue = tokens.Issue(StatusFormName);
            context.Response.Headers.Append("Set-Cookie", CookieValue(cookieName, issue.Cookie, secure));
            await WritePage(context, status, settings,
                (sentence == null ? String.Empty : "<p role=\"alert\">" + sentence + "</p>\n")
                + "<p>Enter the application code you were given when you applied.</p>\n"
                + "<form method=\"post\" action=\"status\">\n"
                + "<input type=\"hidden\" name=\"" + FieldName + "\" value=\"" + issue.Field + "\">\n"
                + "<p><label for=\"code\">Application code</label><br><input id=\"code\" name=\"code\" type=\"text\" required autocomplete=\"off\" autocapitalize=\"characters\" spellcheck=\"false\"></p>\n"
                + "<p><button type=\"submit\">Check</button></p>\n"
                + "</form>");
        }

        /// <summary>
        /// The rest of the sign-up form for an approved application: the name it was for, the code, and the password twice, posted to the sign-up form's own address. The cookie and token are those of the sign-up form.
        /// The code and the names are in hidden fields, escaped; they are the visitor's own (or the service's), and the password is never written back.
        /// </summary>
        private static async Task WriteApprovedForm(HttpContext context, GridPagesSettings settings, AccountServiceClient client, FormTokens tokens, string cookieName, bool secure, int status, string sentence, string code, string first, string last)
        {
            bool askTerms = (await client.GetSignUpOptionsAsync(Address(context, settings), context.RequestAborted)).AskTerms;
            FormIssue issue = tokens.Issue(FormName);
            context.Response.Headers.Append("Set-Cookie", CookieValue(cookieName, issue.Cookie, secure));
            string name = String.IsNullOrEmpty(last) ? first : first + " " + last;
            await WritePage(context, status, settings,
                (sentence == null ? String.Empty : "<p role=\"alert\">" + sentence + "</p>\n")
                + "<p>Your application for <strong>" + PageLayout.Encode(name) + "</strong> is approved. Choose a password to make the account.</p>\n"
                + "<form method=\"post\" action=\"../signup\">\n"
                + "<input type=\"hidden\" name=\"" + FieldName + "\" value=\"" + issue.Field + "\">\n"
                + "<input type=\"hidden\" name=\"step\" value=\"finish\">\n"
                + "<input type=\"hidden\" name=\"code\" value=\"" + PageLayout.Encode(code) + "\">\n"
                + "<input type=\"hidden\" name=\"first\" value=\"" + PageLayout.Encode(first) + "\">\n"
                + "<input type=\"hidden\" name=\"last\" value=\"" + PageLayout.Encode(last) + "\">\n"
                + "<p><label for=\"password\">Password</label><br><input id=\"password\" name=\"password\" type=\"password\" required autocomplete=\"new-password\"><br>"
                + "<span class=\"note\">8 to 128 characters.</span></p>\n"
                + "<p><label for=\"password2\">Password again</label><br><input id=\"password2\" name=\"password2\" type=\"password\" required autocomplete=\"new-password\"></p>\n"
                + (askTerms ? TermsBox("../terms") : String.Empty)
                + "<p><button type=\"submit\">Make my account</button></p>\n"
                + "</form>");
        }

        /// <summary>The box that says yes to the terms: never ticked for the visitor, since the tick is the agreement, and a link to the page it is about (<paramref name="address"/> is relative to the form's own address).</summary>
        private static string TermsBox(string address)
        {
            return "<p><input id=\"agree_to_terms\" name=\"agree_to_terms\" type=\"checkbox\" value=\"1\"> <label for=\"agree_to_terms\">I agree to the <a href=\"" + address + "\">terms</a></label></p>\n";
        }

        private static string CookieValue(string cookieName, string cookie, bool secure)
        {
            return cookieName + "=" + cookie + "; path=/; samesite=strict; httponly" + (secure ? "; secure" : String.Empty);
        }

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

        /// <summary>
        /// The form page: a fresh cookie and token, the one sentence (if any) above the fields. The names are not filled in again, and the password never is. With <c>open</c> or <c>invite</c> in force it holds the sign-up
        /// form; with <c>approval</c> in force the form that asks to join; with both kinds, both.
        /// </summary>
        private static async Task WriteForm(HttpContext context, GridPagesSettings settings, FormTokens tokens, string cookieName, bool secure, int status, string sentence, SignUpOptions options)
        {
            bool open = options.Modes.Contains("open");
            bool invite = options.Modes.Contains("invite");
            bool approval = options.Modes.Contains("approval");
            FormIssue issue = tokens.Issue(FormName);
            context.Response.Headers.Append("Set-Cookie", CookieValue(cookieName, issue.Cookie, secure));

            StringBuilder body = new StringBuilder();
            if (sentence != null)
                body.Append("<p role=\"alert\">").Append(sentence).Append("</p>\n");

            if (open || invite)
            {
                // A code is asked for when invite is a mode, and required unless open is one too: with open in force the field is there for those who have one. With approval as the other way in, it is how this form lets you in.
                bool codeRequired = invite && !open;
                if (invite)
                {
                    body.Append("<form method=\"post\" action=\"signup\">\n")
                        .Append("<input type=\"hidden\" name=\"" + FieldName + "\" value=\"" + issue.Field + "\">\n")
                        .Append("<p><label for=\"code\">Invitation code</label><br><input id=\"code\" name=\"code\" type=\"text\"" + (codeRequired ? " required" : String.Empty) + " autocomplete=\"off\" autocapitalize=\"characters\" spellcheck=\"false\"><br>"
                            + "<span class=\"note\">" + (codeRequired ? "You need a code to make an account here." : "If you have a code, enter it.") + " Upper or lower case, with or without dashes.</span></p>\n");
                }
                else
                {
                    body.Append("<form method=\"post\" action=\"signup\">\n")
                        .Append("<input type=\"hidden\" name=\"" + FieldName + "\" value=\"" + issue.Field + "\">\n");
                }

                body.Append("<p><label for=\"first\">First name</label><br><input id=\"first\" name=\"first\" type=\"text\" required autocomplete=\"off\" autocapitalize=\"off\" spellcheck=\"false\"></p>\n")
                    .Append("<p><label for=\"last\">Last name</label><br><input id=\"last\" name=\"last\" type=\"text\" autocomplete=\"off\" autocapitalize=\"off\" spellcheck=\"false\"><br>")
                    .Append("<span class=\"note\">Leave this empty for a single name.</span></p>\n")
                    .Append("<p><label for=\"password\">Password</label><br><input id=\"password\" name=\"password\" type=\"password\" required autocomplete=\"new-password\"><br>")
                    .Append("<span class=\"note\">8 to 128 characters.</span></p>\n")
                    .Append("<p><label for=\"password2\">Password again</label><br><input id=\"password2\" name=\"password2\" type=\"password\" required autocomplete=\"new-password\"></p>\n")
                    .Append(options.AskTerms ? TermsBox("terms") : String.Empty)
                    .Append("<p><button type=\"submit\">Make my account</button></p>\n")
                    .Append("</form>");
            }

            if (approval)
            {
                if (open || invite)
                    body.Append("\n<h2>No code? Ask to join</h2>\n");
                body.Append("<form method=\"post\" action=\"signup\">\n")
                    .Append("<input type=\"hidden\" name=\"" + FieldName + "\" value=\"" + issue.Field + "\">\n")
                    .Append("<input type=\"hidden\" name=\"step\" value=\"apply\">\n")
                    .Append("<p><label for=\"first2\">First name</label><br><input id=\"first2\" name=\"first\" type=\"text\" required autocomplete=\"off\" autocapitalize=\"off\" spellcheck=\"false\"></p>\n")
                    .Append("<p><label for=\"last2\">Last name</label><br><input id=\"last2\" name=\"last\" type=\"text\" autocomplete=\"off\" autocapitalize=\"off\" spellcheck=\"false\"><br>")
                    .Append("<span class=\"note\">Leave this empty for a single name.</span></p>\n");
                if (options.AskNote)
                {
                    body.Append("<p><label for=\"note\">A note for the operator (optional)</label><br><textarea id=\"note\" name=\"note\" rows=\"4\" maxlength=\"500\" autocomplete=\"off\"></textarea><br>")
                        .Append("<span class=\"note\">Up to 500 characters.</span></p>\n");
                }
                body.Append("<p><button type=\"submit\">Ask to join</button></p>\n")
                    .Append("</form>\n")
                    .Append("<p>Applied already? <a href=\"signup/status\">Check your application</a>.</p>");
            }

            await WritePage(context, status, settings, body.ToString());
        }

        /// <summary>The posted form when the cookie and the token field go together for this form and this hour; otherwise null.</summary>
        private static async Task<IFormCollection> FormWithTheToken(HttpContext context, FormTokens tokens, string cookieName, string formName = FormName)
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
            return field.Count == 1 && tokens.Verify(formName, cookie, field[0]) ? form : null;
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
