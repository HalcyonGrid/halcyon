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

namespace Halcyon.Framework.RegionLoader.AdminApi
{
    /// <summary>
    /// Loads this process's region definitions from the admin API (<c>region_info_source = "adminapi"</c>, ADR 0020 point 2, handoff brief 11 stage 2):
    /// <c>GET {adminapi_url}/v1/regions/by-port/{http_listener_port}</c> with <c>Authorization: Bearer {adminapi_token}</c>, a token with scope <c>region:self</c>
    /// made for this port (<c>POST /v1/regions/{id}/tokens</c>). The answer is <b>a list</b>: every definition assigned to this process (today one; several regions
    /// per process are coming back). A definition that is not <c>enabled</c> is skipped with an <c>Info</c> line, so a region taken offline stays offline across a
    /// restart, and a process whose definitions are all disabled starts with no region (an empty array, not an error).
    ///
    /// <para><b>The process must not start with a wrong region</b>, so a refused token, a port nothing is defined for, a definition this version cannot read, an answer
    /// for another port, definitions on more than one external host (unless <c>adminapi_host</c> says which), a definition whose host is not the one asked for, an enabled
    /// definition with <b>no owner</b> (the simulator would look for, or make, an account called Test User) or with a value the region rules refuse, and a region that
    /// <c>RegionInfo</c> built with anything but what the definition says (it replaces a value that starts with <c>$</c> by an environment variable, and a value it cannot
    /// read by a default) are errors that return <c>null</c> after logging why (the start-up step then halts). An API that cannot be reached, answers <c>5xx</c> or <c>429</c>, or does not answer in time is retried with a bounded back-off (<see cref="Attempts"/>,
    /// doubling from <see cref="FirstDelay"/> up to <see cref="MaxDelay"/>), which also covers a grid whose user server is still starting. A redirect is never followed (the token would
    /// go with it), at most <see cref="MaxAnswerBytes"/> of an answer is read, and a path in <c>adminapi_url</c> (a reverse proxy's prefix) is kept. Nothing logs the token or the
    /// request's URL beyond its host and port; a region's name is logged only when it is one the API accepts.</para>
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

        /// <summary>The ids of the definitions the last <see cref="LoadRegions"/> found for this process and skipped because they are not enabled (what "bring a region online" answers <c>region_disabled</c> for).</summary>
        public IReadOnlyList<Guid> DisabledRegionIds { get; private set; } = Array.Empty<Guid>();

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
            if (api.Scheme == Uri.UriSchemeHttp && !api.IsLoopback)
            {
                // Said once, at the start of the load, not at each attempt.
                m_log.WarnFormat("[ADMINAPILOADER]: [Startup] adminapi_url is http, not https, and {0} is not this machine: the region token crosses the network in the clear. Use https, or keep the traffic on a private network.", api.Host);
            }

            // The API's own path (a reverse proxy's prefix) is kept: the route is appended to it, with no leading slash, or a base of /api/ would lose its /api/.
            string basePath = api.AbsolutePath.EndsWith("/", StringComparison.Ordinal) ? api.AbsolutePath : api.AbsolutePath + "/";
            Uri baseUri = new Uri(where + basePath);
            Uri request = new Uri(baseUri, "v1/regions/by-port/" + port.ToString(CultureInfo.InvariantCulture) + (host.Length == 0 ? String.Empty : "?host=" + Uri.EscapeDataString(host)));

            TimeSpan delay = FirstDelay;
            for (int attempt = 1; ; attempt++)
            {
                (Answer answer, string retryReason) = Ask(request, token);
                if (answer != null)
                    return Build(answer, port, host, where);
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
                // No redirect is followed (the token would go to wherever it pointed), and a process's definitions are a few kilobytes: an answer past a megabyte is not one
                // (a confused or hostile server) and is not read.
                using (HttpClientHandler handler = new HttpClientHandler { AllowAutoRedirect = false })
                using (HttpClient client = new HttpClient(handler) { Timeout = Timeout, MaxResponseContentBufferSize = MaxAnswerBytes })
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
                                m_log.Error("[ADMINAPILOADER]: The admin API does not allow this token to read the definitions of this process's port ([Network] http_listener_port): a region token is made for one port and host. This process will not start.");
                                return (null, null);
                            case 404:
                                m_log.ErrorFormat("[ADMINAPILOADER]: No region definition is for port {0} ([Network] http_listener_port){1}. Create one (POST /v1/regions) with httpPort {0}. This process will not start.",
                                    request.Segments[request.Segments.Length - 1].TrimEnd('/'), request.Query.Length > 0 ? " and this external host (adminapi_host)" : String.Empty);
                                return (null, null);
                            case 408:
                            case 429:
                                return (null, "The admin API answered " + status);
                            default:
                                if (status >= 300 && status < 400)
                                {
                                    m_log.ErrorFormat("[ADMINAPILOADER]: The admin API answered a redirect ({0}), which is not followed (the token would go with it). Set [Startup] adminapi_url to the address the API is really at. This process will not start.", status);
                                    return (null, null);
                                }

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

        private RegionInfo[] Build(Answer answer, int port, string hostAsked, string where)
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

                if (hostAsked.Length > 0 && !String.Equals(definition.ExternalHost, hostAsked, StringComparison.OrdinalIgnoreCase))
                {
                    m_log.ErrorFormat("[ADMINAPILOADER]: {0} answered with the definition {1}, whose external host is not the adminapi_host that was asked for. This process will not start.", where, definition.Id);
                    return null;
                }
            }

