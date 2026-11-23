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

using Halcyon.ApplicationPlugins.ChatLog;
using Halcyon.ApplicationPlugins.CreateCommsManager;
using Halcyon.ApplicationPlugins.DatabaseSchema;
using Halcyon.ApplicationPlugins.LoadRegions;
using Halcyon.ApplicationPlugins.RegionModulesController;
using Halcyon.ApplicationPlugins.SeedRegion;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using log4net;
using Halcyon.Configuration;
using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Console;
using Halcyon.Framework.Health;
using Halcyon.Framework.Servers;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.ClientStack;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Physics.Manager;
using Halcyon.Region.Interfaces;

namespace Halcyon
{
    /// <summary>
    /// Common simulator code
    /// </summary>
    public class HalcyonBase : RegionApplicationBase
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        // These are the names of the plugin-points extended by this
        // class during system startup.

        protected string proxyUrl;
        protected int proxyOffset = 0;
        
        protected bool m_autoCreateClientStack = true;

        /// <summary>
        /// The file used to load and save a region archive if no filename has been specified
        /// </summary>
        protected const string DEFAULT_OAR_BACKUP_FILENAME = "region.oar";

        public ConfigSettings ConfigurationSettings
        {
            get { return m_configSettings; }
            set { m_configSettings = value; }
        }

        protected ConfigSettings m_configSettings;

        protected ConfigurationLoader m_configLoader;

        public ConsoleCommand CreateAccount = null;

        protected List<IStartupStep> m_startupSteps = new List<IStartupStep>();

        /// <summary>The admin API's step (ADR 0019), kept to stop the listener first at shutdown.</summary>
        private AdminApiStartup m_adminApiStartup;

        /// <summary>
        /// The name of this process in the admin API (ADR 0037): <c>simulator-&lt;host&gt;-&lt;port&gt;</c>, which is what <c>confirm</c> must be for a shutdown or a restart, so a request meant for
        /// one region process is not taken by another (two pods on one port have different hosts). A guard against a slip, not a secret.
        /// </summary>
        public string AdminProcessName
        {
            get { return Halcyon.AdminApi.Operations.ProcessNames.ForThisHost("simulator", (int)m_httpServerPort); }
        }

        /// <value>
        /// The config information passed into the region server.
        /// </value>        
        public HalcyonConfigSource ConfigSource
        {
            get { return m_config; }
            set { m_config = value; }
        }

        protected HalcyonConfigSource m_config;

        public List<IClientNetworkServer> ClientServers
        {
            get { return m_clientServers; }
        }

        protected List<IClientNetworkServer> m_clientServers = new List<IClientNetworkServer>();
 
/*
        public uint HttpServerPort
        {
            get { return m_httpServerPort; }
        }
*/
        public ModuleLoader ModuleLoader
        {
            get { return m_moduleLoader; }
            set { m_moduleLoader = value; }
        }

        protected ModuleLoader m_moduleLoader;

        protected IRegistryCore m_applicationRegistry = new RegistryCore();

        public IRegistryCore ApplicationRegistry
        {
            get { return m_applicationRegistry; }
        }

        /// <summary>
        /// Constructor.
        /// </summary>
        /// <param name="configSource"></param>
        public HalcyonBase(IConfigSource configSource) : base()
        {
            LoadConfigSettings(configSource);
            AddHealthChecks();
        }

        /// <summary>The scenes whose heartbeat is running; the liveness check watches these.</summary>
        private readonly ConcurrentDictionary<Scene, byte> m_heartbeatScenes = new ConcurrentDictionary<Scene, byte>();

        /// <summary>The client stack (the UDP server) each scene was given, so that taking a region out of this process stops it and frees its port.</summary>
        private readonly ConcurrentDictionary<Scene, IClientNetworkServer> m_sceneClientServers = new ConcurrentDictionary<Scene, IClientNetworkServer>();

