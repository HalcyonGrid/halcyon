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
using System.Linq;
using System.Reflection;
using log4net;
using Halcyon.Configuration;
using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using System.Collections.Generic;
using System.Timers;
using System.Text;
using System.IO;

namespace Halcyon.Region.CoreModules.Avatar.AvatarFactory
{
    public class AvatarFactoryModule : IAvatarFactory, IRegionModule
    {
        public delegate void DatabaseUpdatingCallback();

        private struct AppearanceUpdateRequest
        {
            public UUID UserId;
            public AvatarAppearance Appearance;
            public DateTime RequestTime;
            public Dictionary<UUID, UUID> BakedTextures;
            public Action CallBack;
        }

        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);
        private Scene m_scene = null;
        private const int APPEARANCE_UPDATE_INTERVAL = 1500;
        private Timer _appearanceUpdateTimer = new Timer(APPEARANCE_UPDATE_INTERVAL);
        private Dictionary<UUID, AppearanceUpdateRequest> _pendingUpdates = new Dictionary<UUID, AppearanceUpdateRequest>();
        private bool _cacheBakedTexturesEnabled = true;

        public bool TryGetAvatarAppearance(UUID avatarId, out AvatarAppearance appearance)
        {
            CachedUserInfo profile = m_scene.CommsManager.UserService.GetUserDetails(avatarId);
            //if ((profile != null) && (profile.RootFolder != null))
            if (profile != null)
            {
                appearance = m_scene.CommsManager.AvatarService.GetUserAppearance(avatarId);
                if (appearance != null)
                {
                    //SetAppearanceAssets(profile, ref appearance);
                    //m_log.DebugFormat("[APPEARANCE]: Found : {0}", appearance.ToString());
                    return true;
                }
            }

            appearance = CreateDefault(avatarId);
            m_log.ErrorFormat("[APPEARANCE]: Appearance not found for {0}, creating default", avatarId);
            return false;
        }

        private AvatarAppearance CreateDefault(UUID avatarId)
        {
            return (new AvatarAppearance(avatarId));
        }

        public void Initialize(Scene scene, IConfigSource source)
        {
            scene.RegisterModuleInterface<IAvatarFactory>(this);
            scene.EventManager.OnNewClient += NewClient;
            scene.EventManager.OnRemovePresence += RemoveClient;

            if (m_scene == null)
                m_scene = scene;

            IConfig config = m_scene.Config.Configs["AvatarFactory"];
            if (config != null)
            {
                _cacheBakedTexturesEnabled = config.GetBoolean("EnableCachedBakedTextures", _cacheBakedTexturesEnabled);
            }

            _appearanceUpdateTimer.AutoReset = true;
            _appearanceUpdateTimer.Elapsed += OnAppearanceUpdateTimer;
            _appearanceUpdateTimer.Start();
        }

        public void PostInitialize()
        {
        }

        public void Close()
        {
        }

        public string Name
        {
            get { return "Default Avatar Factory"; }
        }

        public bool IsSharedModule
        {
            get { return false; }
        }

        public void NewClient(IClientAPI client)
        {
            client.OnAvatarNowWearing += AvatarIsWearing;
            if (_cacheBakedTexturesEnabled)
                client.OnAgentCachedTextureRequest += AgentCachedTextureRequest;
        }

        public void RemoveClient(UUID id)
        {
            //presence.ControllingClient.OnAvatarNowWearing -= AvatarIsWearing;
            //presence.ControllingClient.OnAgentCachedTextureRequest -= AgentCachedTextureRequest;
        }