            if (hostAsked.Length == 0)
            {
                HashSet<string> hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (Definition definition in definitions)
                    hosts.Add(definition.ExternalHost);
                if (hosts.Count > 1)
                {
                    m_log.ErrorFormat("[ADMINAPILOADER]: Region definitions on {0} external hosts use port {1}. Set [Startup] adminapi_host to this region's external host name. This process will not start.", hosts.Count, port);
                    return null;
                }
            }

            List<RegionInfo> regions = new List<RegionInfo>();
            List<Guid> disabled = new List<Guid>();
            DisabledRegionIds = disabled;
            XmlDocument document = new XmlDocument();
            int number = 0;
            foreach (Definition definition in definitions)
            {
                number++;
                if (!definition.Enabled)
                {
                    disabled.Add(definition.Id);
                    m_log.InfoFormat("[ADMINAPILOADER]: The definition of region {0} ({1}) is disabled, so it is not started.", Shown(definition.Name), definition.Id);
                    continue;
                }

                string problem = definition.Problem();
                if (problem != null)
                {
                    m_log.ErrorFormat("[ADMINAPILOADER]: The definition {0} ({1}) {2}. Fix it with PUT /v1/regions/{0}. This process will not start.", definition.Id, Shown(definition.Name), problem);
                    return null;
                }

                RegionInfo region;
                try
                {
                    XmlElement root = document.CreateElement("Root");
                    XmlElement config = document.CreateElement("Config");
                    foreach (KeyValuePair<string, string> attribute in definition.Attributes())
                        config.SetAttribute(attribute.Key, attribute.Value);
                    root.AppendChild(config);

                    // skipConsoleConfig: a missing attribute takes its default and nothing is asked of a terminal (a process under a supervisor has none).
                    region = new RegionInfo("REGION CONFIG #" + number, root, true, m_configSource);
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[ADMINAPILOADER]: The definition {0} could not be turned into a region ({1}). This process will not start.", definition.Id, e.GetType().Name);
                    return null;
                }

                // RegionInfo reads a value that starts with $ as the name of an environment variable and takes a default for a value it cannot read: a region that is not what the
                // definition says is never started (a name of the process's secrets, or a region under a random id).
                string differs = definition.Differs(region);
                if (differs != null)
                {
                    m_log.ErrorFormat("[ADMINAPILOADER]: The region built from the definition {0} has a different {1} than the definition says. This process will not start.", definition.Id, differs);
                    return null;
                }

                regions.Add(region);
            }