        /// <summary>The non-shared legacy modules picked up for each scene, released from the module loader when the scene leaves the process.</summary>
        private readonly ConcurrentDictionary<Scene, List<IRegionModule>> m_sceneModules = new ConcurrentDictionary<Scene, List<IRegionModule>>();

        private int m_regionsExpected = -1;
        private int m_regionsRegistered;

        /// <summary>The start-up step that reads the region definitions and creates the regions: what "bring a region online" asks for the definitions again (set by <see cref="RunStartupSteps"/>).</summary>
        public LoadRegionsStartup RegionLoading { get; private set; }

        /// <summary>
        /// How many regions this process is configured to run (set once the region configuration has been
        /// read). Start-up is not finished until that many have been created and have registered with the grid.
        /// </summary>
        public void ExpectRegions(int count)
        {
            m_regionsExpected = count;
        }

        /// <summary>
        /// The simulator's health checks (ADR 0028). Live: HTTP answering, and every started region's heartbeat
        /// has ticked within [Health] heartbeat_stall_seconds (a frozen region is worth a restart; a busy one
        /// is not, hence the generous default). Startup: every configured region has been created and registered
        /// with the grid. Neither waits for scripts to start: a large region takes minutes and nothing depends on it.
        /// </summary>
        private void AddHealthChecks()
        {
            int stallSeconds = 120;
            IConfig healthConfig = m_config.Source.Configs["Health"];
            if (healthConfig != null)
                stallSeconds = healthConfig.GetInt("heartbeat_stall_seconds", stallSeconds);
            if (stallSeconds < 1)
                stallSeconds = 120;

            TimeSpan stall = TimeSpan.FromSeconds(stallSeconds);

            Health.AddCheck("region heartbeat", HealthCheckKind.Live, () =>
            {
                // A scene that has stopped for shutdown reports no age, and a stopping process stays live.
                if (Health.IsShuttingDown)
                    return true;

                foreach (Scene scene in m_heartbeatScenes.Keys)
                {
                    TimeSpan? age = scene.HeartbeatAge;
                    if (age.HasValue && age.Value > stall)
                        return false;
                }

                return true;
            });

            Health.AddCheck("regions created and registered with the grid", HealthCheckKind.Startup, () =>
            {
                int expected = m_regionsExpected;
                return expected >= 0 && Volatile.Read(ref m_regionsRegistered) >= expected;
            });
        }

        protected virtual void LoadConfigSettings(IConfigSource configSource)
        {
            m_configLoader = new ConfigurationLoader();
            m_config = m_configLoader.LoadConfigSettings(configSource, out m_configSettings, out m_networkServersInfo);

            // A region with the default grid key lets anyone who can reach its HTTP port be any avatar and rez anything (handoff brief 64): it does not start.
            if (!m_configLoader.CheckGridKeys(m_config.Source))
                Environment.Exit(1);

            ReadExtraConfigSettings();
        }

        protected virtual void ReadExtraConfigSettings()
        {
            IConfig networkConfig = m_config.Source.Configs["Network"];
            if (networkConfig != null)
            {
                proxyUrl = networkConfig.GetString("proxy_url", String.Empty);
                proxyOffset = Int32.Parse(networkConfig.GetString("proxy_offset", "0"));
            }
        }

        protected virtual void RunStartupSteps()
        {
            // The startup sequence, in order. Each step is initialized here and gets a
            // PostInitialize call once all of them exist.
            m_adminApiStartup = new AdminApiStartup();
            LoadRegionsStartup regionLoading = RegionLoading = new LoadRegionsStartup();
            m_startupSteps = new List<IStartupStep>
            {
                // First, before a module loads or a region is created: a database older than this build needs, or made by a newer major, stops the process here (ADR 0047 point 8).
                new DatabaseSchemaStartup(),
                new RegionModulesStartup(),
                new CommunicationsStartup(),
                regionLoading,
                // After the regions have loaded their content and before anything else can change it: the admin API starts listening in the next step.
                new RegionSeedStartup(),
                m_adminApiStartup,
                new ChatLogFileBackend(),
            };

            foreach (IStartupStep step in m_startupSteps)
            {
                m_log.InfoFormat("[STARTUP]: Initializing {0}", step.GetType().Name);
                step.Initialize(this);
            }
        }

