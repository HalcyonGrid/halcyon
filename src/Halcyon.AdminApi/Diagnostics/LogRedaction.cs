using System;
using System.Text.RegularExpressions;

namespace Halcyon.AdminApi.Diagnostics
{
    /// <summary>
    /// The redaction rule of the log stream (<c>GET /v1/diagnostics/log</c>, ADR 0037, brief 43 stage 4). A process's log is written by code from every corner of Halcyon and by
    /// libraries, and a line can carry what its author never meant it to: a capability URL, a bearer token, a connection string with its password, a password hash, an exception
    /// message that quotes an argument. "Do not log secrets" is the rule for code; this is the rule at the one place the log leaves the process, so that a mistake elsewhere does not
    /// become a leak through the API.
    ///
    /// <b>The rule</b>: every line is cleaned <i>before</i> it is kept in the stream's scrollback or sent, by these steps in order, each replacing what it finds with
    /// <c>[redacted: kind]</c>:
    /// <list type="number">
    /// <item><description>a PEM private key block;</description></item>
    /// <item><description>a capability path: everything after <c>/CAPS/</c> (or <c>CAPS/</c> after a non-word character), <c>/cap/</c>, <c>/lslhttp/</c>, <c>/lslhttps/</c>, <c>/offline-hook/</c> or <c>/offline_hook/</c> (also percent-encoded) up to a space, quote or bracket: the viewer's, Aperture's and the inventory service's capabilities, a script's URL and the offline hook's secret;</description></item>
    /// <item><description>a JSON web token (<c>eyJ...</c>), a <c>Bearer</c> credential (<c>Bearer x</c> or <c>bearer: x</c>), a <c>Digest</c> credential (all its pairs), an <c>authorization:</c> header's value;</description></item>
    /// <item><description>the user and password of a URL (<c>scheme://user:password@host</c>);</description></item>
    /// <item><description>a connection string: two or more <c>key=value;</c> pairs whose keys are connection keys (<c>Server</c>, <c>Database</c>, <c>Uid</c>, <c>Pwd</c> ...), the whole run, host included;</description></item>
    /// <item><description>the value of a secret-named key (<c>key=value</c>, <c>key: value</c>, <c>"key":"value"</c>) where the name contains password, passwd, pwd, secret, token, key, credential, connection, authorization, hash, salt, signature, session or circuit anywhere in it and in any case, or is exactly <c>ses</c> or <c>sid</c>;</description></item>
    /// <item><description>an invitation, application or password reset code: the value of a key named <c>invite code</c>, <c>application code</c> or <c>reset code</c>, the value of a key named <c>code</c> that has the code's shape (20 letters and digits), or four groups of five joined by dashes;</description></item>
    /// <item><description>a two-factor code (ADR 0051 decision 12, brief 123 item C5 stage 1): the value of a key named <c>code</c>, <c>totp</c>, <c>otp</c> or <c>passcode</c> (with up to 20 characters before it) that has a code's shape, six digits with at most a space or a dash in the middle; the value of a key named <c>recovery code</c> (any value: a typed wrong one is whatever the resident typed); or the recovery code's shape on its own, four groups of four letters and digits joined by dashes (a UUID is not this shape);</description></item>
    /// <item><description>a password hash in its encoded form (<c>$argon2id$...</c>, <c>$2b$...</c>, <c>$6$...</c>);</description></item>
    /// <item><description>a secret-sized blob: 40 or more characters of base64 or base64url that mix letters and digits (an admin API token is 64), or 40 or more hexadecimal digits (a SHA-1, SHA-256 or longer digest);</description></item>
    /// <item><description>an email address.</description></item>
    /// </list>
    /// A line the rule cannot check within its time limit (a pathological line) is replaced whole by <see cref="Unchecked"/>: it fails closed. A line is cut to a bounded length by the
    /// feed first, back to the last whitespace, so a cut never leaves the front half of a secret.
    ///
    /// <b>What it cannot do</b>: it recognises shapes, not secrets. A secret with no shape (a short password in a sentence, "the password is hunter2"; a capability that is a bare UUID with
    /// no path around it; a 32-digit hexadecimal hash with no key before it, which is also what a dashless UUID looks like) passes. Those are the log statement's to avoid, and the
    /// reason code never logs them; the rule is the net under that convention, not a replacement for it. It errs towards redacting too much (a word like "monkey=" holds "key").
    /// </summary>
    public static class LogRedaction
    {
        /// <summary>What replaces a line the rule could not check in time.</summary>
        public const string Unchecked = "[redacted: line not checked]";

        private static readonly TimeSpan s_limit = TimeSpan.FromMilliseconds(250);

        private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled;

        private static string Mark(string kind)
        {
            return "[redacted: " + kind + "]";
        }

        private static Regex Make(string pattern, RegexOptions extra = RegexOptions.None)
        {
            return new Regex(pattern, Options | extra, s_limit);
        }

