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

using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Services;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Grid.Framework;

namespace Halcyon.Grid.UserServer.Modules
{
    public class GridInfoServiceModule
    {
        protected IGridServiceCore m_core;
        protected GridInfoService m_gridInfoService;
        protected BaseHttpServer m_httpServer;

        public GridInfoServiceModule()
        {
        }

        /// <param name="core">The user server.</param>
        /// <param name="configuration">
        /// The configuration the user server read: <c>Halcyon.toml</c> with the <c>HALCYON__SECTION__KEY</c> variables over it, so that
        /// <c>[GridPages] public_url</c> can come from the environment as the container images set it. <c>null</c> reads <c>Halcyon.toml</c> alone.
        /// </param>
        public void Initialize(IGridServiceCore core, IConfigSource configuration = null)
        {
            m_core = core;
            m_gridInfoService = configuration != null ? new GridInfoService(configuration) : new GridInfoService();
        }

        public void PostInitialize()
        {

        }

        /// <summary>
        /// Tells the grid info where the sign-up modes in force are (the <c>signup_modes</c> row of <c>gridsettings</c>, or the configuration while there is none), so that <c>register</c> is published while
        /// there is a way to sign up and withdrawn when an operator closes it, on every copy, with no restart (ADR 0051 decision 4.2).
        /// </summary>
        public void UseSignUpModes(System.Func<System.Collections.Generic.IReadOnlyList<string>> modes)
        {
            if (m_gridInfoService != null)
                m_gridInfoService.SignUpModes = modes;
        }

        public void RegisterHandlers(BaseHttpServer httpServer)
        {
            m_httpServer = httpServer;

            // Rest
            m_httpServer.AddStreamHandler(new RestStreamHandler("GET", "/get_grid_info", m_gridInfoService.RestGetGridInfoMethod));

            // XmlRpc
            m_httpServer.AddXmlRPCHandler("get_grid_info", m_gridInfoService.XmlRpcGridInfoMethod);

            // New Style
            m_httpServer.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix("get_grid_info"), m_gridInfoService.XmlRpcGridInfoMethod));
        }

        public void Close()
        {
        }
    }
}
