using System;
using System.Text.RegularExpressions;

namespace OpenSim.Framework.Console
{
    /// <summary>
    /// Secrets in console text. A command that has to show a secret to the operator at the terminal (<c>config get</c> of a
    /// password, <c>show caps</c>) wraps it with <see cref="Secret"/>; what goes to the terminal has the value, and what goes
    /// to the console's output event (<see cref="ICommandConsole.OnOutput"/>: the admin API's stream, scrollback and command
    /// answers, and the viewer's region console) has <see cref="Placeholder"/> in its place. The marks are two private-use
    /// characters, so text that is not marked is untouched.
    /// </summary>
    public static class ConsoleRedaction
    {
        /// <summary>What stands in for a secret value in the output event.</summary>
        public const string Placeholder = "[redacted]";

        private const char Begin = '';
        private const char End = '';

        private static readonly Regex s_marked = new Regex(".*?(?:|$)", RegexOptions.Singleline | RegexOptions.Compiled);

        /// <summary>The words that make a setting's name one whose value is a secret (matched anywhere in the name, ignoring case).</summary>
        private static readonly string[] s_sensitiveWords = { "password", "secret", "token", "key", "connection", "credential" };

        /// <summary>Marks a value as a secret: shown as it is at the terminal, as <see cref="Placeholder"/> everywhere else.</summary>
        public static string Secret(string value)
        {
            return value == null ? null : Begin + value + End;
        }

        /// <summary>Whether a setting of this name holds a secret (its name contains password, secret, token, key, connection or credential).</summary>
        public static bool IsSensitiveKey(string key)
        {
            if (String.IsNullOrEmpty(key))
                return false;
            foreach (string word in s_sensitiveWords)
            {
                if (key.Contains(word, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>The value of a setting, marked as a secret when the setting's name says it holds one.</summary>
        public static string Value(string key, string value)
        {
            return IsSensitiveKey(key) ? Secret(value) : value;
        }

        /// <summary>The text for the output event: every marked value replaced by <see cref="Placeholder"/> (an unclosed mark hides the rest).</summary>
        public static string ForOutputEvent(string text)
        {
            if (text == null || (text.IndexOf(Begin) < 0 && text.IndexOf(End) < 0))
                return text;
            return s_marked.Replace(text, Placeholder).Replace(End.ToString(), String.Empty);
        }

        /// <summary>The text for the terminal: the marks removed, the values kept.</summary>
        public static string ForTerminal(string text)
        {
            if (text == null || (text.IndexOf(Begin) < 0 && text.IndexOf(End) < 0))
                return text;
            return text.Replace(Begin.ToString(), String.Empty).Replace(End.ToString(), String.Empty);
        }
    }
}
