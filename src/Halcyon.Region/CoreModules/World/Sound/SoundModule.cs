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
using Halcyon.Configuration;
using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.Region.CoreModules.World.Sound
{        
    public class SoundModule : IRegionModule, ISoundModule
    {        
        //private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);
        
        protected Scene m_scene;
        
        public void Initialize(Scene scene, IConfigSource source)
        {
            m_scene = scene;
            
            m_scene.EventManager.OnNewClient += OnNewClient;
            
            m_scene.RegisterModuleInterface<ISoundModule>(this);
        }
        
        public void PostInitialize() {}
        public void Close() {}
        public string Name { get { return "Sound Module"; } }
        public bool IsSharedModule { get { return false; } }
        
        private void OnNewClient(IClientAPI client)
        {
            client.OnSoundTrigger += TriggerSound;
        }
        
        public virtual void PlayAttachedSound(
            UUID soundID, UUID ownerID, UUID objectID, float gain, Vector3 position, byte flags)
        {
            SceneObjectPart part = m_scene.GetSceneObjectPart(objectID);
            if (part == null)
                return;

            SceneObjectGroup grp = part.ParentGroup;

            foreach (ScenePresence avatar in m_scene.GetScenePresences())
            {
                if (grp.IsAttachedHUD)
                {
                    // Only the owner can hear attached HUDs
                    if (avatar.UUID != grp.OwnerID)
                        continue; 
                }

                // Do not scale gain by distance. Scaling is viewer side, based on camera-position, etc.
                avatar.ControllingClient.SendPlayAttachedSound(soundID, objectID, ownerID, gain, flags);
            }                
        }
        
        public virtual void TriggerSound(
            UUID soundId, UUID ownerID, UUID objectID, UUID parentID, float gain, Vector3 position, UInt64 handle)
        {
            foreach (ScenePresence avatar in m_scene.GetScenePresences())
            {
                avatar.ControllingClient.SendTriggeredSound(
                    soundId, ownerID, objectID, parentID, handle, position, gain);
            }            
        }  

        private static bool IsFinite(Vector3 v)
        {
            return float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
        }

        public virtual void TriggerSoundLimited(
            UUID soundId, UUID ownerID, UUID objectID, UUID parentID, float gain, Vector3 position, UInt64 handle, Vector3 cornerA, Vector3 cornerB)
        {
            // a corner that is not a number (NaN, an infinity) makes no box: every comparison with NaN is false, so the test below would have let everyone in
            if (!IsFinite(cornerA) || !IsFinite(cornerB))
                return;

            // forgiving input: the two corners are the box's in either order
            Vector3 low = new Vector3(Math.Min(cornerA.X, cornerB.X), Math.Min(cornerA.Y, cornerB.Y), Math.Min(cornerA.Z, cornerB.Z));
            Vector3 high = new Vector3(Math.Max(cornerA.X, cornerB.X), Math.Max(cornerA.Y, cornerB.Y), Math.Max(cornerA.Z, cornerB.Z));

            foreach (ScenePresence avatar in m_scene.GetScenePresences())
            {
                if (avatar.IsChildAgent)
                    continue;   // a child agent is the neighbour's avatar: it has no position in this region

                Vector3 at = avatar.AbsolutePosition;
                if (!(at.X >= low.X && at.X <= high.X && at.Y >= low.Y && at.Y <= high.Y && at.Z >= low.Z && at.Z <= high.Z))
                    continue;   // written so that a position that is not a number is outside

                avatar.ControllingClient.SendTriggeredSound(
                    soundId, ownerID, objectID, parentID, handle, position, gain);
            }
        }
    }
}
