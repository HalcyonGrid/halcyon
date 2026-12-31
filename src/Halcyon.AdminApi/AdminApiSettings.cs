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
using Halcyon.SharedStore;
using Halcyon.Framework;

namespace Halcyon.AdminApi
{
    /// <summary>Where tokens are kept (ADR 0019 point 4, ADR 0034).</summary>
    public enum TokenStoreKind
    {
        /// <summary>
        /// Follow <c>[SharedStore]</c>: the shared store when the process names one, this process's memory when it does not
        /// (the default). The API logs which.
        /// </summary>
        Auto,

        /// <summary>In this process, whatever <c>[SharedStore]</c> says (development): tokens vanish on restart and cannot be shared with another process.</summary>
        Memory,

        /// <summary>The shared store (Valkey, Garnet, Redis), required: without a <c>[SharedStore]</c> the API does not start.</summary>
        Resp,
    }

    /// <summary>
    /// The <c>[AdminApi]</c> section (ADR 0019, 0031), the same in every process that hosts the API. Off unless
    /// <c>enabled = true</c>. The store's connection is the process's <c>[SharedStore]</c> section (ADR 0034;
    /// <see cref="SharedStore"/>), which holds the password rule: a connection that carries one is accepted only from the
    /// environment or a file. The removed <c>resp_connection</c> and <c>resp_connection_file</c> are a start-up problem, so
    /// that nobody believes tokens are in Valkey while they are in memory.
    /// </summary>
    public sealed class AdminApiSettings
    {
        public const string Section = "AdminApi";

        public const string DefaultListen = "127.0.0.1:9701";
        public const int DefaultSessionIdleMinutes = 60;
        public const int DefaultSessionAbsoluteHours = 12;

        /// <summary>How long a finished job is kept (ADR 0037 decision 6).</summary>
        public const int DefaultJobRetentionMinutes = 60;

        public const int MaxJobRetentionMinutes = 7 * 24 * 60;

        /// <summary>The ceiling of every rate limit setting: a limit above it is a mistake, 0 turns the class off.</summary>
        public const int MaxRateLimitPerMinute = 100_000;

        public const int DefaultRateLimitReadPerMinute = 300;
        public const int DefaultRateLimitWritePerMinute = 60;
        public const int DefaultRateLimitDestructivePerMinute = 6;
        public const int DefaultRateLimitAnnouncePerMinute = 10;
        public const int DefaultRateLimitAuthenticatePerMinute = 120;

        /// <summary>
        /// The one folder the typed content routes read and write (<c>[AdminApi] content_directory</c>, ADR 0037 decision 8), as written; empty means <see cref="DefaultContentDirectoryName"/> under
        /// <c>Util.dataDir()</c> (AGENTS.md rule 11). A relative path is relative to the data directory, not the working directory. Served by a region process; one process's folder is not another's.
        /// </summary>
        public string ContentDirectory { get; set; } = String.Empty;

        public const int DefaultContentMaxArchiveMegabytes = 2048;
        public const int DefaultContentMaxEntryMegabytes = 256;
        public const int MaxContentMegabytes = 1_048_576;

        /// <summary>
        /// The most an archive in the content folder may be, in MiB (<c>[AdminApi] content_max_archive_mb</c>): the file's size and the bytes of all its entries together once decompressed (a gzip bomb). A larger archive is
        /// refused (<c>400</c> before a job starts, or a failed job). 1 to <see cref="MaxContentMegabytes"/>.
        /// </summary>
        public int ContentMaxArchiveMegabytes { get; set; } = DefaultContentMaxArchiveMegabytes;

        /// <summary>The most one entry of an archive may hold, in MiB (<c>[AdminApi] content_max_entry_mb</c>); at most <see cref="ContentMaxArchiveMegabytes"/>.</summary>
        public int ContentMaxEntryMegabytes { get; set; } = DefaultContentMaxEntryMegabytes;

        /// <summary>The folder's default name under the data directory.</summary>
        public const string DefaultContentDirectoryName = "admin-content";

        /// <summary>Finished jobs are kept this long (<c>[AdminApi] job_retention_minutes</c>).</summary>
        public int JobRetentionMinutes { get; set; } = DefaultJobRetentionMinutes;

        /// <summary>Requests per administrator per minute for reads (0: no limit). A refused request counts nothing.</summary>
        public int RateLimitReadPerMinute { get; set; } = DefaultRateLimitReadPerMinute;

