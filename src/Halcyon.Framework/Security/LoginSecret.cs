using System;
using System.Security.Cryptography;
using System.Text;

namespace Halcyon.Security
{
    /// <summary>
    /// The value the server verifies a login against: <c>md5(password)</c> as 32 lower-case hex digits (ADR 0021 point 1).
    /// A stock viewer sends it as <c>$1$</c> and the hex; a web form or the account API sends the password in plain text,
    /// which is MD5'd into the same form, so that one stored hash verifies every path.
    /// </summary>
    public static class LoginSecret
    {
        public const string Prefix = "$1$";
        public const int HexLength = 32;

        /// <summary>
        /// Turns what a client sent into the login secret. Text that starts with <c>$1$</c> is a hash: the 32 hex
        /// digits after it, in either case, lower-cased; anything else after the prefix is refused (false). Any other text
        /// is a password in plain text and is hashed (UTF-8, as <c>Util.Md5Hash</c> does).
        /// </summary>
        public static bool TryFrom(string supplied, out string secret)
        {
            secret = null;
            if (supplied == null)
                return false;

            if (supplied.StartsWith(Prefix, StringComparison.Ordinal))
            {
                if (supplied.Length != Prefix.Length + HexLength)
                    return false;

                char[] lower = new char[HexLength];
                for (int i = 0; i < HexLength; i++)
                {
                    char c = supplied[Prefix.Length + i];
                    if (c >= 'A' && c <= 'F')
                        c = (char)(c + ('a' - 'A'));
                    else if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                        return false;
                    lower[i] = c;
                }

                secret = new string(lower);
                return true;
            }

            secret = Md5Hex(supplied);
            return true;
        }

        /// <summary>The lower-case hex MD5 of the UTF-8 bytes of the text: the encoding of <c>Util.Md5Hash</c>.</summary>
        public static string Md5Hex(string text)
        {
            return Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        }
    }
}