        protected override List<string> GetHelpTopics()
        {
            List<string> topics = base.GetHelpTopics();
            Scene s = SceneManager.CurrentOrFirstScene;
            if (s != null && s.GetCommanders() != null)
                topics.AddRange(s.GetCommanders().Keys);

            return topics;
        }

        /// <summary>
        /// Performs startup specific to the region server, including initialization of the scene 
        /// such as loading configuration from disk.
        /// </summary>
        protected override void StartupSpecific()
        {
            IConfig startupConfig = m_config.Source.Configs["Startup"];
            if (startupConfig != null)
            {
                string pidFile = startupConfig.GetString("PIDFile", String.Empty);
                if (!String.IsNullOrEmpty(pidFile))
                    CreatePIDFile(pidFile);
            }

            base.StartupSpecific();

            // Aperture sends every texture and mesh (ADR 0027 point 9), so a region without it configured does not start.
            string apertureProblem = Halcyon.Region.CoreModules.Capabilities.AssetCapsModule.ApertureConfigurationProblem(m_config.Source);
            if (apertureProblem != null)
            {
                m_log.FatalFormat("[STARTUP]: {0}", apertureProblem);
                Environment.Exit(1);
            }

            StartMetrics(m_config.Source, "halcyon-region");

            // Create a ModuleLoader instance
            m_moduleLoader = new ModuleLoader(m_config.Source);

            RunStartupSteps();
            foreach (IStartupStep step in m_startupSteps)
            {
                step.PostInitialize();
            }

            // Only enable logins to the regions once we have completely finished starting up (apart from scripts)
            if ((m_commsManager != null) && (m_commsManager.GridService != null))
            {
                m_commsManager.GridService.RegionLoginsEnabled = true;
            }

            AddPluginCommands();
        }

        protected virtual void AddPluginCommands()
        {
            // If console exists add plugin commands.
            if (m_console != null)
            {
                List<string> topics = GetHelpTopics();

                foreach (string topic in topics)
                {
                    m_console.Commands.AddCommand("plugin", false, "help " + topic,
                                                  "help " + topic,
                                                  "Get help on plugin command '" + topic + "'",
                                                  HandleCommanderHelp);

                    m_console.Commands.AddCommand("plugin", false, topic,
                                                  topic,
                                                  "Execute subcommand for plugin '" + topic + "'",
                                                  null);

                    ICommander commander = null;

                    Scene s = SceneManager.CurrentOrFirstScene;

                    if (s != null && s.GetCommanders() != null)
                    {
                        if (s.GetCommanders().ContainsKey(topic))
                            commander = s.GetCommanders()[topic];
                    }

                    if (commander == null)
                        continue;

                    foreach (string command in commander.Commands.Keys)
                    {
                        m_console.Commands.AddCommand(topic, false,
                                                      topic + " " + command,
                                                      topic + " " + commander.Commands[command].ShortHelp(),
                                                      String.Empty, HandleCommanderCommand);
                    }
                }
            }
        }

        private void HandleCommanderCommand(string module, string[] cmd)
        {
            m_sceneManager.SendCommandToPluginModules(cmd);
        }

        private void HandleCommanderHelp(string module, string[] cmd)
        {
            // Only safe for the interactive console, since it won't
            // let us come here unless both scene and commander exist
            //
            ICommander moduleCommander = SceneManager.CurrentOrFirstScene.GetCommander(cmd[1]);
            if (moduleCommander != null)
                m_console.Notice(moduleCommander.Help);
        }

        protected override void Initialize()
        {
            // Called from base.StartUp()

            m_httpServerPort = m_networkServersInfo.HttpListenerPort;
            InitializeAssetCache();
        }

