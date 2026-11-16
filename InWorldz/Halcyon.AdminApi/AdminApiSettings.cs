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
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halcyon.Configuration;
using OpenSim.Framework;

namespace Halcyon.AdminApi
{
    /// <summary>Where tokens are kept (ADR 0019 point 4).</summary>
    public enum TokenStoreKind
    {
        /// <summary>In this process: tokens vanish on restart and cannot be shared with another process.</summary>
        Memory,

        /// <summary>A RESP server (Valkey, Garnet, Redis), shared by every process of a grid.</summary>
        Resp,
    }

    /// <summary>
    /// The <c>[AdminApi]</c> section (ADR 0019, 0031), the same in every process that hosts the API. Off unless
    /// <c>enabled = true</c>. Secrets are never logged: <see cref="RespConnection"/> may carry a password, so it is accepted
    /// only from the environment (<c>HALCYON__ADMINAPI__RESP_CONNECTION</c>) or from the file <c>resp_connection_file</c>
    /// names, never from a configuration file itself when it holds one.
    /// </summary>
    public sealed class AdminApiSettings
    {
        public const string Section = "AdminApi";

        public const string DefaultListen = "127.0.0.1:9701";
        public const int DefaultAdminMinGodLevel = 250;
        public const int DefaultSessionIdleMinutes = 60;
        public const int DefaultSessionAbsoluteHours = 12;

        /// <summary>The highest god level an account can have.</summary>
        public const int MaxGodLevel = 255;

        /// <summary>Whether the process serves the API at all. Off by default.</summary>
        public bool Enabled { get; set; }

        /// <summary>Where to listen, as written (<see cref="ListenEndpoint"/>).</summary>
        public string Listen { get; set; } = DefaultListen;

        /// <summary>A PEM certificate file (with its chain). Set, the listener speaks only HTTPS. Relative to the configuration directory.</summary>
        public string TlsCertificate { get; set; } = String.Empty;

        /// <summary>The certificate's private key, a PEM file. Empty when the key is in <see cref="TlsCertificate"/>'s file.</summary>
        public string TlsKey { get; set; } = String.Empty;

        /// <summary>The web origins a browser may call the API from (CORS), as written. Empty: no cross-origin calls.</summary>
        public IReadOnlyList<string> AllowedOrigins { get; set; } = Array.Empty<string>();

        /// <summary><c>memory</c> or <c>resp</c>, as written.</summary>
        public string TokenStore { get; set; } = "memory";

        /// <summary>The RESP server, in StackExchange.Redis's form (<c>host:6379,password=...</c>). A secret: never logged.</summary>
        public string RespConnection { get; set; } = String.Empty;

        /// <summary>A file whose content is <see cref="RespConnection"/> (a mounted Kubernetes or Compose secret). Relative to the configuration directory.</summary>
        public string RespConnectionFile { get; set; } = String.Empty;

        /// <summary>The lowest god level that may log in to the API with a password.</summary>
        public int AdminMinGodLevel { get; set; } = DefaultAdminMinGodLevel;

        /// <summary>A user login's token lapses after this long unused (sliding).</summary>
        public int SessionIdleMinutes { get; set; } = DefaultSessionIdleMinutes;

        /// <summary>A user login's token lapses this long after it was issued, used or not.</summary>
        public int SessionAbsoluteHours { get; set; } = DefaultSessionAbsoluteHours;

        /// <summary>True when <see cref="RespConnection"/> is exactly what the environment variable sets.</summary>
        internal bool RespConnectionFromEnvironment { get; set; }

        public TimeSpan SessionIdle
        {
            get { return TimeSpan.FromMinutes(SessionIdleMinutes); }
        }

        public TimeSpan SessionAbsolute
        {
            get { return TimeSpan.FromHours(SessionAbsoluteHours); }
        }

        /// <summary>The parsed <see cref="Listen"/>, or null when it does not parse (see <see cref="Problems"/>).</summary>
        public ListenEndpoint Endpoint
        {
            get
            {
                ListenEndpoint endpoint;
                string error;
                return ListenEndpoint.TryParse(Listen, out endpoint, out error) ? endpoint : null;
            }
        }

