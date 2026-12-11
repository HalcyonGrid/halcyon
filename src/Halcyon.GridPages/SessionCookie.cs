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
        /// The session value in the request's <c>Cookie</c> headers, or null. Null for no such cookie, for one that is named twice (a request that is not a browser's own is not trusted to say which), and for a value that is not of
        /// the shape the login service makes: all three are a visitor with no session, and none costs a call.
        /// </summary>
        public static string FromRequest(HttpContext context)
        {
            string found = null;
            foreach (string header in context.Request.Headers.Cookie)
            {
                if (header == null)
                    continue;
                foreach (string part in header.Split(';'))
                {
                    string pair = part.Trim();
                    int equals = pair.IndexOf('=');
                    if (equals < 0 || !String.Equals(pair.Substring(0, equals), Name, StringComparison.Ordinal))
                        continue;
                    if (found != null)
                        return null;
                    found = pair.Substring(equals + 1);
                }
            }

            return LooksLikeValue(found) ? found : null;
        }

        /// <summary>
        /// The one <c>Set-Cookie</c> value of a good sign-in: <c>halcyon_session=&lt;value&gt;; Path=/; Secure; HttpOnly; SameSite=Strict</c>, and without <c>Secure</c> only when the pages' own address is <c>http</c>. The value is
        /// followed by a <c>;</c> because the viewer drops a cookie that has none. The viewer carries only the name and the value into its browser, marks the cookie Secure and HttpOnly itself and drops <c>SameSite</c>,
        /// so nothing here relies on the attributes (ADR 10.6); they are for any client that is given the header directly.
        /// </summary>
        public static string Header(string value, bool secure)
        {
            return Name + "=" + value + "; Path=/" + (secure ? "; Secure" : String.Empty) + "; HttpOnly; SameSite=Strict";
        }

        /// <summary>The value that asks a browser to forget the cookie, sent when the visitor signs out.</summary>
        public static string Cleared(bool secure)
        {
            return Name + "=; Path=/; Expires=Thu, 01 Jan 1970 00:00:00 GMT; Max-Age=0" + (secure ? "; Secure" : String.Empty) + "; HttpOnly; SameSite=Strict";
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