        /// <summary>
        /// Connects to asset storage and, on first start, stores the default asset set.
        /// </summary>
        protected virtual void InitializeAssetCache()
        {
            m_assetCache = AssetStore.FromConfig(m_config.Source);

            // The mesher is created deep inside physics set-up with no way to be handed the
            // store, and looks it up here instead.
            ProviderRegistry.Instance.RegisterInterface<AssetStore>(m_assetCache);
            m_assetCache.LoadDefaultAssets(m_configSettings.AssetSetsXMLFile);
        }


        /// <summary>
        /// Whether the grid has this region registered at an endpoint other than this process's (another host, UDP port or HTTP port): a region that another process is serving. The grid server accepts a
        /// registration over another's, so the admin API's online route asks first.
        /// </summary>
        public bool RegionRegisteredElsewhere(RegionInfo region)
        {
            RegionInfo known = m_commsManager.GridService.RequestNeighbourInfo(region.RegionID);
            if (known == null)
                return false;

            bool same = String.Equals(known.ExternalHostName, region.ExternalHostName, StringComparison.OrdinalIgnoreCase)
                && known.InternalEndPoint.Port == region.InternalEndPoint.Port
                && known.HttpPort == m_httpServerPort;
            return !same;
        }

        /// <summary>Whether this process admits viewer logins (<c>login enable</c> and <c>login disable</c>, and the admin API's <c>/v1/process/logins</c>).</summary>
        public bool LoginsEnabled
        {
            get { return m_commsManager.GridService.RegionLoginsEnabled; }
        }

        public void ProcessLogin(bool LoginEnabled)
        {
            if (LoginEnabled)
            {
                m_log.Info("[LOGIN]: Login is now enabled.");
                m_commsManager.GridService.RegionLoginsEnabled = true;
            }
            else
            {
                m_log.Info("[LOGIN]: Login is now disabled.");
                m_commsManager.GridService.RegionLoginsEnabled = false;
            }
        }

        /// <summary>
        /// Execute the region creation process.  This includes setting up scene infrastructure.
        /// </summary>
        /// <param name="regionInfo"></param>
        /// <param name="portadd_flag"></param>
        /// <returns></returns>
        public IClientNetworkServer CreateRegion(RegionInfo regionInfo, bool portadd_flag, out IScene scene)
        {
            return CreateRegion(regionInfo, portadd_flag, false, out scene);
        }

