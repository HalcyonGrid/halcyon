using System;
using System.Linq;
using System.Text;

namespace Halcyon.GridPages
{
    /// <summary>
    /// The text of the key and of its link (ADR 0051 decision 12.4): the key in groups of four, the check that what the account service called a key is one, and the <c>otpauth</c> address of the Key URI format,
    /// <c>otpauth://totp/&lt;grid&gt;:&lt;name&gt;?secret=&lt;base 32&gt;&amp;issuer=&lt;grid&gt;</c>, with both names percent-encoded (a space, a colon, a slash, an ampersand or any non-ASCII character of either name cannot end a part of the address).
    /// There is no QR code: the encoder the brief named brings <c>System.Drawing.Common</c> into the build, which AGENTS.md rule 8 does not allow, so the key is shown as text and as a link.
    /// </summary>
    internal static class TwoFactorPages
    {
        /// <summary>The key's own length is 32 characters (160 bits); the check allows what a service of another size might send, and no more than a page can sensibly print.</summary>
        private const int LeastKey = 16;
        private const int MostKey = 128;

        /// <summary>A recovery code is 16 characters of base 32 (80 bits).</summary>
        private const int RecoveryCodeLength = 16;

        /// <summary>The text in groups of four, a space between them: how a key and a recovery code are easy to copy by eye.</summary>
        public static string Groups(string text)
        {
            StringBuilder grouped = new StringBuilder(text.Length + text.Length / 4);
            for (int at = 0; at < text.Length; at += 4)
            {
                if (at > 0)
                    grouped.Append(' ');
                grouped.Append(text, at, Math.Min(4, text.Length - at));
            }
            return grouped.ToString();
        }

        /// <summary>Whether the text is base 32 in capitals (<c>A</c> to <c>Z</c>, <c>2</c> to <c>7</c>) of a length a key may have.</summary>
        public static bool IsBase32(string text)
        {
            return text != null && text.Length >= LeastKey && text.Length <= MostKey && text.All(IsBase32Character);
        }

        /// <summary>The text without the dashes and spaces that group it (a recovery code as the user server sends it, <c>XXXX-XXXX-XXXX-XXXX</c>); null for null. Nothing else is changed, so a code of any other shape still fails <see cref="IsRecoveryCode"/>.</summary>
        public static string WithoutGrouping(string text)
        {
            return text?.Replace("-", String.Empty).Replace(" ", String.Empty);
        }

        /// <summary>Whether the text is shaped like a recovery code the service makes.</summary>
        public static bool IsRecoveryCode(string text)
        {
            return text != null && text.Length == RecoveryCodeLength && text.All(IsBase32Character);
        }

        private static bool IsBase32Character(char c)
        {
            return (c >= 'A' && c <= 'Z') || (c >= '2' && c <= '7');
        }

        /// <summary>The Key URI of the account in an authenticator app. The grid's name and the account's name are each percent-encoded as UTF-8; the colon between them is the format's own.</summary>
        public static string OtpAuthUri(string grid, string name, string secret)
        {
            string issuer = Uri.EscapeDataString(grid ?? String.Empty);
            return "otpauth://totp/" + issuer + ":" + Uri.EscapeDataString(name ?? String.Empty) + "?secret=" + secret + "&issuer=" + issuer;
        }
    }
}
