/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Globalization;
using Halcyon.Configuration;

namespace OpenSim.Region.CoreModules.Capabilities
{
    /// <summary>
    /// What <c>[Startup]</c> says about Aperture (docs/configuration.md): the token, the port, and the three settings for
    /// running several instances behind a load balancer (ADR 0027, amendment of 2026-11-16, the owner). Left out, they
    /// leave things as they were: one Aperture on the region's own host.
    /// </summary>
    public sealed class ApertureRegionSettings
    {
        public const string TokenKey = "aperture_server_caps_token";
        public const string PortKey = "aperture_server_port";
        public const string PublicUrlKey = "aperture_server_url";
        public const string ControlUrlsKey = "aperture_server_control_urls";
        public const string ResyncSecondsKey = "aperture_server_resync_seconds";

        public const string DefaultPort = "8000";
        public const int DefaultResyncSeconds = 60;
        public const int MaxResyncSeconds = 86400;

        public string Token { get; private set; }

        public string Port { get; private set; }

        /// <summary>The base URL viewers are given, without a trailing slash; null: the region's host name and <see cref="Port"/>.</summary>
        public string PublicBaseUrl { get; private set; }

        /// <summary>The base address of every Aperture instance the control verbs go to, without trailing slashes; empty: the one on the region's host.</summary>
        public IReadOnlyList<string> ControlUrls { get; private set; }

        /// <summary>Seconds between re-syncs; 0 turns the re-sync off.</summary>
        public int ResyncSeconds { get; private set; }

        /// <summary>
        /// Reads and checks the settings. <paramref name="problem"/> is null when they are usable, and otherwise says what is
        /// wrong and names the setting: the region does not start with them.
        /// </summary>
        public static ApertureRegionSettings Read(IConfigSource source, out string problem)
        {
            problem = null;
            IConfig startup = source.Configs["Startup"];
            ApertureRegionSettings settings = new ApertureRegionSettings
            {
                Token = startup?.GetString(TokenKey, String.Empty) ?? String.Empty,
                Port = startup?.GetString(PortKey, DefaultPort) ?? DefaultPort,
                ControlUrls = Array.Empty<string>(),
                ResyncSeconds = DefaultResyncSeconds,
            };

            if (String.IsNullOrEmpty(settings.Token))
            {
                problem = "Aperture is required and [Startup] " + TokenKey + " is not set. Set it to the AdminToken of the " +
                    "Aperture that runs on this host (and [Startup] " + PortKey + " if that Aperture does not listen on 8000); " +
                    "see docs/aperture/README.md.";
                return settings;
            }

            string publicUrl = (startup.GetString(PublicUrlKey, String.Empty) ?? String.Empty).Trim();
            if (publicUrl.Length > 0)
            {
                string normalized = NormalizeBaseUrl(publicUrl, out string reason);
                if (normalized == null)
                {
                    problem = "[Startup] " + PublicUrlKey + " \"" + publicUrl + "\" is not usable: " + reason +
                        " Give the address viewers reach Aperture (or its load balancer) at, for example http://aperture.example.com:8000; " +
                        "see docs/aperture/README.md.";
                    return settings;
                }
                settings.PublicBaseUrl = normalized;
            }

            string controlList = (startup.GetString(ControlUrlsKey, String.Empty) ?? String.Empty);
            List<string> controls = new List<string>();
            foreach (string entry in controlList.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string url = entry.Trim();
                if (url.Length == 0)
                    continue;

                string normalized = NormalizeBaseUrl(url, out string reason);
                if (normalized == null)
                {
                    problem = "[Startup] " + ControlUrlsKey + " has \"" + url + "\", which is not usable: " + reason +
                        " List the base address of each Aperture instance, for example http://10.0.0.5:8000, http://10.0.0.6:8000; " +
                        "see docs/aperture/README.md.";
                    return settings;
                }

                if (!controls.Exists(c => String.Equals(c, normalized, StringComparison.OrdinalIgnoreCase)))
                    controls.Add(normalized);
            }
            settings.ControlUrls = controls;

            string resync = (startup.GetString(ResyncSecondsKey, String.Empty) ?? String.Empty).Trim();
            if (resync.Length > 0)
            {
                int seconds;
                if (!Int32.TryParse(resync, NumberStyles.None, CultureInfo.InvariantCulture, out seconds) || seconds > MaxResyncSeconds)
                {
                    problem = "[Startup] " + ResyncSecondsKey + " \"" + resync + "\" is not usable: it is the number of seconds between " +
                        "re-syncs of the capabilities with Aperture, a whole number from 0 (off) to " + MaxResyncSeconds + ".";
                    return settings;
                }
                settings.ResyncSeconds = seconds;
            }

            return settings;
        }

        /// <summary>
        /// An absolute http or https URL with a host, and no user name, query or fragment, with any trailing slash taken off;
        /// null (and the reason) for anything else. A path is allowed: a load balancer may sit under one.
        /// </summary>
        public static string NormalizeBaseUrl(string text, out string reason)
        {
            reason = null;
            Uri uri;
            if (!Uri.TryCreate(text, UriKind.Absolute, out uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                reason = "it is not an absolute http or https URL.";
                return null;
            }

            if (String.IsNullOrEmpty(uri.Host))
            {
                reason = "it has no host.";
                return null;
            }

            if (uri.UserInfo.Length > 0)
            {
                reason = "it has a user name or password in it.";
                return null;
            }

            if (uri.Query.Length > 0 || uri.Fragment.Length > 0 || text.Contains('?') || text.Contains('#'))
            {
                reason = "it has a query or fragment, and the capability's path is added to it.";
                return null;
            }

            return text.TrimEnd('/');
        }
    }
}
