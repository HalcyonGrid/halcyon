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

using System.Reflection;
using log4net;
using Halcyon.Configuration;
using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Data;
using System.Collections.Generic;

namespace Halcyon.Region.CoreModules.Avatar.Gestures
{
    public class GesturesModule : IRegionModule
    { 
        //private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);
        
        protected Scene m_scene;
        
        public void Initialize(Scene scene, IConfigSource source)
        {
            m_scene = scene;
            
            m_scene.EventManager.OnNewClient += OnNewClient;
        }
        
        public void PostInitialize() {}
        public void Close() {}
        public string Name { get { return "Gestures Module"; } }
        public bool IsSharedModule { get { return false; } }
        
        private void OnNewClient(IClientAPI client)
        {
            client.OnActivateGestures += ActivateGestures;
            client.OnDeactivateGestures += DeactivateGesture;
        }
        
        public virtual void ActivateGestures(IClientAPI client, List<UUID> gestureIds)
        {
            InventoryProviders selector = ProviderRegistry.Instance.Get<InventoryProviders>();
            ICheckedInventoryStorage provider = selector.GetCheckedProvider();

            // The storage stops at the first gesture it cannot write; the ones already written stand, and the viewer is told.
            InventoryWriteGuard.Run(client, "Activating " + gestureIds.Count + " gestures", () => provider.ActivateGestures(client.AgentId, gestureIds));
        }

        public virtual void DeactivateGesture(IClientAPI client, List<UUID> gestureIds)
        {
            InventoryProviders selector = ProviderRegistry.Instance.Get<InventoryProviders>();
            ICheckedInventoryStorage provider = selector.GetCheckedProvider();

            InventoryWriteGuard.Run(client, "Deactivating " + gestureIds.Count + " gestures", () => provider.DeactivateGestures(client.AgentId, gestureIds));
        }        
    }
}
