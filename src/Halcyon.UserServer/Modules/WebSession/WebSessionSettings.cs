using System;
using System.Globalization;
using Halcyon.Configuration;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>
    /// <c>[WebSession]</c> as the user server reads it (ADR 0051 decisions 2 and 10, brief 123 item C4 stage 1): <c>enabled</c> (the switch, off by default), <c>allow_plain_http</c> (a grid whose pages are on plain http, off by
    /// default), <c>signin_token_seconds</c> (how long a sign-in token lives, 10 to 600, default 120) and <c>max_hours</c> (how long a browser session lives, 1 to 168, default 12). A value that is not acceptable stops the start
    /// and names the key, never what was typed.
    /// </summary>
    public sealed class WebSessionSettings
    {
        public const string SectionName = "WebSession";

        public bool Enabled { get; set; }

        public bool AllowPlainHttp { get; set; }

        /// <summary>The sign-in form on the grid pages (ADR 0051, the note of 2026-12-15): any browser may make a session of its own by typing the account's name and password. It works only while <see cref="Enabled"/> is on and its conditions hold.</summary>
        public bool SignInPage { get; set; }

        public int SignInTokenSeconds { get; set; } = 120;

        public int MaxHours { get; set; } = 12;

        /// <exception cref="InvalidOperationException">A value is not acceptable; the message names the key and quotes nothing.</exception>
        public static WebSessionSettings From(IConfigSource source)
        {
            IConfig config = source?.Configs[SectionName];
            return new WebSessionSettings
            {
                Enabled = Switch(config, "enabled"),
                AllowPlainHttp = Switch(config, "allow_plain_http"),
                SignInPage = Switch(config, "sign_in_page"),
                SignInTokenSeconds = Range(config, "signin_token_seconds", 120, 10, 600),
                MaxHours = Range(config, "max_hours", 12, 1, 168),
            };
        }

        private static bool Switch(IConfig config, string key)
        {
            string text = config?.Get(key);
            if (String.IsNullOrWhiteSpace(text))
                return false;
            if (String.Equals(text.Trim(), "true", StringComparison.OrdinalIgnoreCase))
                return true;
            if (String.Equals(text.Trim(), "false", StringComparison.OrdinalIgnoreCase))
                return false;
            throw new InvalidOperationException("[WebSession] " + key + " must be true or false (default false).");
        }

        private static int Range(IConfig config, string key, int fallback, int minimum, int maximum)
        {
            string text = config?.Get(key);
            if (String.IsNullOrWhiteSpace(text))
                return fallback;
            if (!Int32.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value < minimum || value > maximum)
                throw new InvalidOperationException("[WebSession] " + key + " must be " + minimum + " to " + maximum + " (default " + fallback + ").");
            return value;
        }
    }
}
