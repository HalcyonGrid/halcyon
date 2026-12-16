using System;
using System.Collections.Generic;
using Halcyon.Configuration;

namespace Halcyon.Framework.Communications.Services
{
    /// <summary>
    /// Where a viewer is told to find the grid's pages (handoff brief 39 decision 6). The pages are served by the grid pages process
    /// (<c>docs/grid-pages.md</c>); this resolves, from one configuration source, the addresses the user server's <c>get_grid_info</c> and each
    /// simulator's <c>SimulatorFeatures</c> hand out, so the two cannot disagree.
    /// <para>
    /// Everything starts from <c>[GridPages] public_url</c>, the address viewers reach the process at (the balancer's, ADR 0032). With it set, the five
    /// <c>get_grid_info</c> keys the grid did not set itself are filled in, and so is the destination guide. <b>A key the operator set always wins</b>
    /// (ADR 0033 point 6: a URL setting hosts the page elsewhere, which is how the website toolkit's pages keep working), even when its value is empty.
    /// With no <c>public_url</c> nothing is published.
    /// </para>
    /// </summary>
    public sealed class GridPagesUrls
    {
        public const string SectionName = "GridPages";

        public const string PublicUrlKey = "public_url";

        /// <summary>The longest public address accepted: a viewer and an XML-RPC reply are no place for more.</summary>
        public const int MaximumPublicUrlLength = 255;

        /// <summary>The <c>[GridInfo]</c> keys that point at the grid's pages, with the page each names and where the process serves it.</summary>
        private static readonly (string Key, string Page, string Path)[] GridInfoPages =
        {
            ("welcome", "splash", "/splash"),
            ("about", "about", "/about"),
            ("help", "help", "/help"),
            ("tos", "terms", "/terms"),
            ("gridstatus", "status", "/status"),
        };

        private const string DestinationsPath = "/destinations";

        /// <summary>Where the grid pages process serves the sign-up form.</summary>
        public const string SignUpPath = "/signup";

        /// <summary>The <c>[GridInfo]</c> key the viewer's "create account" link is read from.</summary>
        public const string RegisterKey = "register";

        /// <summary>Where the grid pages process serves the password reset form.</summary>
        public const string PasswordResetPath = "/password-reset";

        /// <summary>The <c>[GridInfo]</c> key the viewer's "forgot password" link is read from.</summary>
        public const string PasswordKey = "password";

        /// <summary>Where the grid pages process serves the resident's account page.</summary>
        public const string AccountPath = "/account";

        /// <summary>The <c>[GridInfo]</c> key that names the resident's account page, for a viewer that reads it (none does today; ADR 0051, the note of 2026-12-15).</summary>
        public const string AccountKey = "account";

        private GridPagesUrls(Dictionary<string, string> added, List<string> notes, List<string> warnings)
        {
            Added = added;
            Notes = notes;
            Warnings = warnings;
        }

        /// <summary>The keys to add to the <c>get_grid_info</c> reply: only those <c>[GridInfo]</c> did not set. Empty without a valid <c>public_url</c>.</summary>
        public IReadOnlyDictionary<string, string> Added { get; }

        /// <summary>One line for each page the operator's own <c>[GridInfo]</c> key keeps, for the log (information).</summary>
        public IReadOnlyList<string> Notes { get; }

        /// <summary>At most one line for the log (warning): the public address is not set, or is not usable, and a page would otherwise be left unpublished.</summary>
        public IReadOnlyList<string> Warnings { get; }

        /// <summary>Works out what <c>get_grid_info</c> adds to what <c>[GridInfo]</c> says.</summary>
        public static GridPagesUrls ForGridInfo(IConfigSource source)
        {
            Dictionary<string, string> added = new Dictionary<string, string>(StringComparer.Ordinal);
            List<string> notes = new List<string>();
            List<string> warnings = new List<string>();

            HashSet<string> own = KeysOf(source?.Configs["GridInfo"]);
            string publicUrl = ReadPublicUrl(source, out string problem);

            if (publicUrl == null)
            {
                bool someUnset = false;
                foreach ((string key, string _, string _) in GridInfoPages)
                    someUnset |= !own.Contains(key);

                // A grid that sets every key itself (the website toolkit's) has nothing to be told; one that sets none of them and no public_url has no pages.
                if (problem != null)
                    warnings.Add("[GridPages] public_url " + problem + " No grid page address is published.");
                else if (someUnset)
                    warnings.Add("[GridPages] public_url is not set, so the grid publishes no splash, terms, about, help or status page address in get_grid_info (set it to where the grid pages process is reached, or set those [GridInfo] keys).");

                return new GridPagesUrls(added, notes, warnings);
            }

            foreach ((string key, string page, string path) in GridInfoPages)
            {
                if (own.Contains(key))
                    notes.Add("[GridInfo] " + key + " is set, so the grid pages' " + page + " is not published.");
                else
                    added[key] = publicUrl + path;
            }

            return new GridPagesUrls(added, notes, warnings);
        }