        /// <summary>Requests per administrator per minute for operations that change something.</summary>
        public int RateLimitWritePerMinute { get; set; } = DefaultRateLimitWritePerMinute;

        /// <summary>Requests per administrator per minute for destructive operations.</summary>
        public int RateLimitDestructivePerMinute { get; set; } = DefaultRateLimitDestructivePerMinute;

        /// <summary>Requests per administrator per minute for alerts, which reach every agent: the spam route.</summary>
        public int RateLimitAnnouncePerMinute { get; set; } = DefaultRateLimitAnnouncePerMinute;

        /// <summary>Requests per administrator per minute for the password check of a website's account jobs (0: no limit, ADR 0052 point 3). A service token counts with its creator, so a website's sign-ins do not share a budget with its creator's other operations.</summary>
        public int RateLimitAuthenticatePerMinute { get; set; } = DefaultRateLimitAuthenticatePerMinute;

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

        /// <summary><c>auto</c> (the default: follow <c>[SharedStore]</c>), <c>memory</c> or <c>resp</c>, as written.</summary>
        public string TokenStore { get; set; } = "auto";

        /// <summary>The process's <c>[SharedStore]</c> section: where tokens go when <see cref="TokenStoreKind"/> is not <c>memory</c>.</summary>
        public SharedStoreSettings SharedStore { get; set; } = new SharedStoreSettings();

        /// <summary>
        /// The removed settings <c>resp_connection</c> and <c>resp_connection_file</c> (now <c>[SharedStore] connection</c> and
        /// <c>connection_file</c>), by name, when the configuration still sets them. Each is a start-up problem.
        /// </summary>
        public IReadOnlyList<string> RemovedRespSettings { get; private set; } = Array.Empty<string>();

        /// <summary>
        /// The removed setting <c>admin_min_god_level</c> (ADR 0036: access follows the scopes an account was granted, and god level plays no part),
        /// as written, when the configuration still sets it; null otherwise. It is ignored; <see cref="AdminApiServer.FromConfig"/> warns once.
        /// </summary>
        public string RemovedAdminMinGodLevel { get; private set; }

        /// <summary>A user login's token lapses after this long unused (sliding).</summary>
        public int SessionIdleMinutes { get; set; } = DefaultSessionIdleMinutes;

        /// <summary>A user login's token lapses this long after it was issued, used or not.</summary>
        public int SessionAbsoluteHours { get; set; } = DefaultSessionAbsoluteHours;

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

