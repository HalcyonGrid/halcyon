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
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using System.Reflection;
using System.Xml;
using log4net;
using Halcyon.Configuration;

namespace Halcyon.Framework.RegionLoader.Web
{
    /// <summary>
    /// Loads region definitions from a web server (region_info_source = "webserver",
    /// regionload_webserver_url). The server answers with
    /// &lt;Regions&gt;&lt;Root&gt;&lt;Config sim_UUID="..." .../&gt;&lt;/Root&gt;&lt;/Regions&gt;, as the common website toolkit's
    /// RegXML page does. Attributes this code does not know are ignored.
    ///
    /// <para>The optional <c>regionload_webserver_header</c> (a whole header line, <c>Name: value</c>) is sent with the request, so the loader can read from a server that
    /// wants a credential: the admin API's <c>GET /v1/regions/by-port/{port}?format=regionxml</c> takes <c>Authorization: Bearer &lt;a region:self token&gt;</c>. The value is a
    /// secret and comes from the environment (<c>HALCYON__STARTUP__REGIONLOAD_WEBSERVER_HEADER</c>), never a file; it is never logged.</para>
    /// </summary>
    public class RegionLoaderWebServer : IRegionLoader
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private IConfigSource m_configSource;

        /// <summary>How long to wait for the web server. 45 seconds, as it always was.</summary>
        public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(45);

        /// <summary>The most of an answer that is read: 1 MiB (a toolkit's document for a region is a few hundred bytes).</summary>
        public const int MaxAnswerBytes = 1024 * 1024;

        public void SetIniConfigSource(IConfigSource configSource)
        {
            m_configSource = configSource;
        }

        /// <summary>
        /// Downloads and parses the region definitions.
        /// </summary>
        /// <returns>The regions, or null (after logging why) when there is no usable answer: no
        /// configuration, an empty URL, a server that cannot be reached or answers an error, or a
        /// body that is not a Regions document.</returns>
        public RegionInfo[] LoadRegions()
        {
            if (m_configSource == null)
            {
                m_log.Error("[WEBLOADER]: Unable to load configuration source!");
                return null;
            }

            IConfig startupConfig = (IConfig) m_configSource.Configs["Startup"];
            string url = startupConfig.GetString("regionload_webserver_url", String.Empty).Trim();
            if (String.IsNullOrEmpty(url))
            {
                m_log.Error("[WEBLOADER]: Unable to load webserver URL - URL was empty.");
                return null;
            }

            string headerLine = startupConfig.GetString("regionload_webserver_header", String.Empty).Trim();
            KeyValuePair<string, string>? header = null;
            if (headerLine.Length > 0)
            {
                header = ParseHeader(headerLine);
                if (header == null)
                {
                    // Not the value: it is a credential.
                    m_log.Error("[WEBLOADER]: [Startup] regionload_webserver_header must be one header line, Name: value (for example Authorization: Bearer <token>). Check the setting.");
                    return null;
                }
            }

            try
            {
                string xmlSource = Download(url, header);
                m_log.Debug("[WEBLOADER]: Done downloading region information from server. Total Bytes: " +
                            xmlSource.Length);

                // What the server sends is data to read, not a program: no DTD (a document type is how a small answer is made to expand to gigabytes, or to fetch a file or an
                // address), and nothing is resolved from outside.
                XmlDocument xmlDoc = new XmlDocument { XmlResolver = null };
                using (StringReader text = new StringReader(xmlSource))
                using (XmlReader reader = XmlReader.Create(text, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                {
                    xmlDoc.Load(reader);
                }

                XmlElement regions = xmlDoc.DocumentElement;
                if (regions == null || regions.Name != "Regions")
                {
                    m_log.ErrorFormat("[WEBLOADER]: {0} did not answer with a Regions document.", url);
                    return null;
                }

                RegionInfo[] regionInfos = new RegionInfo[regions.ChildNodes.Count];
                for (int i = 0; i < regions.ChildNodes.Count; i++)
                {
                    m_log.Debug(regions.ChildNodes[i].OuterXml);
                    regionInfos[i] = new RegionInfo("REGION CONFIG #" + (i + 1), regions.ChildNodes[i], false, m_configSource);
                }

                return regionInfos;
            }
            catch (TaskCanceledException)
            {
                m_log.ErrorFormat("[WEBLOADER]: {0} did not answer within {1} seconds.", url, Timeout.TotalSeconds);
                return null;
            }
            catch (HttpRequestException e)
            {
                if (header != null && (e.StatusCode == System.Net.HttpStatusCode.Unauthorized || e.StatusCode == System.Net.HttpStatusCode.Forbidden))
                    m_log.ErrorFormat("[WEBLOADER]: {0} refused the header sent with regionload_webserver_header ({1}); check the credential.", url, (int)e.StatusCode);
                else if (e.StatusCode != null && (int)e.StatusCode >= 300 && (int)e.StatusCode < 400)
                    m_log.ErrorFormat("[WEBLOADER]: {0} answered a redirect ({1}), which is not followed (a redirect would carry regionload_webserver_header to wherever it points); set regionload_webserver_url to the final address.", url, (int)e.StatusCode);
                else
                    m_log.ErrorFormat("[WEBLOADER]: Could not get the region information from {0}: {1}", url, e.Message);
                return null;
            }
            catch (XmlException e)
            {
                m_log.ErrorFormat("[WEBLOADER]: {0} answered with XML that cannot be read: {1}", url, e.Message);
                return null;
            }
        }

        /// <summary>A header line, <c>Name: value</c>: the name a valid header name, the value not empty and with no line break. Null when it is not one.</summary>
        internal static KeyValuePair<string, string>? ParseHeader(string line)
        {
            int colon = line.IndexOf(':');
            if (colon <= 0)
                return null;

            string name = line.Substring(0, colon).Trim();
            string value = line.Substring(colon + 1).Trim();
            if (name.Length == 0 || value.Length == 0 || value.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                return null;
            // The framework is the judge of what a header name may hold.
            using (HttpRequestMessage probe = new HttpRequestMessage())
            {
                if (!probe.Headers.TryAddWithoutValidation(name, value))
                    return null;
            }

            return new KeyValuePair<string, string>(name, value);
        }

        private string Download(string url, KeyValuePair<string, string>? header)
        {
            // No redirect is followed (the header is a credential and would go to wherever it pointed), and no more than MaxAnswerBytes of an answer is read.
            using (HttpClientHandler handler = new HttpClientHandler { AllowAutoRedirect = false })
            using (HttpClient client = new HttpClient(handler) { Timeout = Timeout, MaxResponseContentBufferSize = MaxAnswerBytes })
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                m_log.Debug("[WEBLOADER]: Sending Download Request...");
                if (header != null)
                    request.Headers.TryAddWithoutValidation(header.Value.Key, header.Value.Value);

                using (HttpResponseMessage response = client.SendAsync(request).GetAwaiter().GetResult())
                {
                    response.EnsureSuccessStatusCode();
                    m_log.Debug("[WEBLOADER]: Downloading Region Information From Remote Server...");
                    string text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();

                    // Lines were always joined without their breaks.
                    return String.Concat(text.Split(new[] { '\r', '\n' }, StringSplitOptions.None));
                }
            }
        }
    }
}
