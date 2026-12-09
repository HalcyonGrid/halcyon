/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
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
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;
using Halcyon.Framework;
using XmlRpcCore;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// A viewer, headless: a LibreMetaverse GridClient logged in to the test world. Every later brief's tests use it:
    ///
    /// <code>
    /// await using ViewerSession viewer = await ViewerSession.LogIn(ViewerWorld.Current, account);
    /// </code>
    ///
    /// LibreMetaverse 3 logs in with an LLSD POST, which Halcyon's login service does not take: Halcyon
    /// and the viewers' OpenSim builds, answers the XML-RPC <c>login_to_simulator</c>. A <see cref="LoginTranslator"/> stands
    /// between them for the one login, so the GridClient does the whole login itself (circuit, region handshake, the seed
    /// capability, the event queue) and the session keeps what the login server really said:
    /// <see cref="RawLoginResponse"/> byte for byte, and <see cref="LoginResponse"/> parsed into the Hashtable the
    /// handlers produce. <see cref="RawLogin"/> sends the request without a client, for refusals.
    /// </summary>
    public sealed class ViewerSession : IAsyncDisposable
    {
        /// <summary>What a viewer asks the login server to send back.</summary>
        public static readonly string[] LoginOptions =
        {
            "inventory-root", "inventory-skeleton", "inventory-lib-root", "inventory-lib-owner", "inventory-skel-lib",
            "gestures", "event_categories", "event_notifications", "classified_categories", "buddy-list", "ui-config",
            "tutorial_setting", "login-flags", "global-textures", "adult_compliant",
        };

        private static readonly HttpClient s_http = new HttpClient(TestTrust.Handler()) { Timeout = TimeSpan.FromSeconds(60) };

        public GridClient Client { get; private set; }
        public ViewerAccount Account { get; private set; }
        public ViewerWorld World { get; private set; }

        /// <summary>The body of the XML-RPC answer to <c>login_to_simulator</c>, exactly as the login server sent it.</summary>
        public string RawLoginResponse { get; private set; }

        /// <summary>The answer parsed: the struct as a Hashtable (nested structs Hashtables, arrays ArrayLists).</summary>
        public Hashtable LoginResponse { get; private set; }

        /// <summary>The seed capability, from the login response.</summary>
        public Uri SeedCapability { get; private set; }

        private ViewerSession()
        {
        }

        /// <summary>
        /// Sends <c>login_to_simulator</c> to the login URI as a viewer does, and returns the raw answer without
        /// connecting anything: for tests of the login response itself, and of refusals.
        /// </summary>
        /// <param name="extraFields">Fields to add to, or replace in, the request struct (<c>passwd</c> too, to send a wrong one).</param>
        /// <param name="loginUri">The login URI to use instead of the world's (another copy of the user server); null for the world's own.</param>
        public static async Task<string> RawLogin(ViewerWorld world, ViewerAccount account, string start = "last", IDictionary<string, object> extraFields = null, string loginUri = null)
        {
            Hashtable fields = new Hashtable
            {
                { "first", account.First },
                { "last", account.Last },
                { "passwd", "$1$" + Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(account.Password))).ToLowerInvariant() },
                { "start", start },
                { "channel", "HalcyonViewerTests" },
                { "version", "1.0.0" },
                { "platform", "Lin" },
                { "platform_version", "Linux" },
                { "mac", "00:00:00:00:00:00" },
                { "id0", "00000000000000000000000000000000" },
                { "agree_to_tos", "true" },
                { "read_critical", "true" },
                { "viewer_digest", "" },
                { "last_exec_event", 0 },
                { "options", new ArrayList(LoginOptions) },
            };

            if (extraFields != null)
            {
                foreach (KeyValuePair<string, object> field in extraFields)
                    fields[field.Key] = field.Value;
            }

            XmlRpcRequest request = new XmlRpcRequest("login_to_simulator", new ArrayList { fields });
            using (HttpResponseMessage response = await s_http.PostAsync(loginUri ?? world.LoginUri, new StringContent(XmlRpcWire.Serialize(request), Encoding.UTF8, "text/xml")))
            {
                Assert.That(response.IsSuccessStatusCode, Is.True, "The login server answered " + (int)response.StatusCode + "\n" + world.Logs());
                return await response.Content.ReadAsStringAsync();
            }
        }

        /// <summary>
        /// Logs in and waits for the region handshake: the circuit is up, the seed capability answered and the
        /// event queue polling.
        /// </summary>
        /// <param name="start">"last", "home" or a <c>uri:Region&amp;x&amp;y&amp;z</c> start location.</param>
        /// <param name="prepare">Called with the new client before it logs in, to hook an event that fires during the login (an offline message arrives within moments of it).</param>
        /// <param name="loginUri">The login URI to use instead of the world's (the https address of a test TLS proxy, ADR 0030); null for the world's own.</param>
        /// <param name="seedCapabilityForClient">A seed capability URL to give the client instead of the region's, so that it never reads its capabilities (the region sees an agent that has not fetched its seed; <see cref="SeedCapability"/> is still the real one).</param>
        public static async Task<ViewerSession> LogIn(ViewerWorld world, ViewerAccount account, string start = "last", Action<GridClient> prepare = null, string loginUri = null, string seedCapabilityForClient = null)
        {
            ViewerSession session = new ViewerSession { World = world, Account = account, Client = new GridClient() };
            // A test that put a TLS proxy in front trusts that proxy's root for this client (on top of what the system trusts, and nothing else).
            if (TestTrust.CaBundlePath != null)
                session.Client.Settings.Security.CaBundlePath = TestTrust.CaBundlePath;
            prepare?.Invoke(session.Client);

            try
            {
                using (LoginTranslator translator = new LoginTranslator(loginUri ?? world.LoginUri) { SeedCapabilityForClient = seedCapabilityForClient })
                {
                    LoginParams parameters = session.Client.Network.DefaultLoginParams(account.First, account.Last, account.Password, "HalcyonViewerTests", "1.0.0");
                    parameters.URI = translator.Uri.ToString();
                    parameters.Start = start;

                    using (CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90)))
                    {
                        bool ok = await session.Client.Network.LoginAsync(parameters, timeout.Token);
                        session.RawLoginResponse = translator.RawResponse;
                        Assert.That(ok, Is.True, "The login failed: " + session.Client.Network.LoginStatusCode + " " + session.Client.Network.LoginErrorKey + " " + session.Client.Network.LoginMessage +
                            "\n" + translator.RawResponse + "\n" + world.Logs());
                    }
                }

                XmlRpcResponse answer = XmlRpcWire.DeserializeResponse(session.RawLoginResponse);
                Assert.That(answer.IsFault, Is.False, "The login server sent a fault.\n" + session.RawLoginResponse);
                session.LoginResponse = (Hashtable)answer.Value;
                session.SeedCapability = new Uri((string)session.LoginResponse["seed_capability"]);

                // The region's handshake follows the circuit.
                DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
                while (!session.Client.Network.CurrentSim.HandshakeComplete)
                {
                    Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "The region handshake did not finish.\n" + world.Logs());
                    await Task.Delay(100);
                }
            }
            catch
            {
                await session.DisposeAsync();
                throw;
            }

            return session;
        }

        /// <summary>
        /// What the seed capability offers: the name and URL of every capability the region registered for this agent.
        /// A viewer posts the names it wants; Halcyon answers with all it has whatever the list says.
        /// </summary>
        public async Task<IDictionary<string, Uri>> Capabilities(params string[] requested)
        {
            OSDArray names = new OSDArray();
            foreach (string name in requested)
                names.Add(OSD.FromString(name));

            LlsdResponse response = await PostLlsd(SeedCapability, names);
            Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), "The seed capability refused.\n" + response.Raw);

            Dictionary<string, Uri> capabilities = new Dictionary<string, Uri>();
            foreach (KeyValuePair<string, OSD> capability in (OSDMap)response.Body)
                capabilities[capability.Key] = new Uri(capability.Value.AsString());
            return capabilities;
        }

        /// <summary>The URL of one capability from the seed, or null when the region did not register it.</summary>
        public async Task<Uri> Capability(string name)
        {
            IDictionary<string, Uri> capabilities = await Capabilities(name);
            return capabilities.TryGetValue(name, out Uri url) ? url : null;
        }

        /// <summary>POSTs LLSD (XML notation) to a capability URL, as a viewer does, and returns what came back.</summary>
        public static async Task<LlsdResponse> PostLlsd(Uri capability, OSD body)
        {
            string text = OSDParser.SerializeLLSDXmlString(body);
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, capability))
            {
                request.Content = new StringContent(text, Encoding.UTF8, "application/llsd+xml");
                request.Headers.TryAddWithoutValidation("Accept", "application/llsd+xml");

                using (HttpResponseMessage response = await s_http.SendAsync(request))
                {
                    byte[] bytes = await response.Content.ReadAsByteArrayAsync();
                    return new LlsdResponse(response.StatusCode, response.Content.Headers.ContentType?.MediaType, bytes);
                }
            }
        }

        /// <summary>GETs a capability URL (SimulatorFeatures, MapLayer and the like) and returns what came back.</summary>
        public static async Task<LlsdResponse> GetLlsd(Uri capability)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, capability))
            {
                request.Headers.TryAddWithoutValidation("Accept", "application/llsd+xml");
                using (HttpResponseMessage response = await s_http.SendAsync(request))
                    return new LlsdResponse(response.StatusCode, response.Content.Headers.ContentType?.MediaType, await response.Content.ReadAsByteArrayAsync());
            }
        }

        /// <summary>Sends any method (PATCH, DELETE, COPY...) with an optional LLSD body to a capability URL and returns what came back.</summary>
        public static async Task<LlsdResponse> SendLlsd(HttpMethod method, Uri url, OSD body = null)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                request.Headers.TryAddWithoutValidation("Accept", "application/llsd+xml");
                if (body != null)
                    request.Content = new StringContent(OSDParser.SerializeLLSDXmlString(body), Encoding.UTF8, "application/llsd+xml");
                using (HttpResponseMessage response = await s_http.SendAsync(request))
                    return new LlsdResponse(response.StatusCode, response.Content.Headers.ContentType?.MediaType, await response.Content.ReadAsByteArrayAsync());
            }
        }

        /// <summary>POSTs LLSD to the named capability of this agent.</summary>
        public async Task<LlsdResponse> PostCapability(string name, OSD body)
        {
            Uri url = await Capability(name);
            Assert.That(url, Is.Not.Null, "The region did not offer the capability " + name);
            return await PostLlsd(url, body);
        }

        public async ValueTask DisposeAsync()
        {
            if (Client == null)
                return;

            try
            {
                if (Client.Network.Connected)
                    await Client.Network.LogoutAsync();
            }
            catch (Exception)
            {
                // The test is already over, or failing for another reason; the connection goes with the client.
            }

            Client.Dispose();
            Client = null;
        }
    }

    /// <summary>An answer from a capability: the status, the content type, the bytes, and the LLSD when it is LLSD.</summary>
    public sealed class LlsdResponse
    {
        public HttpStatusCode Status { get; private set; }
        public string ContentType { get; private set; }
        public byte[] Bytes { get; private set; }

        /// <summary>The body as text, for a failure message.</summary>
        public string Raw { get { return Encoding.UTF8.GetString(Bytes); } }

        /// <summary>The body parsed as LLSD, or null when it is empty or is not LLSD.</summary>
        public OSD Body { get; private set; }

        public LlsdResponse(HttpStatusCode status, string contentType, byte[] bytes)
        {
            Status = status;
            ContentType = contentType;
            Bytes = bytes;

            if (bytes.Length > 0)
            {
                try
                {
                    // Some capabilities (FetchInventoryDescendents2 is one) send a UTF-8 byte order mark before the LLSD; viewers
                    // read through it, LibreMetaverse's parser does not.
                    int skip = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
                    Body = OSDParser.Deserialize(skip == 0 ? bytes : bytes[skip..]);
                }
                catch (Exception)
                {
                    Body = null;
                }
            }
        }
    }
}