        /// <summary>The parsed <see cref="TokenStore"/>, or null when it is none of <c>auto</c>, <c>memory</c> and <c>resp</c>.</summary>
        public TokenStoreKind? TokenStoreKind
        {
            get
            {
                string text = (TokenStore ?? String.Empty).Trim();
                if (text.Length == 0 || text.Equals("auto", StringComparison.OrdinalIgnoreCase))
                    return AdminApi.TokenStoreKind.Auto;
                if (text.Equals("memory", StringComparison.OrdinalIgnoreCase))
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

        /// <param name="environment">The process's environment variables, to tell whether the shared store's connection came from them.</param>
        public static AdminApiSettings FromConfig(IConfigSource source, IDictionary environment)
        {
            AdminApiSettings settings = new AdminApiSettings();
            settings.SharedStore = SharedStoreSettings.FromConfig(source, environment);

            IConfig config = source == null ? null : source.Configs[Section];
            if (config == null)
                return settings;

            settings.Enabled = config.GetBoolean("enabled", settings.Enabled);
            settings.Listen = config.GetString("listen", settings.Listen);
            settings.TlsCertificate = config.GetString("tls_certificate", settings.TlsCertificate);
            settings.TlsKey = config.GetString("tls_key", settings.TlsKey);
            settings.AllowedOrigins = SplitList(config.GetString("allowed_origins", String.Empty));
            settings.TokenStore = config.GetString("token_store", settings.TokenStore);
            settings.RemovedRespSettings = new[] { "resp_connection", "resp_connection_file" }.Where(config.Contains).ToArray();
            if (config.Contains("admin_min_god_level"))
                settings.RemovedAdminMinGodLevel = config.GetString("admin_min_god_level", String.Empty);
            settings.SessionIdleMinutes = config.GetInt("session_idle_minutes", settings.SessionIdleMinutes);
            settings.SessionAbsoluteHours = config.GetInt("session_absolute_hours", settings.SessionAbsoluteHours);
            settings.ContentDirectory = config.GetString("content_directory", settings.ContentDirectory);
            settings.ContentMaxArchiveMegabytes = config.GetInt("content_max_archive_mb", settings.ContentMaxArchiveMegabytes);
            settings.ContentMaxEntryMegabytes = config.GetInt("content_max_entry_mb", settings.ContentMaxEntryMegabytes);
            settings.JobRetentionMinutes = config.GetInt("job_retention_minutes", settings.JobRetentionMinutes);
            settings.RateLimitReadPerMinute = config.GetInt("rate_limit_read_per_minute", settings.RateLimitReadPerMinute);
            settings.RateLimitWritePerMinute = config.GetInt("rate_limit_write_per_minute", settings.RateLimitWritePerMinute);
            settings.RateLimitDestructivePerMinute = config.GetInt("rate_limit_destructive_per_minute", settings.RateLimitDestructivePerMinute);
            settings.RateLimitAnnouncePerMinute = config.GetInt("rate_limit_announce_per_minute", settings.RateLimitAnnouncePerMinute);
            settings.RateLimitAuthenticatePerMinute = config.GetInt("rate_limit_authenticate_per_minute", settings.RateLimitAuthenticatePerMinute);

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

        /// <summary>The content folder's full path: <see cref="ContentDirectory"/> (relative to <c>Util.dataDir()</c>), or <c>admin-content</c> under it.</summary>
        public string ResolvedContentDirectory()
        {
            string path = String.IsNullOrWhiteSpace(ContentDirectory) ? DefaultContentDirectoryName : ContentDirectory.Trim();
            return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(Util.dataDir(), path));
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
                yield return "[AdminApi] token_store \"" + TokenStore + "\" is none of \"auto\", \"memory\" and \"resp\".";

            // The store's own problems (the password rule, both keys, an unreadable file) stop the API only when it will use the store.
            if (kind != AdminApi.TokenStoreKind.Memory)
            {
                foreach (string problem in SharedStore.Problems())
                    yield return problem;
            }

            if (kind == AdminApi.TokenStoreKind.Resp && !SharedStore.IsConfigured)
            {
                yield return "[AdminApi] token_store is \"resp\" but no shared store is configured: set [SharedStore] connection "
                    + "(HALCYON__SHAREDSTORE__CONNECTION) or connection_file.";
            }

            foreach (string removed in RemovedRespSettings)
            {
                yield return "[AdminApi] " + removed + " is removed: the store's connection is [SharedStore] "
                    + (removed == "resp_connection" ? "connection (HALCYON__SHAREDSTORE__CONNECTION)" : "connection_file")
                    + ", the same for every service in the grid. Remove " + removed + " so that the tokens are not kept somewhere you do not expect.";
            }

            if (SessionIdleMinutes < 1)
                yield return "[AdminApi] session_idle_minutes must be at least 1.";

            if (SessionAbsoluteHours < 1)
                yield return "[AdminApi] session_absolute_hours must be at least 1.";

            string contentProblem = Content.ContentDirectoryRules.Problem(ResolvedContentDirectory(), Util.configDir(), Util.dataDir());
            if (contentProblem != null)
                yield return contentProblem;

            if (ContentMaxArchiveMegabytes < 1 || ContentMaxArchiveMegabytes > MaxContentMegabytes)
                yield return "[AdminApi] content_max_archive_mb must be from 1 to " + MaxContentMegabytes + ".";
            if (ContentMaxEntryMegabytes < 1 || ContentMaxEntryMegabytes > ContentMaxArchiveMegabytes)
                yield return "[AdminApi] content_max_entry_mb must be from 1 to content_max_archive_mb.";

            if (JobRetentionMinutes < 1 || JobRetentionMinutes > MaxJobRetentionMinutes)
                yield return "[AdminApi] job_retention_minutes must be from 1 to " + MaxJobRetentionMinutes + ".";

            foreach ((string name, int value) in new[]
            {
                ("rate_limit_read_per_minute", RateLimitReadPerMinute),
                ("rate_limit_write_per_minute", RateLimitWritePerMinute),
                ("rate_limit_destructive_per_minute", RateLimitDestructivePerMinute),
                ("rate_limit_announce_per_minute", RateLimitAnnouncePerMinute),
                ("rate_limit_authenticate_per_minute", RateLimitAuthenticatePerMinute),
            })
            {
                if (value < 0 || value > MaxRateLimitPerMinute)
                    yield return "[AdminApi] " + name + " must be from 0 (no limit) to " + MaxRateLimitPerMinute + ".";
            }
        }
    }
}