        /// <summary>
        /// The address of the sign-up form for the grid info's <c>register</c> key (ADR 0051 decision 4.2): <c>public_url</c> and <c>/signup</c>, or <c>null</c> when there is no usable <c>public_url</c> or the operator set
        /// <c>[GridInfo] register</c> (an explicit key always wins, even when empty; <paramref name="note"/> then says so). Whether sign-up is open is not asked here: the caller publishes the address only while
        /// the sign-up modes in force are not empty.
        /// </summary>
        public static string SignUpPage(IConfigSource source, out string note)
        {
            note = null;
            string publicUrl = ReadPublicUrl(source, out string _);
            if (publicUrl == null)
                return null;

            if (KeysOf(source.Configs["GridInfo"]).Contains(RegisterKey))
            {
                note = "[GridInfo] register is set, so the grid pages' sign-up form is not published.";
                return null;
            }

            return publicUrl + SignUpPath;
        }

        /// <summary>
        /// The address of the password reset form for the grid info's <c>password</c> key (ADR 0051 decision 9.5): <c>public_url</c> and <c>/password-reset</c>, or <c>null</c> when <c>[PasswordReset] channels</c> names no
        /// channel (the feature is off), there is no usable <c>public_url</c>, or the operator set <c>[GridInfo] password</c> (an explicit key always wins, even when empty; <paramref name="note"/> then says so).
        /// </summary>
        public static string PasswordResetPage(IConfigSource source, out string note)
        {
            note = null;
            string channels = source?.Configs["PasswordReset"]?.Get("channels") ?? String.Empty;
            if (channels.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length == 0)
                return null;

            string publicUrl = ReadPublicUrl(source, out string _);
            if (publicUrl == null)
                return null;

            if (KeysOf(source.Configs["GridInfo"]).Contains(PasswordKey))
            {
                note = "[GridInfo] password is set, so the grid pages' password reset form is not published.";
                return null;
            }

            return publicUrl + PasswordResetPath;
        }

        /// <summary>
        /// The address of the resident's account page for the grid info's <c>account</c> key (ADR 0051, the note of 2026-12-15, brief 123 item C6): <c>public_url</c> and <c>/account</c>, published only while <c>[WebSession] enabled</c> and
        /// <c>[WebSession] sign_in_page</c> are both on and there is a usable <c>public_url</c>, unless the operator set <c>[GridInfo] account</c> (an explicit key always wins, even when empty; <paramref name="note"/> then says so). Decided
        /// once, as the page keys are: the switches are configuration only. No viewer reads the key today.
        /// </summary>
        public static string AccountPage(IConfigSource source, out string note)
        {
            note = null;
            IConfig web = source?.Configs["WebSession"];
            if (!IsOn(web, "enabled") || !IsOn(web, "sign_in_page"))
                return null;

            string publicUrl = ReadPublicUrl(source, out string _);
            if (publicUrl == null)
                return null;

            if (KeysOf(source.Configs["GridInfo"]).Contains(AccountKey))
            {
                note = "[GridInfo] account is set, so the grid pages' account page is not published.";
                return null;
            }

            return publicUrl + AccountPath;
        }