        private static readonly Regex s_privateKey = Make(@"-----BEGIN [A-Z ]*PRIVATE KEY-----.*?(?:-----END [A-Z ]*PRIVATE KEY-----|\z)", RegexOptions.Singleline);

        // The path after a capability prefix, to the first space, quote, bracket or angle bracket. At least one character, so a prefix mentioned on its own is left alone.
        private static readonly Regex s_capability = Make(@"(?<prefix>(?:/|%2F|(?<![A-Za-z0-9_\-./]))(?:CAPS?|lslhttps?|offline[-_]hook)(?:/|%2F))(?<rest>[^\s""'<>\)\]\}\[]+)");

        private static readonly Regex s_jwt = Make(@"\beyJ[A-Za-z0-9_\-]{5,}\.[A-Za-z0-9_\-]{5,}\.[A-Za-z0-9_\-]*");

        private static readonly Regex s_bearer = Make(@"(?<scheme>\bbearer(?:[ \t]*[:=][ \t]*|\s+))(?<credential>[A-Za-z0-9._~+/=\-]{6,})");

        // authorization: Digest a="x", b="y", response="z": the scheme word, then name=value pairs, quoted values with backslash escapes, separated by commas or spaces. All of it is the credential.
        private const string DigestPair = @"[A-Za-z][\w\-]{0,40}=(?:""(?:[^""\\\r\n]|\\.){0,512}""|[^\s,""]{0,512})";

        private static readonly Regex s_digest = Make(@"(?<scheme>\bdigest[ \t]+)" + DigestPair + @"(?:(?:[ \t]*,[ \t]*|[ \t]+)" + DigestPair + @"){0,39}");

        // authorization: Basic xxx (the scheme word, then the credential), or authorization: xxx
        private static readonly Regex s_authorization = Make(@"(?<head>\bauthorization[""']?\s*[:=]\s*[""']?)(?!(?:[A-Za-z]{2,20}\s+)?\[redacted)(?:[A-Za-z]{2,20}\s+)?[^\s""',;]+");

        private static readonly Regex s_userInfo = Make(@"(?<scheme>\b[A-Za-z][A-Za-z0-9+.\-]{0,30}://)[^/\s@""']{1,200}@");

        private const string ConnectionKeys = @"server|data source|datasource|host|hostname|database|initial catalog|uid|user id|userid|username|user|port|pwd|password|passwd|ssl ?mode|ssl|charset|allow user variables|allowuservariables|persist security info|connection ?timeout|default command timeout|abortconnect|defaultdatabase|endpoints?";

        private static readonly Regex s_connectionString = Make(@"(?<![\w])(?:(?:" + ConnectionKeys + @")[ \t]*=[ \t]*[^;\r\n]*(?:;[ \t]*|$)){2,}", RegexOptions.Multiline);

        // key = value where the key's name holds a secret word (at most 40 characters of name either side, so a long run of word characters costs a bounded amount).
        private static readonly Regex s_keyValue = Make(
            @"(?<![\w.\-])(?<key>[""']?(?:[\w.\-]{0,40}(?:password|passwd|pwd|secret|token|key|credential|connection|authorization|hash|salt|signature|session|sessid|circuit)[\w.\-]{0,40}|ses|sid)[""']?)(?<sep>[ \t]*[:=][ \t]*)(?!\[redacted)(?<value>""(?:[^""\\\r\n]|\\.)*""|'(?:[^'\\\r\n]|\\.)*'|[^\s;,&""')\]}]+)");

        // An invitation code (ADR 0051 decision 5, brief 123 item C1 stage 3): 20 characters of letters and digits, typed in any case with spaces or dashes between. A key that says "invite code" takes any value after it (a typed
        // wrong code is whatever the resident typed); a key that is only "code" takes one that has the code's shape, so that "exit code=1" is left alone. The shape on its own, four groups of five joined by dashes, is the third.
        private static readonly Regex s_inviteCodeKey = Make(@"(?<![\w.\-])(?<key>[""']?(?:invite|application|reset)[ _\-]?code[""']?)(?<sep>[ \t]*[:=][ \t]*[""']?)(?!\[redacted)(?:[0-9A-Za-z](?:[ \t\-]{0,2}[0-9A-Za-z]){19}|[^\s""',;}\]]+)");

        private static readonly Regex s_codeKey = Make(@"(?<![\w.\-])(?<key>[""']?code[""']?)(?<sep>[ \t]*[:=][ \t]*[""']?)[0-9A-Za-z](?:[ \t\-]{0,2}[0-9A-Za-z]){19}(?![0-9A-Za-z])");

        private static readonly Regex s_codeShape = Make(@"(?<![0-9A-Za-z\-])[0-9A-Za-z]{5}(?:-[0-9A-Za-z]{5}){3}(?![0-9A-Za-z\-])");

