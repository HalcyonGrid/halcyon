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
using System.Reflection;
using System.Threading;
using log4net;
using Halcyon.Framework;
using Halcyon.Framework.RegionLoader.AdminApi;
using Halcyon.Framework.RegionLoader.Filesystem;
using Halcyon.Framework.RegionLoader.Web;
using Halcyon.Region.CoreModules.Agent.AssetTransaction;
using Halcyon.Region.CoreModules.Avatar.InstantMessage;
using Halcyon.Region.CoreModules.Scripting.DynamicTexture;
using Halcyon.Region.CoreModules.Scripting.LoadImageURL;
using Halcyon.Region.CoreModules.Scripting.XMLRPC;

namespace Halcyon.ApplicationPlugins.LoadRegions
{
    public class LoadRegionsStartup : IStartupStep, IRegionCreator
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public event NewRegionCreated OnNewRegionCreated;
        private NewRegionCreated m_newRegionCreatedHandler;

        #region IStartupStep Members

        protected HalcyonBase m_halcyon;

        public void Initialize(HalcyonBase halcyon)
        {
            m_halcyon = halcyon;
            m_halcyon.ApplicationRegistry.RegisterInterface<IRegionCreator>(this);
        }

        public void PostInitialize()
        {
            //m_log.Info("[LOADREGIONS]: Load Regions addin being initialized");

            IRegionLoader regionLoader = CreateLoader();
            RegionInfo[] regionsToLoad;
            try
            {
                regionsToLoad = regionLoader.LoadRegions();
            }
            catch (Halcyon.Configuration.ConfigException e)
            {
                // A region definition with a value that cannot be used (outside_ip that is neither an IPv4 address nor a DNS name, ADR 0030): the message names the key, never the value.
                m_log.FatalFormat("[LOADREGIONS]: Halting startup: {0}", e.Message);
                Environment.Exit(1);
                return;
            }

            if (regionsToLoad == null)
            {
                // The loader has already said why.
                m_log.Error("[LOADREGIONS]: Halting startup: no region configuration could be loaded");
                Environment.Exit(1);
            }

            if (regionsToLoad.Length == 0)
            {
                // A region source that lists no region to start (every definition disabled: a region taken offline stays offline across a restart; or a web server that answers
                // <Regions/>) leaves nothing to start. The region modules' PostInitialize assumes a scene (LoadImageURLModule throws a NullReferenceException without one), so they are
                // not set up. This is what is known to work: start-up completes and the HTTP server answers. Other code that assumes a current scene (the console commands that
                // use the current or first scene, for one) has not been looked at: docs/admin-operations.md, "A process with no region".
                m_log.Warn("[LOADREGIONS]: The region source lists no region to start, so this process starts with none. Change the region definitions (with the admin API: enable one with PUT /v1/regions/{id}) and restart it to start a region.");
                m_halcyon.ExpectRegions(0);
                return;
            }

            EnsureSharedModules();
            if (!CheckRegionsForSanity(regionsToLoad))
            {
                m_log.Error("[LOADREGIONS]: Halting startup due to conflicts in region configurations");
                Environment.Exit(1);
            }

            m_halcyon.ExpectRegions(regionsToLoad.Length);

            List<IScene> loadedRegions = new List<IScene>();

            for (int i = 0; i < regionsToLoad.Length; i++)
            {
                IScene scene;
                m_log.Debug("[LOADREGIONS]: Creating Region: " + regionsToLoad[i].RegionName + " (ThreadID: " +
                            Thread.CurrentThread.ManagedThreadId.ToString() +
                            ")");
                m_halcyon.CreateRegion(regionsToLoad[i], true, out scene);
                if (scene != null)
                {
                    loadedRegions.Add(scene);
                    m_newRegionCreatedHandler = OnNewRegionCreated;
                    if (m_newRegionCreatedHandler != null)
                    {
                        m_newRegionCreatedHandler(scene);
                    }
                }
            }

            m_halcyon.ModuleLoader.PostInitialize();

            foreach (var region in loadedRegions)
            {
                region.InformNeighborsImUp().FireAndForget();
            }
        }

        #endregion

        /// <summary>Builds the loader the configuration names (<c>[Startup] region_info_source</c>), configured and ready to load.</summary>
        private IRegionLoader CreateLoader()
        {
            IRegionLoader regionLoader;
            string source = m_halcyon.ConfigSource.Source.Configs["Startup"].GetString("region_info_source", "filesystem");
            if (source == "filesystem")
            {
                m_log.Info("[LOADREGIONS]: Loading region configurations from filesystem");
                regionLoader = new RegionLoaderFileSystem();
            }
            else if (String.Equals(source, "adminapi", StringComparison.OrdinalIgnoreCase))
            {
                m_log.Info("[LOADREGIONS]: Loading region definitions from the admin API");
                regionLoader = new RegionLoaderAdminApi();
            }
            else
            {
                // Anything else has always meant the web server, whatever it was spelled as; "webserver" is the documented value.
                if (!String.Equals(source, "webserver", StringComparison.Ordinal))
                    m_log.WarnFormat("[LOADREGIONS]: [Startup] region_info_source is \"{0}\", which is not filesystem, webserver or adminapi: reading the region configuration from the web server, as an unknown value always did.", source);
                m_log.Info("[LOADREGIONSPLUGIN]: Loading region configurations from web");
                regionLoader = new RegionLoaderWebServer();
            }

            regionLoader.SetIniConfigSource(m_halcyon.ConfigSource.Source);
            return regionLoader;
        }

