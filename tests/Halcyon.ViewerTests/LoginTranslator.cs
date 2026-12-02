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
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using LibreMetaverse.StructuredData;
using Halcyon.Framework;
using XmlRpcCore;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// LibreMetaverse 3 logs in with an LLSD POST; Halcyon's login service, answers the XML-RPC
    /// <c>login_to_simulator</c> that the viewers' OpenSim builds send. This is a one-login stand-in for a grid's login
    /// URI that the GridClient is pointed at: it turns the client's LLSD request into the XML-RPC request, sends it to the
    /// real login server, keeps both bodies as they travelled, and gives the client the answer as LLSD. LibreMetaverse
    /// then does the whole login as it does on any grid (it never sees the difference), and the test has the raw
    /// XML-RPC answer.
    /// </summary>
    internal sealed class LoginTranslator : IDisposable
    {
        private static readonly HttpClient s_http = new HttpClient(TestTrust.Handler()) { Timeout = TimeSpan.FromSeconds(60) };

        private readonly HttpListener m_listener = new HttpListener();
        private readonly string m_loginUri;
        private readonly Task m_serving;

        /// <summary>Where to point the client.</summary>
        public Uri Uri { get; private set; }

        /// <summary>When set, the seed capability URL the client is told instead of the region's (the translator's raw answer keeps the real one).</summary>
        public string SeedCapabilityForClient { get; set; }

        /// <summary>The XML-RPC request sent to the login server.</summary>
        public string RawRequest { get; private set; }

        /// <summary>The XML-RPC answer, exactly as the login server sent it.</summary>
        public string RawResponse { get; private set; }

        public LoginTranslator(string loginUri)
        {
            m_loginUri = loginUri;

            int port = ChildProcess.FreeTcpPort();
            m_listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
            m_listener.Start();
            Uri = new Uri("http://127.0.0.1:" + port + "/");
            m_serving = Serve();
        }

        private async Task Serve()
        {
            while (m_listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await m_listener.GetContextAsync();
                }
                catch (Exception)
                {
                    return;
                }

                try
                {
                    byte[] body;
                    using (System.IO.MemoryStream copy = new System.IO.MemoryStream())
                    {
                        await context.Request.InputStream.CopyToAsync(copy);
                        body = copy.ToArray();
                    }

                    XmlRpcRequest request = new XmlRpcRequest("login_to_simulator", new ArrayList { ToStruct((OSDMap)OSDParser.Deserialize(body)) });
                    RawRequest = XmlRpcWire.Serialize(request);

                    using (HttpResponseMessage response = await s_http.PostAsync(m_loginUri, new StringContent(RawRequest, Encoding.UTF8, "text/xml")))
                    {
                        RawResponse = await response.Content.ReadAsStringAsync();
                    }

                    XmlRpcResponse answer = XmlRpcWire.DeserializeResponse(RawResponse);
                    OSD answerOsd = answer.IsFault ? new OSDMap { ["login"] = "false", ["reason"] = "fault", ["message"] = RawResponse } : FromValue(answer.Value);
                    // A viewer whose capabilities are never fetched (the seed it is given goes nowhere): the region sees an agent that has not asked for its seed.
                    if (SeedCapabilityForClient != null && answerOsd is OSDMap answerMap && answerMap.ContainsKey("seed_capability"))
                        answerMap["seed_capability"] = SeedCapabilityForClient;
                    byte[] reply = OSDParser.SerializeLLSDXmlBytes(answerOsd);

                    context.Response.ContentType = "application/llsd+xml";
                    context.Response.OutputStream.Write(reply, 0, reply.Length);
                    context.Response.Close();
                }
                catch (Exception e)
                {
                    RawResponse = RawResponse ?? "translator failed: " + e;
                    context.Response.StatusCode = 502;
                    context.Response.Close();
                }
            }
        }

        /// <summary>The LLSD request as the struct a viewer sends: strings stay strings, booleans become the strings the viewers send.</summary>
        private static Hashtable ToStruct(OSDMap request)
        {
            Hashtable fields = new Hashtable();
            foreach (System.Collections.Generic.KeyValuePair<string, OSD> field in request)
            {
                switch (field.Value.Type)
                {
                    case OSDType.Boolean:
                        fields[field.Key] = field.Value.AsBoolean() ? "true" : "false";
                        break;
                    case OSDType.Integer:
                        fields[field.Key] = field.Value.AsInteger();
                        break;
                    case OSDType.Array:
                        ArrayList items = new ArrayList();
                        foreach (OSD item in (OSDArray)field.Value)
                            items.Add(item.AsString());
                        fields[field.Key] = items;
                        break;
                    default:
                        fields[field.Key] = field.Value.AsString();
                        break;
                }
            }
            return fields;
        }

        /// <summary>An XML-RPC value (as XmlRpcWire hands it back) as LLSD.</summary>
        private static OSD FromValue(object value)
        {
            if (value is Hashtable table)
            {
                OSDMap map = new OSDMap();
                foreach (DictionaryEntry entry in table)
                    map[(string)entry.Key] = FromValue(entry.Value);
                return map;
            }

            if (value is ArrayList list)
            {
                OSDArray array = new OSDArray();
                foreach (object item in list)
                    array.Add(FromValue(item));
                return array;
            }

            if (value is bool b)
                return OSD.FromBoolean(b);
            if (value is int i)
                return OSD.FromInteger(i);
            if (value is double d)
                return OSD.FromReal(d);
            if (value == null)
                return new OSD();
            return OSD.FromString(Convert.ToString(value));
        }

        public void Dispose()
        {
            m_listener.Close();
        }
    }
}
