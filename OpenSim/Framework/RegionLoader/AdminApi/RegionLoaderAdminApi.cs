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
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Halcyon.Configuration;
using log4net;

namespace OpenSim.Framework.RegionLoader.AdminApi
{
    /// <summary>
    /// Loads this process's region definitions from the admin API (<c>region_info_source = "adminapi"</c>, ADR 0020 point 2, handoff brief 11 stage 2):
    /// <c>GET {adminapi_url}/v1/regions/by-port/{http_listener_port}</c> with <c>Authorization: Bearer {adminapi_token}</c>, a token with scope <c>region:self</c>
    /// made for this port (<c>POST /v1/regions/{id}/tokens</c>). The answer is <b>a list</b>: every definition assigned to this process (today one; several regions
    /// per process are coming back). A definition that is not <c>enabled</c> is skipped with an <c>Info</c> line, so a region taken offline stays offline across a
    /// restart, and a process whose definitions are all disabled starts with no region (an empty array, not an error).
    ///
    /// <para><b>The process must not start with a wrong region</b>, so a refused token, a port nothing is defined for, a definition this version cannot read, an answer
    /// for another port and definitions on more than one external host (unless <c>adminapi_host</c> says which) are errors that return <c>null</c> after logging why (the start-up
    /// step then halts). An API that cannot be reached, answers <c>5xx</c> or <c>429</c>, or does not answer in time is retried with a bounded back-off (<see cref="Attempts"/>,
    /// doubling from <see cref="FirstDelay"/> up to <see cref="MaxDelay"/>), which also covers a grid whose user server is still starting. Nothing logs the token.</para>
    ///
    /// <para>Settings, in <c>[Startup]</c>: <c>adminapi_url</c> (the API's address, no credentials in it), <c>adminapi_token</c> (from the environment, ADR 0016:
    /// <c>HALCYON__STARTUP__ADMINAPI_TOKEN</c>), <c>adminapi_host</c> (optional: the definition's external host, when another host uses the same port number),
    /// <c>adminapi_attempts</c> (default 6). The port is <c>[Network] http_listener_port</c>.</para>
    /// </summary>
    public class RegionLoaderAdminApi : IRegionLoader
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public const int DefaultAttempts = 6;
        public const int MaxAttempts = 20;

        /// <summary>The most of an answer that is read: 1 MiB.</summary>
        public const int MaxAnswerBytes = 1024 * 1024;

        private IConfigSource m_configSource;

        /// <summary>How long one request may take.</summary>
        public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(15);

        /// <summary>The wait after the first failed attempt; each wait after is twice the one before, up to <see cref="MaxDelay"/>.</summary>
        public TimeSpan FirstDelay { get; set; } = TimeSpan.FromSeconds(1);

        public TimeSpan MaxDelay { get; set; } = TimeSpan.FromSeconds(15);

        /// <summary>For tests: how the waits are made.</summary>
        public Action<TimeSpan> Sleep { get; set; } = Thread.Sleep;

        public void SetIniConfigSource(IConfigSource configSource)
        {
            m_configSource = configSource;
        }