        /// <summary>
        /// Execute the region creation process.  This includes setting up scene infrastructure.
        /// </summary>
        /// <param name="regionInfo"></param>
        /// <param name="portadd_flag"></param>
        /// <param name="do_post_init"></param>
        /// <returns></returns>
        /// <param name="exitOnRegistrationFailure">True at start-up: a region that cannot register stops the process (the operator must notice). False when a region is brought online in a running process: the half-made scene is closed and the exception is thrown, and the process carries on.</param>
        public IClientNetworkServer CreateRegion(RegionInfo regionInfo, bool portadd_flag, bool do_post_init, out IScene mscene, bool exitOnRegistrationFailure = true)
        {
            int port = regionInfo.InternalEndPoint.Port;

            // set initial RegionID to originRegionID in RegionInfo. (it needs for loding prims)
            // Commented this out because otherwise regions can't register with
            // the grid as there is already another region with the same UUID
            // at those coordinates. This is required for the load balancer to work.
            // --Mike, 2009.02.25
            //regionInfo.originRegionID = regionInfo.RegionID;

            // set initial ServerURI
            regionInfo.HttpPort = m_httpServerPort;
            // The address a viewer is handed for this region (a proxy's, [Network] public_url); null leaves http://host:port (ADR 0030).
            regionInfo.PublicURI = m_networkServersInfo.PublicUrl;
            
            if (!String.IsNullOrEmpty(proxyUrl) && (portadd_flag))
            {
                // set proxy url to RegionInfo
                regionInfo.proxyUrl = proxyUrl;
                regionInfo.ProxyOffset = proxyOffset;
                Util.XmlRpcCommand(proxyUrl, "AddPort", port, port + proxyOffset, regionInfo.ExternalHostName);
            }

            IClientNetworkServer clientServer;
            Scene scene = SetupScene(regionInfo, proxyOffset, m_config.Source, out clientServer);

            m_log.Info("[MODULES]: Loading Region's modules (old style)");

            List<IRegionModule> modules = m_moduleLoader.PickupModules(scene, RegionModuleCatalog.LegacyRegionModules);

            // This needs to be ahead of the script engine load, so the
            // script module can pick up events exposed by a module
            m_moduleLoader.InitializeSharedModules(scene);

            // Use this in the future, the line above will be deprecated soon
            m_log.Info("[MODULES]: Loading Region's modules (new style)");
            IRegionModulesController controller;
            if (ApplicationRegistry.TryGet(out controller))
            {
                controller.AddRegionToModules(scene);
            }
            else m_log.Error("[MODULES]: The new RegionModulesController is missing...");

            // Check if a (any) permission module has been loaded.
            // This can be any permissions module, including the default PermissionsModule with m_bypassPermissions==true.
            // Permissions are enforced by default; to disable them (the operator's explicit choice, warned about at start),
            // specify [Startup] permissionmodules=DefaultPermissionsModule in the .ini file, and
            // serverside_object_permissions=false, optionally propagate_permissions=false.
            if (!scene.Permissions.IsAvailable())
            {
                m_log.Error("[MODULES]: Permissions module is not set, or set incorrectly.");
                Environment.Exit(1);
                // Note that an Exit here can trigger a PhysX exception but if that happens it is the result of this 
                // permissions problem and hopefully the lot will show this error and intentional exit.
            }

            // The god functions of the script engine are made for a grid that enforces permissions (finding 1 of the review of
            // the bot outfits and the god functions): with them on and every check bypassed, a region does not start.
            string godProblem = Halcyon.Scripting.EngineInterface.GodFunctionsConfigurationProblem(m_config.Source, scene.Permissions.BypassPermissions());
            if (godProblem != null)
            {
                m_log.FatalFormat("[STARTUP]: {0}", godProblem);
                Environment.Exit(1);
            }

            scene.SetModuleInterfaces();

            // this must be done before prims try to rez or they'll rez over no land
            scene.loadAllLandObjectsFromStorage(regionInfo.originRegionID);

            //we need to fire up the scene here. physics may depend ont he heartbeat running
            scene.Start();
            m_heartbeatScenes[scene] = 0;

            // Prims have to be loaded after module configuration since some modules may be invoked during the load            
            scene.LoadPrimsFromStorage(regionInfo.originRegionID);
            
            try
            {
                scene.RegisterRegionWithGrid();
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[STARTUP]: Registration of region with grid failed, aborting startup - {0}", e);

                // Carrying on now causes a lot of confusion down the
                // line - we need to get the user's attention
                if (exitOnRegistrationFailure)
                    Environment.Exit(1);

                // Brought online in a running process: nothing else is running because of this region, so it is closed again and the caller is told.
                try
                {
                    scene.Close();
                }
                catch (Exception closing)
                {
                    m_log.ErrorFormat("[STARTUP]: Closing the region that could not register failed with {0}", closing.GetType().Name);
                }
                byte dropped;
                m_heartbeatScenes.TryRemove(scene, out dropped);
                m_moduleLoader.Release(modules);
                throw;
            }

            // We need to do this after we've initialized the
            // scripting engines.
            scene.CreateScriptInstances();

            scene.EventManager.TriggerParcelPrimCountUpdate();

            m_sceneManager.Add(scene);
            Interlocked.Increment(ref m_regionsRegistered);
            m_sceneModules[scene] = modules;

            if (m_autoCreateClientStack)
            {
                m_clientServers.Add(clientServer);
                m_sceneClientServers[scene] = clientServer;
                clientServer.Start();
            }

            if (do_post_init)
            {
                foreach (IRegionModule module in modules)
                {
                    module.PostInitialize();
                }
            }

            scene.EventManager.OnShutdown += delegate() { ShutdownRegion(scene); };
            // A scene asks for a restart (an estate manager's countdown ran out): the process restarts, every region in it with it (ADR 0037 decision 5).
            scene.EventManager.OnRestartProcessRequested += RestartProcess;

            mscene = scene;
            return clientServer;
        }

