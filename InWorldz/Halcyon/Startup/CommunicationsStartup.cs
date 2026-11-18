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
using log4net;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Communications.Osp;
using Halcyon.Framework.Servers;
using Halcyon.Framework.Servers.HttpServer;
//using Halcyon.Region.Communications.Hypergrid;
using Halcyon.Region.Communications.OGS1;

namespace Halcyon.ApplicationPlugins.CreateCommsManager
{
    public class CommunicationsStartup : IStartupStep
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        #region IStartupStep Members

        protected HalcyonBase m_halcyon;

        protected BaseHttpServer m_httpServer;

        protected CommunicationsManager m_commsManager;
        protected IHyperlink HGServices = null;

        protected IRegionCreator m_regionCreator;

        public void Initialize(HalcyonBase halcyon)
        {
            m_halcyon = halcyon;
            m_httpServer = halcyon.HttpServer;

            InitializeCommsManager(halcyon);
            if (m_commsManager != null)
            {
                m_halcyon.ApplicationRegistry.RegisterInterface<IUserService>(m_commsManager.UserService);
            }


        }

        public void PostInitialize()
        {
            if (m_halcyon.ApplicationRegistry.TryGet<IRegionCreator>(out m_regionCreator))
            {
                m_regionCreator.OnNewRegionCreated += RegionCreated;
            }
        }

        #endregion

        private void RegionCreated(IScene scene)
        {
            if (m_commsManager != null)
            {
                scene.RegisterModuleInterface<IUserService>(m_commsManager.UserService);
            }
        }

        protected void InitializeCommsManager(HalcyonBase halcyon)
        {
            LibraryRootFolder libraryRootFolder = new LibraryRootFolder(m_halcyon.ConfigurationSettings.LibrariesXMLFile, m_halcyon.ConfigurationSettings.LibraryName);

            InitializeGridServices(libraryRootFolder);

            halcyon.CommunicationsManager = m_commsManager;
        }

        protected virtual void InitializeGridServices(LibraryRootFolder libraryRootFolder)
        {
            m_commsManager
                = new CommunicationsOGS1(m_halcyon.NetServersInfo, m_httpServer, m_halcyon.AssetCache, libraryRootFolder,
                    m_halcyon.ConfigurationSettings);

            m_httpServer.AddStreamHandler(new HalcyonSimulator.SimStatusHandler());
        }
    }
}