        private static bool IsOn(IConfig config, string key)
        {
            string text = config?.Get(key);
            return text != null && String.Equals(text.Trim(), "true", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Where a viewer's terms dialog is pointed (ADR 0051 decision 8.5): the page <c>get_grid_info</c> calls <c>tos</c>. The operator's own <c>[GridInfo] tos</c> wins when it says something (a grid that keeps its own pages
        /// by setting the key); otherwise <c>public_url</c> and <c>/terms</c>. Null when there is nothing to point at: no usable <c>public_url</c> and no <c>tos</c>, or an explicit empty <c>tos</c>.
        /// </summary>
        public static string TermsAddress(IConfigSource source)
        {
            IConfig info = source?.Configs["GridInfo"];
            if (KeysOf(info).Contains("tos"))
            {
                foreach (string key in info.GetKeys())
                {
                    if (String.Equals(key, "tos", StringComparison.OrdinalIgnoreCase))
                    {
                        string own = info.GetString(key, String.Empty);
                        return String.IsNullOrWhiteSpace(own) ? null : own.Trim();
                    }
                }
            }

            string publicUrl = ReadPublicUrl(source, out string _);
            return publicUrl == null ? null : publicUrl + "/terms";
        }

        /// <summary>
        /// The destination guide address for <c>SimulatorFeatures</c>: <c>public_url</c> and <c>/destinations</c>, or <c>null</c> when there is no usable
        /// <c>public_url</c> or the operator set <c>[SimulatorFeatures] DestinationGuideURI</c> (which the module keeps; <paramref name="note"/> then says so).
        /// </summary>
        public static string DestinationGuide(IConfigSource source, out string note)
        {
            note = null;
            string publicUrl = ReadPublicUrl(source, out string _);
            if (publicUrl == null)
                return null;

            IConfig features = source.Configs["SimulatorFeatures"];
            if (features != null && !String.IsNullOrWhiteSpace(features.GetString("DestinationGuideURI", String.Empty)))
            {
                note = "[SimulatorFeatures] DestinationGuideURI is set, so the grid pages' destination guide is not published.";
                return null;
            }

            return publicUrl + DestinationsPath;
        }

        /// <summary>
        /// Checks a public address: an absolute <c>http</c> or <c>https</c> URL with a host, no credentials, query or fragment, no space or character that
        /// would break an XML value or a link (<c>&amp;</c> included), at most <see cref="MaximumPublicUrlLength"/> characters. A path prefix is allowed
        /// (a proxy that serves the pages under one). The result has no trailing slash. <paramref name="problem"/> never repeats the text: it may hold a password.
        /// </summary>
        public static bool TryNormalizePublicUrl(string text, out string url, out string problem)
        {
            url = null;
            problem = null;

            string trimmed = text?.Trim();
            if (String.IsNullOrEmpty(trimmed))
            {
                problem = "is empty.";
                return false;
            }

            if (trimmed.Length > MaximumPublicUrlLength)
            {
                problem = "is longer than " + MaximumPublicUrlLength + " characters.";
                return false;
            }

            foreach (char c in trimmed)
            {
                if (c <= ' ' || c >= 0x7f || c == '<' || c == '>' || c == '"' || c == '\'' || c == '&' || c == '\\' || c == '?' || c == '#')
                {
                    problem = "must be an http or https address with no space, query, fragment, ampersand or other character that cannot sit in a link.";
                    return false;
                }
            }

            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                || String.IsNullOrEmpty(uri.Host))
            {
                problem = "must be an absolute http or https address, such as http://grid.example:8009.";
                return false;
            }

            if (!String.IsNullOrEmpty(uri.UserInfo))
            {
                problem = "must not carry a user name or password.";
                return false;
            }

            url = trimmed.TrimEnd('/');
            return true;
        }

        /// <summary>The grid pages' public address as <c>[GridPages] public_url</c> says it, checked and without a trailing slash; null when it is not set or is not usable.</summary>
        public static string PublicUrl(IConfigSource source)
        {
            return ReadPublicUrl(source, out string _);
        }

        private static string ReadPublicUrl(IConfigSource source, out string problem)
        {
            problem = null;
            IConfig config = source?.Configs[SectionName];
            if (config == null)
                return null;

            string text = config.GetString(PublicUrlKey, String.Empty);
            if (String.IsNullOrWhiteSpace(text))
                return null;

            return TryNormalizePublicUrl(text, out string url, out problem) ? url : null;
        }

        private static HashSet<string> KeysOf(IConfig config)
        {
            HashSet<string> keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (config != null)
            {
                foreach (string key in config.GetKeys())
                    keys.Add(key);
            }

            return keys;
        }
    }
}