        void AgentCachedTextureRequest(IClientAPI client, List<CachedAgentArgs> args)
        {
            ScenePresence sp = m_scene.GetScenePresence(client.AgentId);
            if (sp == null)
                return;

            // The viewer names each baked slot by its texture entry: 8 to 11, 19 and 20 and, with Bakes on Mesh, 40 to 44. The answer has one
            // block for every slot asked about (the viewer counts the answers and waits for each), and a slot that is not a baked one, or
            // that the cache does not hold, gets the null id, which makes the viewer bake and upload it.
            List<CachedAgentArgs> asked = args.Where(a => AvatarAppearance.IsBakeIndex(a.TextureIndex)).ToList();
            List<CachedAgentArgs> found = asked.Count == 0 ? null : m_scene.CommsManager.AvatarService.GetCachedBakedTextures(asked);

            List<CachedAgentArgs> cachedTextures = new List<CachedAgentArgs>();
            foreach (CachedAgentArgs arg in args)
            {
                CachedAgentArgs hit = found == null ? null : found.Find((a) => a.TextureIndex == arg.TextureIndex);
                cachedTextures.Add(new CachedAgentArgs() { ID = hit != null ? hit.ID : UUID.Zero, TextureIndex = arg.TextureIndex });
            }

            // The viewer asks for a bake the cache named over UDP at once, before the AgentSetAppearance that holds it reaches the region (docs/legacy-viewer-paths.md item 1).
            foreach (CachedAgentArgs cached in cachedTextures)
                m_scene.BakeUploads.RecordCacheHit(client.AgentId, cached.ID);

            client.SendAgentCachedTexture(cachedTextures);
        }

        private void SetAppearanceAssets(CachedUserInfo profile, ref List<AvatarWearable> wearables, IClientAPI clientView)
        {
            foreach (AvatarWearable wearable in wearables)
            {
                // Skip it if its empty
                if (wearable.ItemID == UUID.Zero)
                    continue;

                // Ignore ruth's assets
                if (((wearable.WearableType == AvatarWearable.BODY) && (wearable.ItemID == AvatarWearable.DEFAULT_BODY_ITEM)) ||
                    ((wearable.WearableType == AvatarWearable.SKIN) && (wearable.ItemID == AvatarWearable.DEFAULT_SKIN_ITEM)) ||
                    ((wearable.WearableType == AvatarWearable.HAIR) && (wearable.ItemID == AvatarWearable.DEFAULT_HAIR_ITEM)) ||
                    ((wearable.WearableType == AvatarWearable.EYES) && (wearable.ItemID == AvatarWearable.DEFAULT_EYES_ITEM)) ||
                    ((wearable.WearableType == AvatarWearable.SHIRT) && (wearable.ItemID == AvatarWearable.DEFAULT_SHIRT_ITEM)) ||
                    ((wearable.WearableType == AvatarWearable.PANTS) && (wearable.ItemID == AvatarWearable.DEFAULT_PANTS_ITEM)))
                {
                    continue;
                }

                // Otherwise look up the asset and store the translated value
                // XXX dont look up stuff we already know about.. save a trip to the asset server

                InventoryItemBase baseItem = profile.FindItem(wearable.ItemID);
                baseItem = profile.ResolveLink(baseItem);
                

                if (baseItem != null)
                {
                    wearable.AssetID = baseItem.AssetID;
                }
                else
                {
                    m_log.ErrorFormat("[APPEARANCE]: Can't find inventory item {0}", wearable.ItemID);
                }
            }
        }

