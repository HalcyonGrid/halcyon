using System;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace Halcyon.GridPages
{
    /// <summary>
    /// The browser session's cookie and the shape of the values around it (ADR 0051 decisions 10.2, 10.4 and 10.6). The login service makes the values (32 random bytes, 43 characters of base64url); the pages only carry them, so a
    /// value of any other shape is never sent on to anyone, and a cookie header that is not exactly one such cookie is a visitor with no session.
    /// </summary>
    internal static class SessionCookie
    {
        public const string Name = "halcyon_session";

        /// <summary>The name of a page session's cookie on an <c>https</c> grid (review L6 of item C6); the pages read either name.</summary>
        public const string HostName = "__Host-halcyon_session";

        /// <summary>The hidden field of the sign-out form that holds the session's anti-forgery value.</summary>
        public const string AntiForgeryField = "anti_forgery";

        private const int ValueLength = 43;

        /// <summary>True for exactly what the login service makes: 43 characters of the URL-safe alphabet.</summary>
        public static bool LooksLikeValue(string text)
        {
            if (text == null || text.Length != ValueLength)
                return false;
            foreach (char c in text)
            {
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_'))
                    return false;
            }
            return true;
        }

        /// <summary>
        /// The session value in the request's <c>Cookie</c> headers, or null. Two names are read (<see cref="HostName"/> and <see cref="Name"/>), and <b>the <c>__Host-</c> one wins</b>: a browser never lets a sibling sub-domain, or a page
        /// served over plain <c>http</c>, set a cookie with that prefix, but it lets either plant the plain name, so a request that carries both is read by the one that cannot be planted, and the plain one is ignored whatever it holds.
        /// If the <c>__Host-</c> name is present at all the answer is its alone (a value of the wrong shape, or the name twice, is no session: the plain cookie is not a way round it). Otherwise the plain name is read, and it is null for
        /// one that is named twice (a request that is not a browser's own is not trusted to say which) and for a value that is not of the shape the login service makes. Every null is a visitor with no session, and none costs a call.
        /// </summary>
        public static string FromRequest(HttpContext context)
        {
            int hostCount = Count(context, HostName, out string hostValue);
            if (hostCount > 0)
                return hostCount == 1 && LooksLikeValue(hostValue) ? hostValue : null;

            int count = Count(context, Name, out string value);
            return count == 1 && LooksLikeValue(value) ? value : null;
        }

        /// <summary>How many cookies of this name the request has, and the value of the last.</summary>
        private static int Count(HttpContext context, string name, out string value)
        {
            int count = 0;
            value = null;
            foreach (string header in context.Request.Headers.Cookie)
            {
                if (header == null)
                    continue;
                foreach (string part in header.Split(';'))
                {
                    string pair = part.Trim();
                    int equals = pair.IndexOf('=');
                    if (equals < 0 || !String.Equals(pair.Substring(0, equals), name, StringComparison.Ordinal))
                        continue;
                    count++;
                    value = pair.Substring(equals + 1);
                }
            }
            return count;
        }

        /// <summary>
        /// The one <c>Set-Cookie</c> value of a viewer-token session: <c>halcyon_session=&lt;value&gt;; Path=/; Secure; HttpOnly; SameSite=Strict</c>, and without <c>Secure</c> only when the pages' own address is <c>http</c>. The value is
        /// followed by a <c>;</c> because the viewer drops a cookie that has none. The viewer carries only the name and the value into its browser, marks the cookie Secure and HttpOnly itself and drops <c>SameSite</c>,
        /// so nothing here relies on the attributes (ADR 10.6); they are for any client that is given the header directly. <b>The name stays plain</b> for the viewer's sake: it parses exactly this one.
        /// </summary>
        public static string Header(string value, bool secure)
        {
            return Name + "=" + value + "; Path=/" + (secure ? "; Secure" : String.Empty) + "; HttpOnly; SameSite=Strict";
        }

        /// <summary>
        /// The <c>Set-Cookie</c> value of a session the sign-in page made. On an <c>https</c> grid (<paramref name="https"/>) it is <c>__Host-halcyon_session=&lt;value&gt;; Path=/; Secure; HttpOnly; SameSite=Strict</c>: the prefix makes the
        /// browser take it only over https, with no <c>Domain</c> and <c>Path=/</c>, and refuse one that a sibling sub-domain or an insecure page sets (review L6 of item C6), so a page session cannot be planted from outside. The viewer never
        /// handles this cookie, so it has no need of the plain name. On a plain-<c>http</c> grid (a developer's) the prefix cannot be had and the name is the plain one, as for the viewer's.
        /// </summary>
        public static string PageHeader(string value, bool https, bool secure)
        {
            return https ? HostName + "=" + value + "; Path=/; Secure; HttpOnly; SameSite=Strict" : Header(value, secure);
        }

        /// <summary>The value that asks a browser to forget the plain cookie, sent when the visitor signs out.</summary>
        public static string Cleared(bool secure)
        {
            return Name + "=; Path=/; Expires=Thu, 01 Jan 1970 00:00:00 GMT; Max-Age=0" + (secure ? "; Secure" : String.Empty) + "; HttpOnly; SameSite=Strict";
        }

        /// <summary>The value that asks a browser to forget the <c>__Host-</c> cookie: <c>Secure</c> and <c>Path=/</c> with no <c>Domain</c>, as the prefix requires.</summary>
        public static string ClearedHost()
        {
            return HostName + "=; Path=/; Expires=Thu, 01 Jan 1970 00:00:00 GMT; Max-Age=0; Secure; HttpOnly; SameSite=Strict";
        }

        /// <summary>
        /// Asks the browser to forget the session cookie, whichever of the two names it sent (both, if it sent both): a visitor who signs out of a page session has the <c>__Host-</c> one, one signed in by the viewer's token has the plain
        /// one. With neither in the request the plain one is cleared, as it always was.
        /// </summary>
        public static void Clear(HttpContext context, bool secure)
        {
            bool host = Count(context, HostName, out _) > 0;
            bool plain = Count(context, Name, out _) > 0;
            if (host)
                context.Response.Headers.Append("Set-Cookie", ClearedHost());
            if (plain || !host)
                context.Response.Headers.Append("Set-Cookie", Cleared(secure));
        }

        /// <summary>True unless the pages' own address is plain <c>http</c>: an empty or <c>https</c> address gets the attribute.</summary>
        public static bool IsSecure(GridPagesSettings settings)
        {
            return !settings.PublicUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Two values equal, compared in time that does not depend on where they differ (the anti-forgery value, ADR 11.2).</summary>
        public static bool FixedTimeEquals(string a, string b)
        {
            return a != null && b != null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
        }
    }
}