        private void ShutdownRegion(Scene scene)
        {
            m_log.DebugFormat("[SHUTDOWN]: Shutting down region {0}", scene.RegionInfo.RegionName);
            IRegionModulesController controller;
            if (ApplicationRegistry.TryGet<IRegionModulesController>(out controller))
            {
                controller.RemoveRegionFromModules(scene);
            }
        }

        /// <summary>
        /// Takes a region out of this process, **keeping everything it holds**: its objects, parcels and settings stay in the database, so the region can be loaded again here or by another
        /// process (moving a region between processes is how load is balanced: ADR 0037, the owner's decisions of 2026-11-17). Closing the scene kicks its agents with a message, persists every changed
        /// object, tells the neighbours, deregisters the region from the grid and stops its modules, physics and threads; then its UDP server is stopped (which frees the port) and the scene
        /// leaves the process's lists. Used by the console's <c>remove-region</c> and by the admin API's offline route. (The console's <c>remove-region</c> used to delete every object first, and the rows with them: a bug.)
        /// </summary>
        public void CloseRegion(Scene scene)
        {
            // Already closed (by an offline job that finished first): nothing to do, and a scene is never closed twice.
            if (!m_sceneManager.Scenes.Contains(scene))
                return;

            // only need to check this if we are not at the
            // root level
            if ((m_sceneManager.CurrentScene != null) &&
                (m_sceneManager.CurrentScene.RegionInfo.RegionID == scene.RegionInfo.RegionID))
            {
                m_sceneManager.TrySetCurrentScene("..");
            }

            m_sceneManager.CloseScene(scene);

            byte ignored;
            m_heartbeatScenes.TryRemove(scene, out ignored);

            IClientNetworkServer clientServer;
            if (m_sceneClientServers.TryRemove(scene, out clientServer))
            {
                try
                {
                    clientServer.Stop();
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[HALCYON]: Stopping the client stack of a closed region failed with {0}", e.GetType().Name);
                }
                m_clientServers.Remove(clientServer);
            }

            List<IRegionModule> modules;
            if (m_sceneModules.TryRemove(scene, out modules))
                m_moduleLoader.Release(modules);
        }

        /// <summary>One region lifecycle change at a time in this process: the admin API's offline, online and backup jobs and the console's <c>remove-region</c> all take it (no double close).</summary>
        public System.Threading.SemaphoreSlim RegionLifecycleGate { get; } = new System.Threading.SemaphoreSlim(1, 1);

        public void RemoveRegion(Scene scene, bool cleanup)
        {
            RegionLifecycleGate.Wait();
            try
            {
                CloseRegion(scene);
            }
            finally
            {
                RegionLifecycleGate.Release();
            }

            if (!cleanup)
                return;

            // Only the region's configuration file goes: its content stays in the database (delete the definition with the admin API's region routes).
            if (!String.IsNullOrEmpty(scene.RegionInfo.RegionFile))
            {
                File.Delete(scene.RegionInfo.RegionFile);
                m_log.InfoFormat("[HALCYON]: deleting region file \"{0}\"", scene.RegionInfo.RegionFile);
            }
        }

        public void RemoveRegion(string name, bool cleanUp)
        {
            Scene target;
            if (m_sceneManager.TryGetScene(name, out target))
                RemoveRegion(target, cleanUp);
        }

        /// <summary>
        /// Create a scene and its initial base structures.
        /// </summary>
        /// <param name="regionInfo"></param>
        /// <param name="clientServer"> </param>
        /// <returns></returns>        
        protected Scene SetupScene(RegionInfo regionInfo, out IClientNetworkServer clientServer)
        {
            return SetupScene(regionInfo, 0, null, out clientServer);
        }