        /// <summary>
        /// Update what the avatar is wearing using an item from their inventory.
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        public void AvatarIsWearing(Object sender, AvatarWearingArgs e)
        {
            IClientAPI clientView = (IClientAPI)sender;
            ScenePresence avatar = m_scene.GetScenePresence(clientView.AgentId);
            
            if (avatar == null) 
            {
                m_log.Error("[APPEARANCE]: Avatar is child agent, ignoring AvatarIsWearing event");
                return;
            }

            CachedUserInfo profile = m_scene.CommsManager.UserService.GetUserDetails(clientView.AgentId);
            if (profile != null)
            {
                AvatarAppearance appearance = avatar.Appearance;

                // we need to clean out the existing textures
                appearance.Texture = AvatarAppearance.GetDefaultTexture();

                List<AvatarWearable> wearables = new List<AvatarWearable>();
                foreach (AvatarWearingArgs.Wearable wear in e.NowWearing)
                    wearables.Add(new AvatarWearable(wear.Type, wear.ItemID, UUID.Zero));
                // Wearables are a stack. The entries we have represent the current "top" stack state.  Apply them

                SetAppearanceAssets(profile, ref wearables, clientView);
                avatar.Appearance.SetWearables(wearables);
                this.UpdateDatabase(clientView.AgentId, avatar.Appearance, null, null);
            }
            else
            {
                m_log.WarnFormat("[APPEARANCE]: Cannot set wearables for {0}, no user profile found", clientView.Name);
            }
        }

        public void UpdateDatabase(UUID user, AvatarAppearance appearance, Action callBack, Dictionary<UUID, UUID> bakedTextures)
        {
            lock (_pendingUpdates)
            {
                // m_log.InfoFormat("[LLCV]: Avatar database update ({0}) queued for user {1}", appearance.Serial, user);
                if (_pendingUpdates.ContainsKey(user))
                {
                    _pendingUpdates.Remove(user);
                }

                AppearanceUpdateRequest appearanceUpdate =
                    new AppearanceUpdateRequest
                    {
                        UserId = user,
                        Appearance = appearance,
                        RequestTime = DateTime.Now,
                        BakedTextures = bakedTextures,
                        CallBack = callBack
                    };

                _pendingUpdates.Add(user, appearanceUpdate);

                if (!_appearanceUpdateTimer.Enabled)
                {
                    _appearanceUpdateTimer.Enabled = true;
                }
            }
        }

        private void OnAppearanceUpdateTimer(object source, ElapsedEventArgs e)
        {
            List<AppearanceUpdateRequest> readyRequests = new List<AppearanceUpdateRequest>();
            lock (_pendingUpdates)
            {
                foreach (AppearanceUpdateRequest req in _pendingUpdates.Values)
                {
                    if (DateTime.Now - req.RequestTime >= TimeSpan.FromSeconds(3.0))
                    {
                        readyRequests.Add(req);
                    }
                }

                foreach (AppearanceUpdateRequest req in readyRequests)
                {
                    _pendingUpdates.Remove(req.UserId);
                }

                if (_pendingUpdates.Count == 0)
                {
                    _appearanceUpdateTimer.Enabled = false;
                }
            }

            foreach (AppearanceUpdateRequest upd in readyRequests)
            {
                bool appearanceValid = true;

                // Sanity checking the update
                List<AvatarWearable> wearables = upd.Appearance.GetWearables();
                foreach (AvatarWearable wearable in wearables)
                {
                    if (AvatarWearable.IsRequiredWearable(wearable.WearableType) && (wearable.ItemID == UUID.Zero))
                    {
                        m_log.ErrorFormat(
                            "[APPEARANCE]: Refusing to commit avatar appearance for user {0} because required wearable is zero'd", 
                            upd.UserId.ToString());
                        appearanceValid = false;
                        break;
                    }
                }

                //Don't allow saving of appearances to the avatarappearance table for bots
                if (upd.Appearance.IsBotAppearance)
                    appearanceValid = false;

                if (appearanceValid == true)
                {
                    if (upd.CallBack != null) 
                        upd.CallBack();
                    m_log.InfoFormat("[LLCV]: Avatar database update ({0}) committing for user {1}", upd.Appearance.Serial, upd.UserId);
                    m_scene.CommsManager.AvatarService.UpdateUserAppearance(upd.UserId, upd.Appearance);
                    if (upd.BakedTextures != null && upd.BakedTextures.Count > 0)
                        m_scene.CommsManager.AvatarService.SetCachedBakedTextures(upd.BakedTextures);
                }
            }
        }
    }
}