        // A two-factor code (ADR 0051 decision 12): six digits, typed with a space or a dash in the middle. Only behind a key that names a code, so that "status code: 404", "exit code=123" and a TOTP step number are left alone.
        private static readonly Regex s_twoFactorCodeKey = Make(@"(?<![\w.\-])(?<key>[""']?[\w\-]{0,20}(?:code|totp|otp|passcode)[""']?)(?<sep>[ \t]*[:=][ \t]*[""']?)[0-9]{3}[ \t\-]?[0-9]{3}(?![0-9])");

        // A recovery code: the key that says so takes any value, and the shape (four groups of four, as it is shown) is the net for one that is logged without its key. Not inside a longer run of letters, digits and dashes, so a UUID is no code.
        private static readonly Regex s_recoveryCodeKey = Make(@"(?<![\w.\-])(?<key>[""']?recovery[ _\-]?code[""']?)(?<sep>[ \t]*[:=][ \t]*[""']?)(?!\[redacted)[^\s""',;}\]]+");

        private static readonly Regex s_recoveryCodeShape = Make(@"(?<![0-9A-Za-z\-])[0-9A-Za-z]{4}(?:-[0-9A-Za-z]{4}){3}(?![0-9A-Za-z\-])");

        private static readonly Regex s_hash = Make(@"\$argon2(?:id|i|d)\$[^\s""']+|\$(?:1|2[abxy]?|5|6|y|7)\$[./A-Za-z0-9$,=]{6,}");

        private static readonly Regex s_blob = Make(@"(?<![A-Za-z0-9_\-])[A-Za-z0-9_\-]{40,}(?![A-Za-z0-9_\-])");

        // Standard base64, which may hold + and /: not one that starts with a slash (a path), and one that has a + or / inside or ends in =.
        private static readonly Regex s_base64 = Make(@"(?<![A-Za-z0-9+/=_\-])[A-Za-z0-9+_\-][A-Za-z0-9+/_\-]{38,}={0,2}(?![A-Za-z0-9+/=_\-])");

        private static readonly Regex s_hex = Make(@"(?<![A-Za-z0-9_\-])[0-9a-f]{40,}(?![A-Za-z0-9_\-])");

        private static readonly Regex s_email = Make(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+(?:\.[A-Za-z0-9\-]+)+");

        /// <summary>The line with everything the rule recognises as a secret replaced; null for null. A line that cannot be checked in time is replaced whole by <see cref="Unchecked"/>.</summary>
        public static string Redact(string text)
        {
            if (String.IsNullOrEmpty(text))
                return text;

            try
            {
                text = s_privateKey.Replace(text, Mark("private key"));
                text = s_capability.Replace(text, "${prefix}" + Mark("capability"));
                text = s_jwt.Replace(text, Mark("token"));
                text = s_bearer.Replace(text, "${scheme}" + Mark("token"));
                text = s_digest.Replace(text, "${scheme}" + Mark("credential"));
                text = s_authorization.Replace(text, "${head}" + Mark("credential"));
                text = s_userInfo.Replace(text, "${scheme}" + Mark("credential") + "@");
                text = s_connectionString.Replace(text, Mark("connection string"));
                text = s_keyValue.Replace(text, "${key}${sep}" + Mark("secret"));
                text = s_inviteCodeKey.Replace(text, "${key}${sep}" + Mark("invitation code"));
                text = s_codeKey.Replace(text, "${key}${sep}" + Mark("invitation code"));
                text = s_codeShape.Replace(text, Mark("invitation code"));
                text = s_twoFactorCodeKey.Replace(text, "${key}${sep}" + Mark("code"));
                text = s_recoveryCodeKey.Replace(text, "${key}${sep}" + Mark("recovery code"));
                text = s_recoveryCodeShape.Replace(text, Mark("recovery code"));
                text = s_hash.Replace(text, Mark("password hash"));
                text = s_blob.Replace(text, MixedLettersAndDigits);
                text = s_base64.Replace(text, Base64);
                text = s_hex.Replace(text, Mark("digest"));
                text = s_email.Replace(text, Mark("email"));
                return text;
            }
            catch (RegexMatchTimeoutException)
            {
                return Unchecked;
            }
        }

        private static string MixedLettersAndDigits(Match match)
        {
            return HasLetterAndDigit(match.Value) ? Mark("token") : match.Value;
        }

        private static string Base64(Match match)
        {
            string value = match.Value;
            bool shaped = value.Contains('+') || value.Contains('/') || value.EndsWith('=');
            return shaped && HasLetterAndDigit(value) ? Mark("token") : value;
        }

        private static bool HasLetterAndDigit(string value)
        {
            bool letter = false, digit = false;
            foreach (char c in value)
            {
                if (c >= '0' && c <= '9')
                    digit = true;
                else if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))
                    letter = true;
                if (letter && digit)
                    return true;
            }
            return false;
        }
    }
}
