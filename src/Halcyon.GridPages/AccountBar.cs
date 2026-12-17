using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Halcyon.GridPages
{
    /// <summary>What the layout adds to a page for one request: the line itself, and whether the request had a good session (a page that names a resident is never stored by a shared cache).</summary>
    internal sealed record AccountBarState(string Html, bool SignedIn);

    /// <summary>
    /// The sign-in line of the shared layout (ADR 0051, the note of 2026-12-15, brief 123 item C6): "Sign in" for a visitor with no session, "Signed in as &lt;name&gt;" and the sign-out button for one with a session. It is there
    /// <b>only while the user server says the sign-in page is on</b> (<see cref="SignInIsOnAsync"/>; with it off nothing is added to any page and no header changes, so every page is what it was). The switch is asked of the user server and
    /// kept for <see cref="OptionsLife"/> by each copy, so a page with no cookie costs no question of its own; only a request that carries a <c>halcyon_session</c> cookie of the right shape costs a session check (the same
    /// one the account page makes, and the same one-second memory of unknown cookies), and those are limited to <see cref="FreshChecksPerSecond"/> a second for the copy and stop for <see cref="CouldNotAskLife"/> after one that could not be answered.
    /// </summary>
    internal sealed class AccountBar
    {
        /// <summary>How long a copy of the pages keeps the user server's answer to "is the sign-in page on?".</summary>
        public static readonly TimeSpan OptionsLife = TimeSpan.FromSeconds(15);

        /// <summary>The pages a sign-in may return to: the pages' own <c>GET</c> pages, by exact path. Nothing else is ever a return path.</summary>
        private static readonly string[] ReturnPaths = { "/splash", "/terms", "/about", "/help", "/destinations", "/status", "/signup", "/password-reset", "/account" };

        public const string DefaultReturn = "/account";

        /// <summary>
        /// How many session checks of cookies the one-second memory does not hold one copy of the pages makes in a second for the layout's line. Past it the line is the "Sign in" link with no question, so a flood of requests with
        /// made-up cookies costs the user server at most this many reads a second and no page waits on one (review L2 of item C6). A real visitor sends one cookie, which the memory and this limit never touch twice.
        /// </summary>
        public const int FreshChecksPerSecond = 50;

        /// <summary>How long a copy asks no more session questions after one could not be answered (the user server is slow or down): a short negative memory, so one wait a second is the most a failing user server costs.</summary>
        public static readonly TimeSpan CouldNotAskLife = TimeSpan.FromSeconds(1);

        private readonly AccountServiceClient m_client;
        private readonly UnknownSessions m_unknown;
        private readonly TimeProvider m_time;
        private readonly object m_lock = new object();
        private long m_until;
        private bool m_on;
        private Task<bool> m_pending;
        private long m_windowStart = Int64.MinValue / 2;
        private int m_taken;
        private long m_couldNotAskUntil;

        public AccountBar(AccountServiceClient client, UnknownSessions unknown, TimeProvider time)
        {
            m_client = client ?? throw new ArgumentNullException(nameof(client));
            m_unknown = unknown ?? throw new ArgumentNullException(nameof(unknown));
            m_time = time ?? TimeProvider.System;
        }

        /// <summary>The bar of the request's services, or null when there is none (a test that builds no pages).</summary>
        public static AccountBar Of(HttpContext context)
        {
            return context.RequestServices?.GetService<AccountBar>();
        }

        /// <summary>
        /// True while the user server says the sign-in page is on. Asked at most once in <see cref="OptionsLife"/> for the process; a failure to ask is "off" for that time, so a user server that is down costs one call every
        /// few seconds and not one for each page.
        /// </summary>
        public Task<bool> SignInIsOnAsync(CancellationToken cancel)
        {
            long now = m_time.GetUtcNow().ToUnixTimeMilliseconds();
            lock (m_lock)
            {
                if (now < m_until)
                    return Task.FromResult(m_on);

                // One question at a time: requests that arrive while it is out share its answer, so a user server that does not answer costs one call (and one wait) in each window, not one for each page.
                if (m_pending != null)
                    return m_pending;
                Task<bool> started = AskAsync(now);
                if (!started.IsCompleted)
                    m_pending = started;
                return started;
            }
        }

        private async Task<bool> AskAsync(long now)
        {
            bool on;
            try
            {
                // Not the visitor's own token: the question is about nobody, and a visitor who goes away must not cancel it for the others.
                on = await m_client.SignInIsOnAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                on = false;
            }

            lock (m_lock)
            {
                m_on = on;
                m_until = Math.Max(now, m_time.GetUtcNow().ToUnixTimeMilliseconds()) + (long)OptionsLife.TotalMilliseconds;
                m_pending = null;
            }
            return on;
        }

        /// <summary>
        /// The line for the page at <paramref name="path"/> (a path of the pages, <c>/terms</c>): null while the sign-in page is off. With a cookie of the right shape the session is checked (a good one is "Signed in as"); with none, or
        /// one that is no session, the line is the link, which is the same for every such visitor.
        /// </summary>
        public async Task<AccountBarState> StateAsync(HttpContext context, string path)
        {
            if (!await SignInIsOnAsync(context.RequestAborted).ConfigureAwait(false))
                return null;

            string up = PageLayout.Up(path);
            string session = SessionCookie.FromRequest(context);
            if (session != null && !m_unknown.IsUnknown(session) && TryTakeCheck())
            {
                SessionCheckAnswer who = await SessionEndpoints.Check(session, m_client, m_unknown, context.RequestAborted).ConfigureAwait(false);
                if (who.Outcome == "ok")
                    return new AccountBarState(SignedIn(up, who), true);
                if (who.Outcome == "unavailable")
                    CouldNotAsk();
            }

            return new AccountBarState(SignedOut(up, path), false);
        }

        /// <summary>Whether this request may ask the user server about its cookie: not while a question could not be answered a moment ago, and not past <see cref="FreshChecksPerSecond"/> in the second.</summary>
        private bool TryTakeCheck()
        {
            long now = m_time.GetUtcNow().ToUnixTimeMilliseconds();
            lock (m_lock)
            {
                if (now < m_couldNotAskUntil)
                    return false;
                if (now - m_windowStart >= 1000 || now < m_windowStart)
                {
                    m_windowStart = now;
                    m_taken = 0;
                }
                if (m_taken >= FreshChecksPerSecond)
                    return false;
                m_taken++;
                return true;
            }
        }

        private void CouldNotAsk()
        {
            long now = m_time.GetUtcNow().ToUnixTimeMilliseconds();
            lock (m_lock)
                m_couldNotAskUntil = now + (long)CouldNotAskLife.TotalMilliseconds;
        }

        /// <summary>
        /// The line for a page that is already sent with the headers of a form page (no store, the form policy): the sign-up and password reset pages. Null while the sign-in page is off or when the process has no bar.
        /// </summary>
        public static async Task<string> LineAsync(HttpContext context)
        {
            AccountBar bar = Of(context);
            if (bar == null)
                return null;
            AccountBarState state = await bar.StateAsync(context, context.Request.Path.Value ?? "/").ConfigureAwait(false);
            return state?.Html;
        }

        /// <summary>The link of a visitor with no session. The page it comes from is the return path, escaped as a query value.</summary>
        public static string SignedOut(string up, string path)
        {
            // A page asked for with a trailing slash is the same page (routing ignores the slash), so it is returned to as the page.
            string page = path.Length > 1 ? path.TrimEnd('/') : path;
            string next = ReturnPaths.Contains(page, StringComparer.Ordinal) ? "?next=" + Uri.EscapeDataString(page) : String.Empty;
            return "<p class=\"note\"><a href=\"" + up + "account/sign-in" + next + "\">Sign in</a></p>";
        }

        /// <summary>The name and the sign-out button of a visitor with a session. The name came from the account service and is escaped, as is the anti-forgery value (43 characters of base 64 URL, but not trusted to be).</summary>
        public static string SignedIn(string up, SessionCheckAnswer who)
        {
            return "<p class=\"note\">Signed in as <strong>" + PageLayout.Encode(who.Name) + "</strong>. <a href=\"" + up + "account\">Your account</a></p>\n"
                + "<form method=\"post\" action=\"" + up + "account/sign-out\"><input type=\"hidden\" name=\"" + SessionCookie.AntiForgeryField + "\" value=\"" + PageLayout.Encode(who.AntiForgery) + "\"><button type=\"submit\">Sign out</button></form>";
        }

        /// <summary>
        /// The page a sign-in returns to, from what a visitor's request said: exactly one of the pages' own <c>GET</c> pages, by its whole path, or <see cref="DefaultReturn"/>. Anything else (another site, a scheme, a host,
        /// <c>//</c> or <c>/\</c> at the start, a query, a fragment, a control character, an encoded dot or slash, a path that is not one of the list) is the default, so the value that is carried, redirected to and printed is
        /// always one of the nine and never what the visitor sent.
        /// </summary>
        public static string ReturnPath(string requested)
        {
            if (requested == null)
                return DefaultReturn;
            foreach (string known in ReturnPaths)
            {
                if (String.Equals(requested, known, StringComparison.Ordinal))
                    return known;
            }
            return DefaultReturn;
        }

        /// <summary>The address to redirect to from <c>/account/sign-in</c>: relative, so it works wherever a proxy serves the pages, and climbing from the path as asked (<see cref="PageLayout.UpFrom"/>), with or without a trailing slash. <paramref name="path"/> is one of <see cref="ReturnPath"/>'s results.</summary>
        public static string RedirectTo(HttpContext context, string path)
        {
            return PageLayout.UpFrom(context) + ReturnPath(path).TrimStart('/');
        }

        /// <summary>The same line for a page whose cache headers the caller sets: adds <c>Vary: Cookie</c> so no shared cache hands a page made for one cookie to a visitor with another.</summary>
        public static void VaryOnCookie(HttpContext context)
        {
            context.Response.Headers.Append("Vary", "Cookie");
        }
    }
}
