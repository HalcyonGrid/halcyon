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
using System.Net.Http;
using System.Threading.Tasks;
using System.Reflection;
using System.Xml;
using log4net;
using Halcyon.Configuration;

namespace OpenSim.Framework.RegionLoader.Web
{
    /// <summary>
    /// Loads region definitions from a web server (region_info_source = "webserver",
    /// regionload_webserver_url). The server answers with
    /// &lt;Regions&gt;&lt;Root&gt;&lt;Config sim_UUID="..." .../&gt;&lt;/Root&gt;&lt;/Regions&gt;, as the common website toolkit's
    /// RegXML page does. Attributes this code does not know are ignored.
    /// </summary>
    public class RegionLoaderWebServer : IRegionLoader
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private IConfigSource m_configSource;

        /// <summary>How long to wait for the web server. 45 seconds, as it always was.</summary>
        public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(45);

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

            try
            {
                string xmlSource = Download(url);
                m_log.Debug("[WEBLOADER]: Done downloading region information from server. Total Bytes: " +
                            xmlSource.Length);

                XmlDocument xmlDoc = new XmlDocument();
                xmlDoc.LoadXml(xmlSource);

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
                m_log.ErrorFormat("[WEBLOADER]: Could not get the region information from {0}: {1}", url, e.Message);
                return null;
            }
            catch (XmlException e)
            {
                m_log.ErrorFormat("[WEBLOADER]: {0} answered with XML that cannot be read: {1}", url, e.Message);
                return null;
            }
        }

        private string Download(string url)
        {
            using (HttpClient client = new HttpClient { Timeout = Timeout })
            {
                m_log.Debug("[WEBLOADER]: Sending Download Request...");
                using (HttpResponseMessage response = client.GetAsync(url).GetAwaiter().GetResult())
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