        /// <summary>What this process is configured to run: the regions to start, and the ids of definitions that exist for it but are disabled (only the admin API source knows those).</summary>
        public sealed record RegionDefinitions(RegionInfo[] Regions, IReadOnlyList<Guid> Disabled);

        /// <summary>
        /// Reads the region definitions this process is configured for again, through the same loader as at start-up (the region files, the web server or the admin API): what "bring a region online"
        /// starts from. <c>Regions</c> is null when the source could not be read (the loader has said why in the log).
        /// </summary>
        public RegionDefinitions LoadDefinitions()
        {
            IRegionLoader loader = CreateLoader();
            RegionInfo[] regions = loader.LoadRegions();
            IReadOnlyList<Guid> disabled = (loader as Halcyon.Framework.RegionLoader.AdminApi.RegionLoaderAdminApi)?.DisabledRegionIds ?? Array.Empty<Guid>();
            return new RegionDefinitions(regions, disabled);
        }

        private bool m_sharedModulesLoaded;

        /// <summary>
        /// Loads the legacy shared modules a region needs, once (a process that starts with no region has not: they assume a scene, <c>LoadImageURLModule.PostInitialize</c> throws without one).
        /// Returns true when it loaded them now.
        /// </summary>
        private bool EnsureSharedModules()
        {
            if (m_sharedModulesLoaded)
                return false;

            m_sharedModulesLoaded = true;
            m_halcyon.ModuleLoader.LoadDefaultSharedModule(new DynamicTextureModule());
            m_halcyon.ModuleLoader.LoadDefaultSharedModule(new InstantMessageModule());
            m_halcyon.ModuleLoader.LoadDefaultSharedModule(new LoadImageURLModule());
            m_halcyon.ModuleLoader.LoadDefaultSharedModule(new XMLRPCModule());
            m_halcyon.ModuleLoader.LoadDefaultSharedModule(new AssetTransactionModule());
            return true;
        }

        /// <summary>
        /// Creates one more region in the running process from its definition, as start-up does for each (ADR 0037 decision 5a): its modules, its registration with the grid, its client stack and its
        /// scripts; the neighbours are told it is up. A process that started with no region has no shared modules yet and sets them up first.
        /// </summary>
        public Halcyon.Region.Framework.Scenes.Scene BringOnline(RegionInfo region)
        {
            bool firstRegion = EnsureSharedModules();
            IScene scene;
            m_halcyon.CreateRegion(region, true, !firstRegion, out scene, exitOnRegistrationFailure: false);
            if (scene == null)
                return null;

            if (firstRegion)
                m_halcyon.ModuleLoader.PostInitialize();

            NewRegionCreated created = OnNewRegionCreated;
            if (created != null)
                created(scene);

            scene.InformNeighborsImUp().FireAndForget();
            return scene as Halcyon.Region.Framework.Scenes.Scene;
        }


        /// <summary>
        /// Check that region configuration information makes sense.
        /// </summary>
        /// <param name="regions"></param>
        /// <returns>True if we're sane, false if we're insane</returns>
        private bool CheckRegionsForSanity(RegionInfo[] regions)
        {
            if (regions.Length <= 1)
                return true;

            if (regions.Length > 1)
            {
                //for now we only support loading a single region in an instance.
                //this is because the physx.net library has some calls that are
                //not thread safe
                m_log.Error("[LOADREGIONS]: Loading more than one region per simulator is not supported");
                return false;
            }

            // Unreachable while the rejection above stands (every path that gets here has returned): the duplicate checks below are what a process with several regions will need
            // again, so they are kept, and they are not tested.
            for (int i = 0; i < regions.Length - 1; i++)
            {
                for (int j = i + 1; j < regions.Length; j++)
                {
                    if (regions[i].RegionID == regions[j].RegionID)
                    {
                        m_log.ErrorFormat(
                            "[LOADREGIONS]: Regions {0} and {1} have the same UUID {2}",
                            regions[i].RegionName, regions[j].RegionName, regions[i].RegionID);
                        return false;
                    }
                    else if (
                        regions[i].RegionLocX == regions[j].RegionLocX && regions[i].RegionLocY == regions[j].RegionLocY)
                    {
                        m_log.ErrorFormat(
                            "[LOADREGIONS]: Regions {0} and {1} have the same grid location ({2}, {3})",
                            regions[i].RegionName, regions[j].RegionName, regions[i].RegionLocX, regions[i].RegionLocY);
                        return false;
                    }
                    else if (regions[i].InternalEndPoint.Port == regions[j].InternalEndPoint.Port)
                    {
                        m_log.ErrorFormat(
                            "[LOADREGIONS]: Regions {0} and {1} have the same internal IP port {2}",
                            regions[i].RegionName, regions[j].RegionName, regions[i].InternalEndPoint.Port);
                        return false;
                    }
                }
            }

            return true;
        }
    }
}
