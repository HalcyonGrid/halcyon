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
            // a viewer's own sound trigger (a gesture, a sound played from inventory, the snapshot sound): the speaker is the agent that sent it, whatever ids the packet carries
            client.OnSoundTrigger += (soundId, ownerID, objectID, parentID, gain, position, handle) =>
                TriggerSoundFromViewer(client, soundId, parentID, gain, position, handle);
        }

        /// <summary>
        /// A sound trigger from a viewer (ADR 0049 point 7). The viewer writes null owner and object ids ("client untrusted, ids set on sim"), so the region sets both to the sending agent: that is what the viewer expects of a
        /// gesture sound (it recognises one by the object id equal to the owner id), and it makes the viewer's mute by owner and its gesture-sound switch work. The speaker is the sending agent, never an id in the packet:
        /// the sound is heard only by the listeners who may see the sender and whose parcel and whose sender's parcel allow its sounds.
        /// </summary>
        public virtual void TriggerSoundFromViewer(
            IClientAPI sender, UUID soundId, UUID parentID, float gain, Vector3 position, UInt64 handle)
        {
            AvatarSound rule = ParcelPrivacy.SoundOf(m_scene, m_scene.GetScenePresence(sender.AgentId));
            if (rule == null)
                return;   // not an avatar of this region: nobody speaks

            SendTriggeredTo(rule, soundId, sender.AgentId, sender.AgentId, parentID, gain, position, handle);
        }

        public virtual void PlayAttachedSound(
            UUID soundID, UUID ownerID, UUID objectID, float gain, Vector3 position, byte flags)
        {
            SceneObjectPart part = m_scene.GetSceneObjectPart(objectID);
            if (part == null)
                return;

            SceneObjectGroup grp = part.ParentGroup;

            // a prim of an attachment speaks for its wearer (ADR 0049 point 7); a prim that is not worn is an object and is heard as before
            AvatarSound rule = ParcelPrivacy.SoundOfPart(m_scene, part, out bool avatarSound);
            if (avatarSound && rule == null)
                return;   // the wearer is not in the region

            bool loop = (flags & (byte)SoundFlags.Loop) != 0;

            foreach (ScenePresence avatar in m_scene.GetScenePresences())
            {
                if (grp.IsAttachedHUD)
                {
                    // Only the owner can hear attached HUDs
                    if (avatar.UUID != grp.OwnerID)
                        continue; 
                }

                if (rule != null)
                {
                    bool hears = rule.MayHear(avatar);
                    if (loop)
                        avatar.NoteSoundWithheld(rule.Speaker.UUID, !hears);   // the viewer that was not sent a loop is sent it when it may hear it: the scene finds the difference
                    if (!hears)
                        continue;
                }

                // Do not scale gain by distance. Scaling is viewer side, based on camera-position, etc.
                avatar.ControllingClient.SendPlayAttachedSound(soundID, objectID, ownerID, gain, flags);
            }                
        }
        
        public virtual void TriggerSound(
            UUID soundId, UUID ownerID, UUID objectID, UUID parentID, float gain, Vector3 position, UInt64 handle)
        {
            // the sound of a prim of an attachment is its wearer's (ADR 0049 point 7); an object that is not worn, and a sound with no object, is heard by everyone as before
            AvatarSound rule = ParcelPrivacy.SoundOfPart(m_scene, m_scene.GetSceneObjectPart(objectID), out bool avatarSound);
            if (avatarSound && rule == null)
                return;   // the wearer is not in the region

            SendTriggeredTo(rule, soundId, ownerID, objectID, parentID, gain, position, handle);
        }

        /// <summary>One triggered sound to every listener: with a rule, to those who hear its speaker (<see cref="AvatarSound.MayHear"/>); without one (an object's sound), to all.</summary>
        private void SendTriggeredTo(
            AvatarSound rule, UUID soundId, UUID ownerID, UUID objectID, UUID parentID, float gain, Vector3 position, UInt64 handle)
        {
            foreach (ScenePresence avatar in m_scene.GetScenePresences())
            {
                if (rule != null && !rule.MayHear(avatar))
                    continue;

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

            AvatarSound rule = ParcelPrivacy.SoundOfPart(m_scene, m_scene.GetSceneObjectPart(objectID), out bool avatarSound);
            if (avatarSound && rule == null)
                return;   // the wearer is not in the region

            foreach (ScenePresence avatar in m_scene.GetScenePresences())
            {
                if (avatar.IsChildAgent)
                    continue;   // a child agent is the neighbour's avatar: it has no position in this region

                Vector3 at = avatar.AbsolutePosition;
                if (!(at.X >= low.X && at.X <= high.X && at.Y >= low.Y && at.Y <= high.Y && at.Z >= low.Z && at.Z <= high.Z))
                    continue;   // written so that a position that is not a number is outside

                if (rule != null && !rule.MayHear(avatar))
                    continue;

                avatar.ControllingClient.SendTriggeredSound(
                    soundId, ownerID, objectID, parentID, handle, position, gain);
            }
        }
    }
}
