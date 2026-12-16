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
using System.IO;
using System.Reflection;
using System.Text;
using System.Net;
using log4net;
using Halcyon.Configuration;
using XmlRpcCore;
using Halcyon.Framework.Servers.HttpServer;

namespace Halcyon.Framework.Communications.Services
{
    public class GridInfoService
    {
        private static readonly ILog _log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private Hashtable _info = new Hashtable();

        /// <summary>
        /// Instantiate a GridInfoService object.
        /// </summary>
        /// <param name="configPath">path to config path containing
        /// grid information</param>
        /// <remarks>
        /// GridInfoService uses the [GridInfo] section of the
        /// standard Halcyon.ini file --- which is not optimal, but
        /// anything else requires a general redesign of the config
        /// system.
        /// </remarks>
        public GridInfoService(IConfigSource configSource)
        {
            loadGridInfo(configSource);
        }

        /// <summary>
        /// Default constructor, uses Halcyon.toml.
        /// </summary>
        public GridInfoService()
        {
            try
            {
                IConfigSource configSource = ConfigFiles.OpenWithLegacyFallback(Path.Combine(Util.configDir(), "Halcyon.toml"));
                if (configSource == null)
                    throw new FileNotFoundException("Halcyon.toml");
                loadGridInfo(configSource);
            }
            catch (FileNotFoundException)
            {
                _log.Warn("[GridInfoService] no Halcyon.toml file found --- GridInfoServices WILL NOT BE AVAILABLE to your users");
            }
        }

        /// <summary>
        /// The key a <c>[GridInfo]</c> setting is published under. The configuration ignores case when it looks a key up but keeps the spelling it was first given, and an environment variable's
        /// name is upper case (<c>HALCYON__GRIDINFO__LOGIN</c>, ADR 0016 decision 4), so such a key arrived as <c>LOGIN</c> and a viewer, which reads <c>login</c>, never found it. Every key
        /// the viewers and launchers read is lower case (<c>login</c>, <c>gridname</c>, <c>gridnick</c>, <c>welcome</c>, <c>economy</c>, ...), so a key written entirely in upper case, which is what an
        /// environment variable gives, is published in lower case; a key with any lower-case letter is published as written, so nothing an operator spelled on purpose changes.
        /// </summary>
        private static string PublishedKey(string key)
        {
            foreach (char c in key)
            {
                if (Char.IsLower(c))
                    return key;
            }

            return key.ToLowerInvariant();
        }

        private void loadGridInfo(IConfigSource configSource)
        {
            _info["platform"] = VersionInfo.SoftwareName;
            try
            {
                IConfig gridCfg = configSource.Configs["GridInfo"];
                IConfig netCfg = configSource.Configs["Network"];

                // The simulator runs only as a grid region (ADR 0040), and the servers that serve this are the grid's.
                _info["mode"] = "grid";


                if (null != gridCfg)
                {
                    foreach (string k in gridCfg.GetKeys())
                    {
                        _info[PublishedKey(k)] = gridCfg.GetString(k);
                    }

                    Util.LocationURLPrefix = gridCfg.GetString("slurl_base", String.Empty);
                }
                else if (null != netCfg)
                {
                    _info["login"]
                        = netCfg.GetString(
                            "user_server_url", "http://127.0.0.1:" + ConfigSettings.DefaultUserServerHttpPort.ToString());

                    IssueWarning();
                }
                else
                {
                    _info["login"] = "http://127.0.0.1:" + ConfigSettings.DefaultUserServerHttpPort.ToString() + "/";
                    IssueWarning();
                }
            }
            catch (Exception)
            {
                _log.Debug("[GridInfoService] cannot get grid info from config source, using minimal defaults");
            }
            PublishGridPages(configSource);
            PrepareRegister(configSource);
            PublishPasswordReset(configSource);
            PublishAccountPage(configSource);
            _log.InfoFormat("[GridInfoService] Grid info service initialized with {0} keys", _info.Count);

        }

        /// <summary>
        /// Adds the addresses of the grid's own pages (<c>welcome</c>, <c>about</c>, <c>help</c>, <c>tos</c>, <c>gridstatus</c>) that <c>[GridPages] public_url</c>
        /// implies, for each key <c>[GridInfo]</c> did not set; a key the operator set wins (brief 39 decision 6).
        /// </summary>
        private void PublishGridPages(IConfigSource configSource)
        {
            GridPagesUrls urls = GridPagesUrls.ForGridInfo(configSource);
            foreach (KeyValuePair<string, string> page in urls.Added)
                _info[page.Key] = page.Value;
            foreach (string note in urls.Notes)
                _log.Info("[GridInfoService] " + note);
            foreach (string warning in urls.Warnings)
                _log.Warn("[GridInfoService] " + warning);
        }