            m_log.InfoFormat("[ADMINAPILOADER]: Loaded {0} of {1} region definition(s) for port {2} from {3}.", regions.Count, definitions.Count, port, where);
            return regions.ToArray();
        }

        /// <summary>A region's name for a log line: the name if the API would have accepted it, else a placeholder (a name is data from a server, and may hold a line break or an escape sequence).</summary>
        private static string Shown(string name)
        {
            return Halcyon.Framework.Communications.RegionDefinitionRules.IsValidName(name) ? name : "(a name the API would not accept)";
        }

        /// <summary>One definition as the API answered it, typed: anything that is not what its field must be is a <see cref="FormatException"/>.</summary>
        private sealed class Definition
        {
            public Guid Id;
            public string Name;
            public uint LocationX;
            public uint LocationY;
            public string InternalAddress;
            public int InternalPort;
            public string ExternalHost;
            public int HttpPort;
            public bool AllowAlternatePorts;
            public Guid OwnerId;
            public int NonphysicalPrimMax;
            public int PhysicalPrimMax;
            public bool ClampPrimSize;
            public int ObjectCapacity;
            public int Product;
            public int Access;
            public string OutsideIp;
            public bool Enabled;

            /// <summary>Why this definition cannot start a region, or null. Checked for an enabled definition only: a disabled one is skipped, whatever it holds.</summary>
            public string Problem()
            {
                if (OwnerId == Guid.Empty)
                    return "has no owner (ownerId is the nil UUID): the simulator would look for, or make, an account called Test User";
                if (!Halcyon.Framework.Communications.RegionDefinitionRules.IsValidName(Name))
                    return "has a name the API would not accept";
                if (!Halcyon.Framework.Communications.RegionDefinitionRules.IsValidCoordinate(LocationX) || !Halcyon.Framework.Communications.RegionDefinitionRules.IsValidCoordinate(LocationY))
                    return "has a location out of range";
                if (!Halcyon.Framework.Communications.RegionDefinitionRules.IsValidPort(InternalPort) || !Halcyon.Framework.Communications.RegionDefinitionRules.IsValidPort(HttpPort))
                    return "has a port out of range";
                if (!Halcyon.Framework.Communications.RegionDefinitionRules.IsValidAddress(InternalAddress) || !Halcyon.Framework.Communications.RegionDefinitionRules.IsValidExternalHost(ExternalHost)
                    || !Halcyon.Framework.Communications.RegionDefinitionRules.IsValidOutsideIp(OutsideIp))
                    return "has an address or host the API would not accept";
                return null;
            }

            /// <summary>The XML attributes <see cref="RegionInfo"/> reads (the names of the region XML), in the website toolkit's order.</summary>
            public IEnumerable<KeyValuePair<string, string>> Attributes()
            {
                yield return Pair("sim_UUID", Id.ToString("D"));
                yield return Pair("sim_name", Name);
                yield return Pair("sim_location_x", LocationX.ToString(CultureInfo.InvariantCulture));
                yield return Pair("sim_location_y", LocationY.ToString(CultureInfo.InvariantCulture));
                yield return Pair("internal_ip_address", InternalAddress);
                yield return Pair("internal_ip_port", InternalPort.ToString(CultureInfo.InvariantCulture));
                yield return Pair("allow_alternate_ports", AllowAlternatePorts ? "true" : "false");
                yield return Pair("external_host_name", ExternalHost);
                yield return Pair("master_avatar_uuid", OwnerId.ToString("D"));
                yield return Pair("nonphysical_prim_max", NonphysicalPrimMax.ToString(CultureInfo.InvariantCulture));
                yield return Pair("physical_prim_max", PhysicalPrimMax.ToString(CultureInfo.InvariantCulture));
                yield return Pair("clamp_prim_size", ClampPrimSize ? "true" : "false");
                yield return Pair("object_capacity", ObjectCapacity.ToString(CultureInfo.InvariantCulture));
                yield return Pair("region_product", Product.ToString(CultureInfo.InvariantCulture));
                yield return Pair("region_access", Access.ToString(CultureInfo.InvariantCulture));
                yield return Pair("outside_ip", OutsideIp);
            }

            private static KeyValuePair<string, string> Pair(string key, string value)
            {
                return new KeyValuePair<string, string>(key, value);
            }

            /// <summary>The first setting of <paramref name="region"/> that is not what this definition says, or null when every one is.</summary>
            public string Differs(RegionInfo region)
            {
                if (region.RegionID != new LibreMetaverse.UUID(Id))
                    return "id";
                if (!String.Equals(region.RegionName, Name, StringComparison.Ordinal))
                    return "name";
                if (region.RegionLocX != LocationX || region.RegionLocY != LocationY)
                    return "location";
                if (region.InternalEndPoint == null || region.InternalEndPoint.Port != InternalPort || !region.InternalEndPoint.Address.Equals(IPAddress.Parse(InternalAddress)))
                    return "internal address or port";
                if (!String.Equals(region.ExternalHostName, ExternalHost, StringComparison.Ordinal))
                    return "external host";
                if (region.MasterAvatarAssignedUUID != new LibreMetaverse.UUID(OwnerId))
                    return "owner";
                return null;
            }
        }

        private static List<Definition> Parse(string body)
        {
            List<Definition> definitions = new List<Definition>();
            using (JsonDocument document = JsonDocument.Parse(body))
            {
                foreach (JsonElement region in document.RootElement.GetProperty("regions").EnumerateArray())
                {
                    definitions.Add(new Definition
                    {
                        Id = Guid.Parse(region.GetProperty("id").GetString()),
                        Name = region.GetProperty("name").GetString() ?? throw new FormatException("name"),
                        LocationX = region.GetProperty("locationX").GetUInt32(),
                        LocationY = region.GetProperty("locationY").GetUInt32(),
                        InternalAddress = region.GetProperty("internalAddress").GetString() ?? throw new FormatException("internalAddress"),
                        InternalPort = region.GetProperty("internalPort").GetInt32(),
                        ExternalHost = region.GetProperty("externalHost").GetString() ?? throw new FormatException("externalHost"),
                        HttpPort = region.GetProperty("httpPort").GetInt32(),
                        AllowAlternatePorts = region.GetProperty("allowAlternatePorts").GetBoolean(),
                        OwnerId = Guid.Parse(region.GetProperty("ownerId").GetString()),
                        NonphysicalPrimMax = region.GetProperty("nonphysicalPrimMax").GetInt32(),
                        PhysicalPrimMax = region.GetProperty("physicalPrimMax").GetInt32(),
                        ClampPrimSize = region.GetProperty("clampPrimSize").GetBoolean(),
                        ObjectCapacity = region.GetProperty("objectCapacity").GetInt32(),
                        Product = region.GetProperty("product").GetInt32(),
                        Access = region.GetProperty("access").GetInt32(),
                        OutsideIp = region.GetProperty("outsideIp").GetString() ?? String.Empty,
                        Enabled = region.GetProperty("enabled").GetBoolean(),
                    });
                }
            }

            return definitions;
        }
    }
}