        /// <summary>
        /// Create a scene and its initial base structures.
        /// </summary>
        /// <param name="regionInfo"></param>
        /// <param name="proxyOffset"></param>
        /// <param name="configSource"></param>
        /// <param name="clientServer"> </param>
        /// <returns></returns>
        protected Scene SetupScene(
            RegionInfo regionInfo, int proxyOffset, IConfigSource configSource, out IClientNetworkServer clientServer)
        {
            IPAddress listenIP = regionInfo.InternalEndPoint.Address;
            //if (!IPAddress.TryParse(regionInfo.InternalEndPoint, out listenIP))
            //    listenIP = IPAddress.Parse("0.0.0.0");

            uint port = (uint) regionInfo.InternalEndPoint.Port;

            if (m_autoCreateClientStack)
            {
                clientServer
                    = m_clientStackManager.CreateServer(
                        listenIP, ref port, proxyOffset, regionInfo.m_allow_alternate_ports, configSource,
                        m_assetCache);
            }
            else
            {
                clientServer = null;
            }

            regionInfo.InternalEndPoint.Port = (int) port;

            // TODO: Remove this cruft once MasterAvatar is fully deprecated
            //Master Avatar Setup
            UserProfileData masterAvatar;
            if (regionInfo.MasterAvatarAssignedUUID == UUID.Zero)
            {
                masterAvatar =
                    m_commsManager.UserService.SetupMasterUser(regionInfo.MasterAvatarFirstName,
                                                               regionInfo.MasterAvatarLastName,
                                                               regionInfo.MasterAvatarSandboxPassword);
            }
            else
            {
                masterAvatar = m_commsManager.UserService.SetupMasterUser(regionInfo.MasterAvatarAssignedUUID);
            }

            if (masterAvatar == null)
            {
                regionInfo.MasterAvatarAssignedUUID = UUID.Zero;
                m_log.Error("[PARCEL]: No master avatar found, using null UUID for master avatar.");
                // Should be a fatal error?
            }
            else
            {
                regionInfo.MasterAvatarAssignedUUID = masterAvatar.ID;
                regionInfo.MasterAvatarFirstName = masterAvatar.FirstName;
                regionInfo.MasterAvatarLastName = masterAvatar.SurName;
                m_log.InfoFormat("[PARCEL]: Found master avatar {0} {1} [{2}]",
                        regionInfo.MasterAvatarFirstName,
                        regionInfo.MasterAvatarLastName,
                        regionInfo.MasterAvatarAssignedUUID.ToString()
                        );
            }

            Scene scene = CreateScene(regionInfo, m_storageManager);

            if (m_autoCreateClientStack)
            {
                clientServer.AddScene(scene);
            }

            scene.LoadWorldMap();

            // Jolt is the only physics engine (ADR physics/0003); it builds its own mesher.
            Halcyon.Physics.JoltScene physicsScene = new Halcyon.Physics.JoltScene();
            physicsScene.Initialize(m_config.Source, scene.RegionInfo.RegionID);
            scene.PhysicsScene = physicsScene;
            scene.PhysicsScene.TerrainChannel = scene.Heightmap;
            scene.PhysicsScene.RegionSettings = scene.RegionInfo.RegionSettings;
            scene.PhysicsScene.SetStartupTerrain(scene.Heightmap.GetFloatsSerialized(), scene.Heightmap.RevisionNumber);
            scene.PhysicsScene.SetWaterLevel((float) regionInfo.RegionSettings.WaterHeight);

            return scene;
        }

        protected override StorageManager CreateStorageManager()
        {
            // The region store is MySQL, always (ADR 0039); a region with no connection string says so and stops.
            string storageProblem = ConfigSettings.StorageConnectionProblem(m_configSettings.StorageConnectionString);
            if (storageProblem != null)
            {
                m_log.FatalFormat("[STARTUP]: {0}", storageProblem);
                Environment.Exit(1);
            }

            // The look-alike policy for the paths that only warn (handoff brief 62, part B): an estate is named after its region the first time the region starts, and a look-alike is logged, never refused.
            if (!String.IsNullOrWhiteSpace(m_configSettings.EstateConnectionString))
            {
                Halcyon.Framework.Names.NameGuard.Shared = new Halcyon.Framework.Names.NameGuard(new Halcyon.Data.MySQL.MySQLNameStore(m_configSettings.EstateConnectionString),
                    Halcyon.Framework.Names.NamePolicySettings.From(m_config.Source));
            }

            return
                CreateStorageManager(m_configSettings.StorageConnectionString, m_configSettings.EstateConnectionString);
        }