        /// <summary>The parsed <see cref="TokenStore"/>, or null when it is neither <c>memory</c> nor <c>resp</c>.</summary>
        public TokenStoreKind? TokenStoreKind
        {
            get
            {
                string text = (TokenStore ?? String.Empty).Trim();
                if (text.Length == 0 || text.Equals("memory", StringComparison.OrdinalIgnoreCase))
                    return AdminApi.TokenStoreKind.Memory;
                if (text.Equals("resp", StringComparison.OrdinalIgnoreCase))
                    return AdminApi.TokenStoreKind.Resp;
                return null;
            }
        }

        public bool TlsEnabled
        {
            get { return !String.IsNullOrWhiteSpace(TlsCertificate); }
        }

        /// <summary>
        /// The allowed origins in the form a browser sends them (<c>https://host[:port]</c>, lower case, no default port).
        /// An origin that does not parse is left out; <see cref="Problems"/> reports it.
        /// </summary>
        public IReadOnlyList<string> NormalizedOrigins
        {
            get
            {
                List<string> origins = new List<string>();
                foreach (string origin in AllowedOrigins)
                {
                    string normalized;
                    string error;
                    if (TryNormalizeOrigin(origin, out normalized, out error) && !origins.Contains(normalized))
                        origins.Add(normalized);
                }
                return origins;
            }
        }

        public static AdminApiSettings FromConfig(IConfigSource source)
        {
            return FromConfig(source, Environment.GetEnvironmentVariables());
        }

        /// <param name="environment">The process's environment variables, to tell whether the RESP connection came from them.</param>
        public static AdminApiSettings FromConfig(IConfigSource source, IDictionary environment)
        {
            AdminApiSettings settings = new AdminApiSettings();

            IConfig config = source == null ? null : source.Configs[Section];
            if (config == null)
                return settings;

            settings.Enabled = config.GetBoolean("enabled", settings.Enabled);
            settings.Listen = config.GetString("listen", settings.Listen);
            settings.TlsCertificate = config.GetString("tls_certificate", settings.TlsCertificate);
            settings.TlsKey = config.GetString("tls_key", settings.TlsKey);
            settings.AllowedOrigins = SplitList(config.GetString("allowed_origins", String.Empty));
            settings.TokenStore = config.GetString("token_store", settings.TokenStore);
            settings.RespConnection = config.GetString("resp_connection", settings.RespConnection);
            settings.RespConnectionFile = config.GetString("resp_connection_file", settings.RespConnectionFile);
            settings.AdminMinGodLevel = config.GetInt("admin_min_god_level", settings.AdminMinGodLevel);
            settings.SessionIdleMinutes = config.GetInt("session_idle_minutes", settings.SessionIdleMinutes);
            settings.SessionAbsoluteHours = config.GetInt("session_absolute_hours", settings.SessionAbsoluteHours);

            if (!String.IsNullOrEmpty(settings.RespConnection) && environment != null)
            {
                IConfig fromEnvironment = new EnvironmentConfigSource(environment).Configs[Section];
                settings.RespConnectionFromEnvironment = fromEnvironment != null
                    && String.Equals(fromEnvironment.Get("resp_connection"), settings.RespConnection, StringComparison.Ordinal);
            }

            return settings;
        }

        private static IReadOnlyList<string> SplitList(string text)
        {
            // A TOML array arrives as its elements joined with commas (ConfigValues.ToText); a string may be written the same way.
            return (text ?? String.Empty)
                .Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(part => part.Trim())
                .Where(part => part.Length > 0)
                .ToArray();
        }

        /// <summary>A path from the settings, relative to the configuration directory (AGENTS.md rule 11) unless it is absolute.</summary>
        public static string ResolvePath(string path)
        {
            if (String.IsNullOrWhiteSpace(path))
                return path;
            return Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(Util.configDir(), path));
        }

        /// <summary>
        /// The RESP connection to use: <see cref="RespConnection"/>, or the content of <see cref="RespConnectionFile"/>.
        /// A secret: the caller must not log it.
        /// </summary>
        /// <exception cref="ConfigException">The file cannot be read. The message names the file, never its content.</exception>
        public string EffectiveRespConnection()
        {
            if (!String.IsNullOrWhiteSpace(RespConnection))
                return RespConnection.Trim();

            if (String.IsNullOrWhiteSpace(RespConnectionFile))
                return String.Empty;

            string path = ResolvePath(RespConnectionFile);
            try
            {
                return File.ReadAllText(path).Trim();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException || e is ArgumentException)
            {
                throw new ConfigException("[AdminApi] resp_connection_file " + path + " cannot be read (" + e.GetType().Name + ").");
            }
        }

