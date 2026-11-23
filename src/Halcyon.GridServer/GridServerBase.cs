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
using System.Reflection;
using System.Timers;

using log4net;
using LibreMetaverse;

using Halcyon.Framework;
using Halcyon.Framework.Console;
using Halcyon.Framework.Health;
using Halcyon.Framework.Servers;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Grid.Framework;

namespace Halcyon.Grid.GridServer
{
    /// <summary>
    /// </summary>
    public class GridServerBase : BaseHalcyonServer, IGridServiceCore
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);
        protected GridConfig m_config;
        private Halcyon.AdminApi.AdminApiServer m_adminApi;

        public GridConfig Config
        {
            get { return m_config; }
        }

        protected List<IGridPlugin> m_plugins = new List<IGridPlugin>();

        public virtual void Work()
        {
            m_console.Notice("Enter help for a list of commands\n");

            while (true)
            {
                m_console.Prompt();
            }
        }

        public GridServerBase()
        {
            m_console = ConsoleFactory.Create("Grid");
            MainConsole.Instance = m_console;
        }

        protected override void StartupSpecific()
        {
            // [Metrics] from the environment only, as [AdminApi]: these servers read no Halcyon.toml.
            StartMetrics(new Halcyon.Configuration.EnvironmentConfigSource(), "halcyon-gridserver");
            ConfigureShutdownDrain(new Halcyon.Configuration.EnvironmentConfigSource(), "GridServer");

            m_config = new GridConfig("GRID SERVER", (Path.Combine(Util.configDir(), "GridServer_Config.xml")));

            // A grid server whose keys are empty or "null" would let anyone register a region and be told every region's keys (handoff brief 64): it does not start.
            if (!GridKeySettings.Enforce(m_log, m_config.CheckGridKeys()))
                Environment.Exit(1);

            // The schema gate (ADR 0047 point 8): the grid's database is read once before anything listens; older than this build needs, or made by a newer major, is exit code 1.
            if (!Halcyon.Data.SchemaGate.Passes("GRID SERVER", new[] { Halcyon.Data.SchemaTarget.Core(m_config.DatabaseConnect ?? String.Empty) }))
                Environment.Exit(Halcyon.Data.SchemaGate.ExitCode);

            // Whether regions may register is a row of gridsettings (core upgrade 13) that every copy of the grid server reads on each registration, so an operator who closes it closes it for every copy
            // and a restart keeps it (ADR 0037, brief 43 stage 2); allow_region_registration is what there is while there is no row.
            if (!String.IsNullOrWhiteSpace(m_config.DatabaseConnect))
                m_config.Registration = new Halcyon.Data.MySQL.RegistrationSetting(new Halcyon.Data.MySQL.MySQLGridSettings(m_config.DatabaseConnect), m_config.AllowRegionRegistration, TimeSpan.Zero);

            // The look-alike policy for a region that registers (handoff brief 62, part B): a name that looks like another region's, or matches a reserved pattern, is logged and kept, never refused.
            // [NamePolicy] from the environment, as [AdminApi] is: HALCYON__NAMEPOLICY__CONFUSABLES.
            if (!String.IsNullOrWhiteSpace(m_config.DatabaseConnect))
            {
                Halcyon.Framework.Names.NameGuard.Shared = new Halcyon.Framework.Names.NameGuard(new Halcyon.Data.MySQL.MySQLNameStore(m_config.DatabaseConnect),
                    Halcyon.Framework.Names.NamePolicySettings.From(new Halcyon.Configuration.EnvironmentConfigSource()));
            }

            m_log.Info("[GRID]: Starting HTTP process");
            m_httpServer = new BaseHttpServer(m_config.HttpPort, null);
            HealthHttpHandler.Register(m_httpServer, Health);

            LoadPlugins();

            m_httpServer.Start();

            // The admin API (ADR 0019, 0031), off unless HALCYON__ADMINAPI__ENABLED=true. The grid servers read [AdminApi]
            // from the environment only: where one installation shares Halcyon.toml between a simulator and the grid
            // servers, the simulator's [AdminApi] must not start a second listener on the same address here.
            // It serves tokens (this process's; no accounts here: logging in is the user server's).
            Halcyon.Configuration.EnvironmentConfigSource adminApiEnvironment = new Halcyon.Configuration.EnvironmentConfigSource();
            Halcyon.Configuration.ObsoleteSettings.Warn(adminApiEnvironment);
            m_adminApi = Halcyon.AdminApi.AdminApiServer.FromConfig(adminApiEnvironment,
                new[]
                {
                    Halcyon.AdminApi.Auth.TokenRoutes.Group(),
                    // The process routes (shutdown, no restart) and the jobs and their event stream: every API-hosting process serves them (ADR 0037).
                    Halcyon.AdminApi.Operations.ProcessRoutes.Group(new Halcyon.AdminApi.Operations.ProcessControl
                    {
                        Name = Halcyon.AdminApi.Operations.ProcessNames.ForThisHost("gridserver", (int)m_config.HttpPort),
                        Version = VersionInfo.Version,
                        StartedAt = StartedAt,
                        Shutdown = () => Shutdown(),
                    }),
                    Halcyon.AdminApi.Jobs.JobRoutes.JobsGroup(),
                    Halcyon.AdminApi.Jobs.JobRoutes.EventsGroup(),
                    // This process's log and its level (brief 43 stage 4): the console appender's lines, cleaned.
                    Halcyon.AdminApi.Diagnostics.DiagnosticsRoutes.Group(Halcyon.AdminApi.Diagnostics.DiagnosticsRoutes.FindConsoleAppender()),
                    Halcyon.AdminApi.Grid.GridRoutes.GridServerGroup(Halcyon.AdminApi.Operations.ProcessNames.ForThisHost("gridserver", (int)m_config.HttpPort),
                        () => m_config.RegistrationAllowed,
                        enabled =>
                        {
                            if (m_config.Registration == null)
                                throw new InvalidOperationException("The grid server has no database for its shared settings.");
                            m_config.Registration.Set(enabled);
                        }),
                },
                () => !Health.IsShuttingDown);
            if (m_adminApi != null)
                Halcyon.Security.PrincipalInvalidation.Current = new Halcyon.AdminApi.Auth.TokenStorePrincipalInvalidator(m_adminApi.TokenStore);
            m_adminApi?.Start();

            base.StartupSpecific();
        }

        protected virtual void LoadPlugins()
        {
            m_plugins = new List<IGridPlugin> { new Halcyon.Grid.GridServer.Modules.GridServerPlugin() };

            foreach (IGridPlugin plugin in m_plugins)
                plugin.Initialize(this);
        }

        public override void ShutdownSpecific()
        {
            if (m_adminApi != null)
                Halcyon.Security.PrincipalInvalidation.Current = null;
            m_adminApi?.Dispose();
            foreach (IGridPlugin plugin in m_plugins) plugin.Dispose();
        }

        #region IServiceCore
        protected Dictionary<Type, object> m_moduleInterfaces = new Dictionary<Type, object>();

        /// <summary>
        /// Register an Module interface.
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="iface"></param>
        public void RegisterInterface<T>(T iface)
        {
            lock (m_moduleInterfaces)
            {
                if (!m_moduleInterfaces.ContainsKey(typeof(T)))
                {
                    m_moduleInterfaces.Add(typeof(T), iface);
                }
            }
        }

        public bool TryGet<T>(out T iface)
        {
            if (m_moduleInterfaces.ContainsKey(typeof(T)))
            {
                iface = (T)m_moduleInterfaces[typeof(T)];
                return true;
            }
            iface = default(T);
            return false;
        }

        public T Get<T>()
        {
            return (T)m_moduleInterfaces[typeof(T)];
        }

        public BaseHttpServer GetHttpServer()
        {
            return m_httpServer;
        }
        #endregion
    }
}