        /// <summary>
        /// The viewer's "create account" link (ADR 0051 decision 4.2): <c>register</c> is the sign-up form on <c>[GridPages] public_url</c> while <c>[SignUp] modes</c> (or the modes row of the admin API) is not empty, unless the
        /// operator set <c>[GridInfo] register</c> themselves. With sign-up off nothing is published, as before.
        /// </summary>
        private void PrepareRegister(IConfigSource configSource)
        {
            m_signUpAddress = GridPagesUrls.SignUpPage(configSource, out string note);
            if (note != null)
                _log.Info("[GridInfoService] " + note);

            string text = configSource.Configs["SignUp"]?.GetString("modes", String.Empty) ?? String.Empty;
            try
            {
                m_configuredModes = Halcyon.Framework.Communications.Services.SignUpModes.Normalise(text.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }
            catch (ArgumentException)
            {
                // The user server refuses to start with a setting like that; a process that only serves the grid info sees sign-up as off.
                m_configuredModes = Array.Empty<string>();
            }
        }

        /// <summary>
        /// The viewer's "forgot password" link (ADR 0051 decision 9.5): <c>password</c> is the password reset form on <c>[GridPages] public_url</c> while <c>[PasswordReset] channels</c> is not empty, unless the operator set
        /// <c>[GridInfo] password</c> themselves. The channels are configuration only (nothing changes while the grid runs), so this is decided once, as the other page keys are.
        /// </summary>
        private void PublishPasswordReset(IConfigSource configSource)
        {
            string address = GridPagesUrls.PasswordResetPage(configSource, out string note);
            if (note != null)
                _log.Info("[GridInfoService] " + note);
            if (address != null)
                _info[GridPagesUrls.PasswordKey] = address;
        }

        /// <summary>
        /// The resident's account page (ADR 0051, the note of 2026-12-15): <c>account</c> is the page on <c>[GridPages] public_url</c> while the sign-in page is on, unless the operator set <c>[GridInfo] account</c> themselves. No viewer
        /// reads the key today; a viewer that hands its sign-in cookie to its browsers, or shows an Account menu item for another grid, could use it with no further change here. Decided once, as the other page keys are.
        /// </summary>
        private void PublishAccountPage(IConfigSource configSource)
        {
            string address = GridPagesUrls.AccountPage(configSource, out string note);
            if (note != null)
                _log.Info("[GridInfoService] " + note);
            if (address != null)
                _info[GridPagesUrls.AccountKey] = address;
        }

        private void IssueWarning()
        {
            _log.Warn("[GridInfoService] found no [GridInfo] section in your Halcyon.ini");
            _log.Warn("[GridInfoService] trying to guess sensible defaults, you might want to provide better ones:");
            foreach (string k in _info.Keys)
            {
                _log.WarnFormat("[GridInfoService] {0}: {1}", k, _info[k]);
            }
        }

        /// <summary>
        /// Where the sign-up modes in force are read from at each request (the user server gives it the modes of <c>gridsettings</c> and the configuration, so that closing or opening sign-up through the admin API
        /// adds or takes away <c>register</c> at once). Without it the modes of <c>[SignUp] modes</c> as the grid info read them are in force.
        /// </summary>
        public Func<IReadOnlyList<string>> SignUpModes { get; set; }

        private string m_signUpAddress;
        private IReadOnlyList<string> m_configuredModes = Array.Empty<string>();

        /// <summary>The address published as <c>register</c> now: the sign-up form, while there is a way to sign up and nothing the operator wrote says otherwise; null when there is none.</summary>
        private string RegisterAddress()
        {
            if (m_signUpAddress == null)
                return null;

            IReadOnlyList<string> modes = SignUpModes != null ? SignUpModes() : m_configuredModes;
            return modes != null && modes.Count > 0 ? m_signUpAddress : null;
        }

        public XmlRpcResponse XmlRpcGridInfoMethod(XmlRpcRequest request,IPEndPoint remoteClient)
        {
            XmlRpcResponse response = new XmlRpcResponse();
            Hashtable responseData = new Hashtable();

            _log.Info("[GridInfo]: Request for grid info");

            foreach (string k in _info.Keys)
            {
                responseData[k] = _info[k];
            }
            string register = RegisterAddress();
            if (register != null && !responseData.ContainsKey("register"))
                responseData["register"] = register;
            response.Value = responseData;

            return response;
        }

        /// <summary>
        /// A value as XML text: <c>&amp;</c>, <c>&lt;</c> and <c>&gt;</c> escaped and nothing else, so a value with none of them is written exactly as
        /// before and one with a bare <c>&amp;</c> (a URL with a query) no longer makes the reply not well-formed.
        /// </summary>
        private static string EscapeText(object value)
        {
            string text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? String.Empty;
            return text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        }

        public string RestGetGridInfoMethod(string request, string path, string param,
                                            OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            StringBuilder sb = new StringBuilder();

            sb.Append("<gridinfo>\n");
            foreach (string k in _info.Keys)
            {
                sb.AppendFormat("<{0}>{1}</{0}>\n", k, EscapeText(_info[k]));
            }
            string register = RegisterAddress();
            if (register != null && !_info.ContainsKey("register"))
                sb.AppendFormat("<{0}>{1}</{0}>\n", "register", EscapeText(register));
            sb.Append("</gridinfo>\n");

            return sb.ToString();
        }
    }
}
