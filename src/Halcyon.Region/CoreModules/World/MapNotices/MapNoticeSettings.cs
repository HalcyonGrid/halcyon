// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.IO;
using Halcyon.Configuration;
using Halcyon.Framework;

namespace Halcyon.Region.CoreModules.World.MapNotices
{
    /// <summary>
    /// The <c>[MapNotices]</c> settings (docs/configuration.md): off unless <c>base_url</c> and a key are both set. The key is a secret: it comes from the environment
    /// (<c>HALCYON__MAPNOTICES__KEY</c>) or from <c>key_file</c>, never from the command line (which sets no such key), and neither it nor a rejected value is ever written to a message.
    /// </summary>
    public sealed class MapNoticeSettings
    {
        public const string Section = "MapNotices";

        /// <summary>A key longer than this is not one (the longest value a header takes without trouble).</summary>
        private const int MaxKeyLength = 512;

        /// <summary>The map service's address, without a trailing slash. A path prefix (a reverse proxy's) is kept.</summary>
        public string BaseUrl { get; set; }

        /// <summary>The key the service wants in <c>Authorization</c>, as it is, with no scheme in front. A secret: never logged.</summary>
        public string Key { get; set; }

        /// <summary>The window in which changes are collected into one notice: the first change opens it, the notice goes when it ends.</summary>
        public TimeSpan Debounce { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>How long one request may take. The service answers an update when it has finished it, which can be some time.</summary>
        public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(120);

        /// <summary>How long the stop at shutdown may take. It is the one wait of a shutdown.</summary>
        public TimeSpan StopTimeout { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>How often the rules are read again.</summary>
        public TimeSpan RulesRefresh { get; set; } = TimeSpan.FromMinutes(10);

        /// <summary>Never shows the key.</summary>
        public override string ToString()
        {
            return "MapNoticeSettings(base_url set, key set)";
        }

        /// <summary>
        /// The settings, or null when the module is off. <paramref name="problem"/> is then a sentence for the log that names the keys and quotes no value, or null when nothing is configured at all (the module is
        /// simply off).
        /// </summary>
        public static MapNoticeSettings Read(IConfigSource source, out string problem)
        {
            problem = null;
            IConfig config = source?.Configs[Section];
            if (config == null)
                return null;

            string url = (config.GetString("base_url", string.Empty) ?? string.Empty).Trim();
            string key = (config.GetString("key", string.Empty) ?? string.Empty).Trim();
            string keyFile = (config.GetString("key_file", string.Empty) ?? string.Empty).Trim();

            if (url.Length == 0 && key.Length == 0 && keyFile.Length == 0)
                return null;

            if (key.Length > 0 && keyFile.Length > 0)
            {
                problem = "[MapNotices] key and key_file are both set: give the key one way. Map change notices are off.";
                return null;
            }

            if (keyFile.Length > 0)
            {
                key = ReadKeyFile(keyFile);
                if (key == null)
                {
                    problem = "[MapNotices] key_file could not be read as a key (it must be a file that holds the key and nothing else). Map change notices are off.";
                    return null;
                }
            }

            if (url.Length == 0 || key.Length == 0)
            {
                problem = "[MapNotices] needs both base_url and a key (key, or key_file): map change notices are off until both are set.";
                return null;
            }

            string baseUrl = CleanBaseUrl(url);
            if (baseUrl == null)
            {
                problem = "[MapNotices] base_url is not an http or https address with no user name, password, query or fragment. Map change notices are off.";
                return null;
            }

            if (!IsHeaderValue(key))
            {
                problem = "[MapNotices] key is empty or has a character that cannot be sent in a header (a space, a control character or a character that is not printable ASCII). Map change notices are off.";
                return null;
            }

            return new MapNoticeSettings
            {
                BaseUrl = baseUrl,
                Key = key,
                Debounce = Seconds(config, "debounce_seconds", 30, 1, 3600),
                Timeout = Seconds(config, "timeout_seconds", 120, 5, 600),
                StopTimeout = Seconds(config, "stop_timeout_seconds", 5, 1, 60),
                RulesRefresh = Seconds(config, "rules_refresh_seconds", 600, 30, 86400),
            };
        }

        private static TimeSpan Seconds(IConfig config, string name, int fallback, int min, int max)
        {
            int value = config.Contains(name) ? config.GetInt(name, fallback) : fallback;
            return TimeSpan.FromSeconds(Math.Clamp(value, min, max));
        }

        private static string ReadKeyFile(string path)
        {
            try
            {
                string full = Path.IsPathRooted(path) ? path : Path.Combine(Util.configDir(), path);
                FileInfo info = new FileInfo(full);
                if (!info.Exists || info.Length > 4096)
                    return null;
                string text = File.ReadAllText(full).Trim();
                return text.Length == 0 ? null : text;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string CleanBaseUrl(string text)
        {
            if (!Uri.TryCreate(text, UriKind.Absolute, out Uri uri))
                return null;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                return null;
            if (uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.Host.Length == 0)
                return null;
            return uri.GetLeftPart(UriPartial.Authority) + uri.AbsolutePath.TrimEnd('/');
        }

        /// <summary>A key is sent as the whole value of a header: printable ASCII and no space.</summary>
        private static bool IsHeaderValue(string key)
        {
            if (key.Length == 0 || key.Length > MaxKeyLength)
                return false;
            foreach (char c in key)
            {
                if (c < 0x21 || c > 0x7E)
                    return false;
            }
            return true;
        }
    }
}