        protected StorageManager CreateStorageManager(string connectionstring, string estateconnectionstring)
        {
            return new StorageManager("mysql", connectionstring, estateconnectionstring);
        }

        protected override ClientStackManager CreateClientStackManager()
        {
            return new ClientStackManager();
        }

        protected override Scene CreateScene(RegionInfo regionInfo, StorageManager storageManager)
        {
            SceneCommunicationService sceneGridService = new SceneCommunicationService(m_commsManager);

            return new Scene(
                regionInfo, m_commsManager, sceneGridService,
                storageManager, m_moduleLoader, m_configSettings.PhysicalPrim,
                m_configSettings.See_into_region_from_neighbor, m_config.Source);
        }

        # region Setup methods

        /// <summary>
        /// Handler to supply the current status of this sim
        /// </summary>
        /// Currently this is always OK if the simulator is still listening for connections on its HTTP service
        public class SimStatusHandler : IStreamedRequestHandler
        {
            public string Name { get { return "SimStatusHandler"; } }
            public string Description { get { return String.Empty; } }

            public byte[] Handle(string path, Stream request,
                                 OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                return Encoding.UTF8.GetBytes("OK");
            }

            public string ContentType
            {
                get { return "text/plain"; }
            }

            public string HttpMethod
            {
                get { return "GET"; }
            }

            public string Path
            {
                get { return "/simstatus/"; }
            }
        }

        #endregion

        /// <summary>
        /// Performs any last-minute sanity checking and shuts down the region server
        /// </summary>
        public override void ShutdownSpecific()
        {
            if (!String.IsNullOrEmpty(proxyUrl))
            {
                Util.XmlRpcCommand(proxyUrl, "Stop");
            }

            try
            {
                // No admin requests while the regions close.
                m_adminApiStartup?.Dispose();
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[SHUTDOWN]: Ignoring failure during shutdown - {0}", e);
            }

            try
            {
                m_log.Info("[SHUTDOWN]: Closing scene manager");
                m_sceneManager.Close();
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[SHUTDOWN]: Ignoring failure during shutdown - {0}", e);
            }

            try
            {
                m_log.Info("[SHUTDOWN]: Shutting down services");
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[SHUTDOWN]: Ignoring failure during shutdown - {0}", e);
            }
        }

        /// <summary>
        /// Get the start time and up time of Region server
        /// </summary>
        /// <param name="starttime">The first out parameter describing when the Region server started</param>
        /// <param name="uptime">The second out parameter describing how long the Region server has run</param>
        public void GetRunTime(out string starttime, out string uptime)
        {
            starttime = m_startuptime.ToString();
            uptime = (DateTime.Now - m_startuptime).ToString();
        }

        /// <summary>
        /// Get the number of the avatars in the Region server
        /// </summary>
        /// <param name="usernum">The first out parameter describing the number of all the avatars in the Region server</param>
        public void GetAvatarNumber(out int usernum)
        {
            usernum = m_sceneManager.GetCurrentSceneAvatars().Count;
        }

        /// <summary>
        /// Get the number of regions
        /// </summary>
        /// <param name="regionnum">The first out parameter describing the number of regions</param>
        public void GetRegionNumber(out int regionnum)
        {
            regionnum = m_sceneManager.Scenes.Count;
        }
    }

    
    public class HalcyonConfigSource
    {
        public IConfigSource Source;

        public void Save(string path)
        {
            // Generated TOML; comments in the file that was read are not kept (ADR 0016).
            TomlConfigSource.Write(Source, path);
        }
    }
}
