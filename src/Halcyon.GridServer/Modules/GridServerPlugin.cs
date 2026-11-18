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
 *     * Neither the name of the OpenSimulator Project nor the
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
using System.Reflection;
using System.Text;
using log4net;
using Halcyon.Framework;
using Halcyon.Framework.Console;
using Halcyon.Grid.Framework;
using Halcyon.Grid;

namespace Halcyon.Grid.GridServer.Modules
{
    public class GridServerPlugin : IGridPlugin
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        protected GridXmlRpcModule m_gridXmlRpcModule;
        protected GridMessagingModule m_gridMessageModule;
        protected GridRestModule m_gridRestModule;

        protected GridDBService m_gridDBService;

        protected GridConfig m_config;

        protected IGridServiceCore m_core;

        protected ICommandConsole m_console;

        #region IGridPlugin Members

        public void Initialize(GridServerBase gridServer)
        {
            m_core = gridServer;
            m_config = gridServer.Config;
            m_console = MainConsole.Instance;

            AddConsoleCommands();

            SetupGridServices();
        }

        #endregion

        protected virtual void SetupGridServices()
        {
           // m_log.Info("[DATA]: Connecting to Storage Server");
            m_gridDBService = new GridDBService();
            m_gridDBService.AddPlugin(m_config.DatabaseConnect);

            //Register the database access service so modules can fetch it
            // RegisterInterface<GridDBService>(m_gridDBService);

            m_gridMessageModule = new GridMessagingModule();
            m_gridMessageModule.Initialize(m_gridDBService, m_core, m_config);

            m_gridXmlRpcModule = new GridXmlRpcModule();
            m_gridXmlRpcModule.Initialize(m_gridDBService, m_core, m_config);

            m_gridRestModule = new GridRestModule();
            m_gridRestModule.Initialize(m_gridDBService, m_core, m_config);

            m_gridMessageModule.PostInitialize();
            m_gridXmlRpcModule.PostInitialize();
            m_gridRestModule.PostInitialize();
        }

        #region Console Command Handlers

        protected virtual void AddConsoleCommands()
        {
            m_console.Commands.AddCommand("gridserver", false,
                    "enable registration",
                    "enable registration",
                    "Enable new regions to register", HandleRegistration);

            m_console.Commands.AddCommand("gridserver", false,
                    "disable registration",
                    "disable registration",
                    "Disable registering new regions", HandleRegistration);

            m_console.Commands.AddCommand("gridserver", false, "show status",
                    "show status",
                    "Show registration status", HandleShowStatus);
        }

        private void HandleRegistration(string module, string[] cmd)
        {
            // Shared by every copy of the grid server (the admin API's PUT /v1/grid/registration writes the same row).
            bool enable = cmd[0] == "enable";
            if (m_config.Registration == null)
            {
                m_config.AllowRegionRegistration = enable;
                m_log.Info(enable ? "Region registration enabled" : "Region registration disabled");
                return;
            }

            try
            {
                m_config.Registration.Set(enable);
                m_log.Info(enable ? "Region registration enabled (every copy of the grid server)" : "Region registration disabled (every copy of the grid server)");
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.ErrorFormat("Region registration was not changed: the setting could not be stored ({0}). Run hc-database --upgrade --type core if the database has not had core upgrade 13.", e.GetType().Name);
            }
        }

        private void HandleShowStatus(string module, string[] cmd)
        {
            if (m_config.RegistrationAllowed)
            {
                m_log.Info("Region registration enabled.");
            }
            else
            {
                m_log.Info("Region registration disabled.");
            }
        }

        #endregion

        #region IDisposable Members

        public void Dispose()
        {
        }

        #endregion
    }
}
