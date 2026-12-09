using System;
using System.Security.Cryptography;
using System.Text;

namespace Halcyon.GridPages
{
    /// <summary>A cookie value and the form field that goes with it, made for one form.</summary>
    internal sealed record FormIssue(string Cookie, string Field);

    /// <summary>
    /// The form token (ADR 0051 decision 4.6): a stranger's <c>POST</c> changes nothing unless it proves its form was fetched from here. A form page sets a random cookie for the pages' host (32 random bytes,
    /// <c>HttpOnly</c>, <c>SameSite=Strict</c>) and puts in the form an HMAC of that cookie, the form's name and the hour, under a key derived from the account service token. A <c>POST</c> that carries both,
    /// and whose field is the one the cookie, the form and the current or the previous hour give, is a form this process made; one that does not (a cookie of another browser, a field of another form, a stale
    /// hour, a guess) is refused. No state: every copy of the pages works the answer out from the cookie and the key, so any copy behind a balancer verifies what any other issued (AGENTS.md rule 13).
    /// It is a proof of origin and not a login: it does not say who the visitor is.
    /// </summary>
    internal sealed class FormTokens
    {
        private const string Purpose = "halcyon grid pages form token v1";

        private readonly byte[] m_key;
        private readonly TimeProvider m_time;

        public FormTokens(string accountServiceToken, TimeProvider time)
        {
            if (String.IsNullOrEmpty(accountServiceToken))
                throw new ArgumentException("A form token needs the account service token to derive its key from.", nameof(accountServiceToken));

            // A key of its own, so the secret itself is never an HMAC key for anything a browser can see the result of.
            m_key = HMACSHA256.HashData(Encoding.UTF8.GetBytes(accountServiceToken), Encoding.UTF8.GetBytes(Purpose));
            m_time = time ?? TimeProvider.System;
        }

        /// <summary>A new cookie value and the field for <paramref name="form"/> that goes with it, good for this hour and the next.</summary>
        public FormIssue Issue(string form)
        {
            string cookie = Base64Url(RandomNumberGenerator.GetBytes(32));
            return new FormIssue(cookie, FieldFor(form, cookie));
        }

        /// <summary>The field that proves <paramref name="cookie"/> for <paramref name="form"/> in the current hour.</summary>
        public string FieldFor(string form, string cookie)
        {
            return FieldFor(form, cookie, Hour());
        }

        /// <summary>True when <paramref name="field"/> is the field of <paramref name="cookie"/> and <paramref name="form"/> for this hour or the one before (a form opened at 12:59 is still good at 13:30).</summary>
        public bool Verify(string form, string cookie, string field)
        {
            if (String.IsNullOrEmpty(cookie) || String.IsNullOrEmpty(field) || cookie.Length > 128 || field.Length > 128)
                return false;

            long hour = Hour();
            bool current = Equal(field, FieldFor(form, cookie, hour));
            bool previous = Equal(field, FieldFor(form, cookie, hour - 1));
            return current | previous;
        }

        private long Hour()
        {
            return m_time.GetUtcNow().ToUnixTimeSeconds() / 3600;
        }

        private string FieldFor(string form, string cookie, long hour)
        {
            byte[] data = Encoding.UTF8.GetBytes(form + "\n" + cookie + "\n" + hour.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return Base64Url(HMACSHA256.HashData(m_key, data));
        }

        private static bool Equal(string a, string b)
        {
            return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
        }

        private static string Base64Url(byte[] bytes)
        {
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }
    }
}