        /// <returns>The enabled definitions as regions (an empty array when every definition of the process is disabled), or null (after logging why) when there is no usable answer.</returns>
        public RegionInfo[] LoadRegions()
        {
            if (m_configSource == null)
            {
                m_log.Error("[ADMINAPILOADER]: Unable to load configuration source!");
                return null;
            }

            IConfig startup = m_configSource.Configs["Startup"];
            string baseUrl = (startup?.GetString("adminapi_url", String.Empty) ?? String.Empty).Trim();
            string token = (startup?.GetString("adminapi_token", String.Empty) ?? String.Empty).Trim();
            string host = (startup?.GetString("adminapi_host", String.Empty) ?? String.Empty).Trim();
            int attempts = Math.Max(1, Math.Min(MaxAttempts, startup?.GetInt("adminapi_attempts", DefaultAttempts) ?? DefaultAttempts));
            IConfig network = m_configSource.Configs["Network"];
            int port = network?.GetInt("http_listener_port", (int)ConfigSettings.DefaultRegionHttpPort) ?? (int)ConfigSettings.DefaultRegionHttpPort;

            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out Uri api) || (api.Scheme != Uri.UriSchemeHttp && api.Scheme != Uri.UriSchemeHttps))
            {
                m_log.Error("[ADMINAPILOADER]: [Startup] adminapi_url must be the admin API's address, such as http://userserver:9701, and it is " + (baseUrl.Length == 0 ? "not set." : "not an http or https address."));
                return null;
            }

            if (!String.IsNullOrEmpty(api.UserInfo))
            {
                m_log.Error("[ADMINAPILOADER]: [Startup] adminapi_url must not carry a user name or password: the token is [Startup] adminapi_token.");
                return null;
            }

            if (token.Length == 0)
            {
                m_log.Error("[ADMINAPILOADER]: [Startup] adminapi_token is not set. It is the region:self token made for this region (POST /v1/regions/{id}/tokens); give it in the environment, HALCYON__STARTUP__ADMINAPI_TOKEN, never in a file.");
                return null;
            }

            if (port < 1 || port > 65535)
            {
                m_log.Error("[ADMINAPILOADER]: [Network] http_listener_port is not a port number, so no definition can be looked up.");
                return null;
            }

            string where = api.GetLeftPart(UriPartial.Authority);
            string path = "/v1/regions/by-port/" + port.ToString(CultureInfo.InvariantCulture) + (host.Length == 0 ? String.Empty : "?host=" + Uri.EscapeDataString(host));
            Uri request = new Uri(api, path);

            TimeSpan delay = FirstDelay;
            for (int attempt = 1; ; attempt++)
            {
                (Answer answer, string retryReason) = Ask(request, token);
                if (answer != null)
                    return Build(answer, port, host.Length > 0, where);
                if (retryReason == null)
                    return null;   // Ask said why

                if (attempt >= attempts)
                {
                    m_log.ErrorFormat("[ADMINAPILOADER]: Gave up after {0} attempts: {1} ({2}). No region definition was loaded, so this process will not start.", attempt, retryReason, where);
                    return null;
                }

                m_log.WarnFormat("[ADMINAPILOADER]: {0} ({1}); attempt {2} of {3}, trying again in {4:0.#} seconds.", retryReason, where, attempt, attempts, delay.TotalSeconds);
                Sleep(delay);
                delay = TimeSpan.FromTicks(Math.Min(MaxDelay.Ticks, delay.Ticks * 2));
            }
        }

        private sealed class Answer
        {
            public string Body;
        }

        /// <summary>One request. An answer; or no answer and a reason to try again; or neither (a refusal that is logged here and ends the load).</summary>
        private (Answer Answer, string RetryReason) Ask(Uri request, string token)
        {
            try
            {
                // A process's definitions are a few kilobytes; an answer past a megabyte is not one (a confused or hostile server) and is not read.
                using (HttpClient client = new HttpClient { Timeout = Timeout, MaxResponseContentBufferSize = MaxAnswerBytes })
                using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, request))
                {
                    message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                    using (HttpResponseMessage response = client.SendAsync(message).GetAwaiter().GetResult())
                    {
                        int status = (int)response.StatusCode;
                        if (response.IsSuccessStatusCode)
                            return (new Answer { Body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult() }, null);

                        switch (status)
                        {
                            case 401:
                                m_log.Error("[ADMINAPILOADER]: The admin API refused the token ([Startup] adminapi_token): it is wrong, revoked or expired. Make a new region token (POST /v1/regions/{id}/tokens). This process will not start.");
                                return (null, null);
                            case 403:
                                m_log.Error("[ADMINAPILOADER]: The admin API does not allow this token to read the definitions of this process's port ([Network] http_listener_port): a region token is made for one port. This process will not start.");
                                return (null, null);
                            case 404:
                                m_log.ErrorFormat("[ADMINAPILOADER]: No region definition is for port {0} ([Network] http_listener_port){1}. Create one (POST /v1/regions) with httpPort {0}. This process will not start.",
                                    request.Segments[request.Segments.Length - 1].TrimEnd('/'), request.Query.Length > 0 ? " and this external host (adminapi_host)" : String.Empty);
                                return (null, null);
                            case 408:
                            case 429:
                                return (null, "The admin API answered " + status);
                            default:
                                if (status >= 500)
                                    return (null, "The admin API answered " + status);
                                m_log.ErrorFormat("[ADMINAPILOADER]: The admin API answered {0} to the request for this process's region definitions. This process will not start.", status);
                                return (null, null);
                        }
                    }
                }
            }
            catch (TaskCanceledException)
            {
                return (null, "The admin API did not answer within " + Timeout.TotalSeconds + " seconds");
            }
            catch (HttpRequestException e)
            {
                // The type of failure only: a message may quote an address the operator wrote.
                return (null, "The admin API could not be reached (" + (e.StatusCode?.ToString() ?? e.HttpRequestError.ToString()) + ")");
            }
        }

        private RegionInfo[] Build(Answer answer, int port, bool hostGiven, string where)
        {
            List<Definition> definitions;
            try
            {
                definitions = Parse(answer.Body);
            }
            catch (Exception e) when (e is JsonException || e is FormatException || e is InvalidOperationException || e is KeyNotFoundException || e is OverflowException)
            {
                m_log.ErrorFormat("[ADMINAPILOADER]: {0} answered with region definitions this version cannot read ({1}). This process will not start.", where, e.GetType().Name);
                return null;
            }

            if (definitions.Count == 0)
            {
                m_log.ErrorFormat("[ADMINAPILOADER]: {0} answered with no region definition for port {1}. This process will not start.", where, port);
                return null;
            }

            foreach (Definition definition in definitions)
            {
                if (definition.HttpPort != port)
                {
                    m_log.ErrorFormat("[ADMINAPILOADER]: {0} answered with a definition for port {1}, not {2}. This process will not start.", where, definition.HttpPort, port);
                    return null;
                }
            }

            if (!hostGiven)
            {
                HashSet<string> hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (Definition definition in definitions)
                    hosts.Add(definition.Attributes["external_host_name"]);
                if (hosts.Count > 1)
                {
                    m_log.ErrorFormat("[ADMINAPILOADER]: Region definitions on {0} external hosts use port {1}. Set [Startup] adminapi_host to this region's external host name. This process will not start.", hosts.Count, port);
                    return null;
                }
            }

            List<RegionInfo> regions = new List<RegionInfo>();
            XmlDocument document = new XmlDocument();
            int number = 0;
            foreach (Definition definition in definitions)
            {
                number++;
                if (!definition.Enabled)
                {
                    m_log.InfoFormat("[ADMINAPILOADER]: The definition of region {0} ({1}) is disabled, so it is not started.", definition.Attributes["sim_name"], definition.Attributes["sim_UUID"]);
                    continue;
                }

                XmlElement root = document.CreateElement("Root");
                XmlElement config = document.CreateElement("Config");
                foreach (KeyValuePair<string, string> attribute in definition.Attributes)
                    config.SetAttribute(attribute.Key, attribute.Value);
                root.AppendChild(config);

                // skipConsoleConfig: a missing attribute takes its default and nothing is asked. (RegionInfo asks for the master avatar's names when the owner is the nil
                // UUID, which is what a definition made with no owner has, and a process with no terminal then stops: "master_avatar_first is missing".)
                regions.Add(new RegionInfo("REGION CONFIG #" + number, root, true, m_configSource));
            }

            m_log.InfoFormat("[ADMINAPILOADER]: Loaded {0} of {1} region definition(s) for port {2} from {3}.", regions.Count, definitions.Count, port, where);
            return regions.ToArray();
        }

        private sealed class Definition
        {
            public bool Enabled;
            public int HttpPort;

            /// <summary>The attributes of the region XML (<c>sim_UUID</c>, ...), as <see cref="RegionInfo"/> reads them.</summary>
            public readonly List<KeyValuePair<string, string>> AttributeList = new List<KeyValuePair<string, string>>();

            public Dictionary<string, string> Attributes
            {
                get
                {
                    Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (KeyValuePair<string, string> pair in AttributeList)
                        map[pair.Key] = pair.Value;
                    return map;
                }
            }
        }

        // The JSON name of each field and the attribute of the region XML it becomes (RegionInfo.handleIncomingConfiguration reads the attribute names).
        private static readonly (string Json, string Attribute, char Kind)[] s_fields =
        {
            ("id", "sim_UUID", 's'),
            ("name", "sim_name", 's'),
            ("locationX", "sim_location_x", 'n'),
            ("locationY", "sim_location_y", 'n'),
            ("internalAddress", "internal_ip_address", 's'),
            ("internalPort", "internal_ip_port", 'n'),
            ("allowAlternatePorts", "allow_alternate_ports", 'b'),
            ("externalHost", "external_host_name", 's'),
            ("ownerId", "master_avatar_uuid", 's'),
            ("nonphysicalPrimMax", "nonphysical_prim_max", 'n'),
            ("physicalPrimMax", "physical_prim_max", 'n'),
            ("clampPrimSize", "clamp_prim_size", 'b'),
            ("objectCapacity", "object_capacity", 'n'),
            ("product", "region_product", 'n'),
            ("access", "region_access", 'n'),
            ("outsideIp", "outside_ip", 's'),
        };

        private static List<Definition> Parse(string body)
        {
            List<Definition> definitions = new List<Definition>();
            using (JsonDocument document = JsonDocument.Parse(body))
            {
                foreach (JsonElement region in document.RootElement.GetProperty("regions").EnumerateArray())
                {
                    Definition definition = new Definition
                    {
                        Enabled = region.GetProperty("enabled").GetBoolean(),
                        HttpPort = region.GetProperty("httpPort").GetInt32(),
                    };

                    foreach ((string json, string attribute, char kind) in s_fields)
                    {
                        JsonElement value = region.GetProperty(json);
                        string text;
                        switch (kind)
                        {
                            case 'n':
                                text = value.GetInt64().ToString(CultureInfo.InvariantCulture);
                                break;
                            case 'b':
                                text = value.GetBoolean() ? "true" : "false";
                                break;
                            default:
                                text = value.GetString() ?? String.Empty;
                                break;
                        }

                        definition.AttributeList.Add(new KeyValuePair<string, string>(attribute, text));
                    }

                    definitions.Add(definition);
                }
            }

            return definitions;
        }
    }
}