        private static bool CarriesPassword(string connection)
        {
            foreach (string part in connection.Split(','))
            {
                string option = part.Trim();
                if (option.StartsWith("password", StringComparison.OrdinalIgnoreCase) && option.IndexOf('=') > 0)
                    return true;
            }
            return false;
        }

        /// <summary>Checks one allowed origin and gives the form a browser sends.</summary>
        public static bool TryNormalizeOrigin(string text, out string origin, out string error)
        {
            origin = null;
            error = null;

            if (text == "*")
            {
                error = "\"*\" would let every web site's scripts call the API; list the origins";
                return false;
            }

            Uri uri;
            if (!Uri.TryCreate(text, UriKind.Absolute, out uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            {
                error = "\"" + text + "\" is not an http or https origin such as https://admin.example.org";
                return false;
            }

            if ((uri.AbsolutePath != "/" && uri.AbsolutePath.Length > 0) || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0)
            {
                error = "\"" + text + "\" has more than a scheme, host and port; an origin is only those";
                return false;
            }

            origin = uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
            return true;
        }

        /// <summary>What stops the API starting, as sentences for the log; empty when it can start. Never contains a secret.</summary>
        public IEnumerable<string> Problems()
        {
            ListenEndpoint endpoint;
            string error;
            if (!ListenEndpoint.TryParse(Listen, out endpoint, out error))
                yield return "[AdminApi] listen \"" + Listen + "\" " + error + ".";

            if (!String.IsNullOrWhiteSpace(TlsKey) && !TlsEnabled)
                yield return "[AdminApi] tls_key is set but tls_certificate is not; set both, or neither for plain HTTP.";

            if (TlsEnabled && !File.Exists(ResolvePath(TlsCertificate)))
                yield return "[AdminApi] tls_certificate " + ResolvePath(TlsCertificate) + " does not exist.";

            if (TlsEnabled && !String.IsNullOrWhiteSpace(TlsKey) && !File.Exists(ResolvePath(TlsKey)))
                yield return "[AdminApi] tls_key " + ResolvePath(TlsKey) + " does not exist.";

            foreach (string origin in AllowedOrigins)
            {
                string normalized;
                if (!TryNormalizeOrigin(origin, out normalized, out error))
                    yield return "[AdminApi] allowed_origins: " + error + ".";
            }

            TokenStoreKind? kind = TokenStoreKind;
            if (kind == null)
                yield return "[AdminApi] token_store \"" + TokenStore + "\" is neither \"memory\" nor \"resp\".";

            bool inline = !String.IsNullOrWhiteSpace(RespConnection);
            bool fromFile = !String.IsNullOrWhiteSpace(RespConnectionFile);

            if (inline && fromFile)
                yield return "[AdminApi] resp_connection and resp_connection_file are both set; set one.";

            if (inline && !RespConnectionFromEnvironment && CarriesPassword(RespConnection))
                yield return "[AdminApi] resp_connection carries a password and is in a configuration file. Set it in the environment "
                    + "variable HALCYON__ADMINAPI__RESP_CONNECTION, or put it in a file of its own and name that file in resp_connection_file.";

            if (kind == AdminApi.TokenStoreKind.Resp)
            {
                string connection = null;
                string readError = null;
                try
                {
                    connection = EffectiveRespConnection();
                }
                catch (ConfigException e)
                {
                    readError = e.Message;
                }

                if (readError != null)
                    yield return readError;
                else if (String.IsNullOrWhiteSpace(connection))
                    yield return "[AdminApi] token_store is \"resp\" but no RESP server is configured: set resp_connection "
                        + "(HALCYON__ADMINAPI__RESP_CONNECTION) or resp_connection_file.";
            }

            if (AdminMinGodLevel < 1 || AdminMinGodLevel > MaxGodLevel)
                yield return "[AdminApi] admin_min_god_level " + AdminMinGodLevel + " is not from 1 to " + MaxGodLevel + ".";

            if (SessionIdleMinutes < 1)
                yield return "[AdminApi] session_idle_minutes must be at least 1.";

            if (SessionAbsoluteHours < 1)
                yield return "[AdminApi] session_absolute_hours must be at least 1.";
        }
    }
}
