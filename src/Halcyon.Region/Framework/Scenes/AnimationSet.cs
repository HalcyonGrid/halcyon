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
using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    [Serializable]
    public class AnimationSet
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public static AvatarAnimations Animations = new AvatarAnimations();

        private Halcyon.Framework.Animation m_defaultAnimation = new Halcyon.Framework.Animation();
        private List<Halcyon.Framework.Animation> m_animations = new List<Halcyon.Framework.Animation>();
        private UUID m_stateAnimID;
        private string m_stateName;
        private Halcyon.Framework.Animation m_overlay;

        public Halcyon.Framework.Animation DefaultAnimation 
        {
            get { return m_defaultAnimation; } 
        }
        /// <summary>
        /// The built-in animation of the avatar's state: <see cref="DefaultAnimation"/> unless a script has overridden the state (animation overrides, 10.1), when that one is the script's. What the region reads of the
        /// avatar's state (llGetAnimation, whether it sits on the ground) reads this and never the animation the viewers are told.
        /// </summary>
        /// <summary>
        /// Second Life's name of the state the avatar is in, what llGetAnimation answers: the name set with <see cref="SetStateName"/> (Taking Off, whose built-in animation is Hovering Up's, so the animation alone does
        /// not tell them apart), otherwise the state of the built-in animation of <see cref="StateAnimationID"/>; empty for an animation that is no state's.
        /// </summary>
        public string StateName
        {
            get
            {
                string named = m_stateName;
                if (named != null)
                    return named;
                return Animations.AnimStateNames.TryGetValue(m_stateAnimID, out string name) ? name : string.Empty;
            }
        }

        /// <summary>
        /// Names the state when the state's built-in animation is another state's too (null: the animation tells it). The name belongs to the state animation as it is when this is called: every change of it
        /// (<see cref="SetDefaultAnimation"/>, <see cref="SetStateAnimation"/>, which <see cref="Remove"/> and <see cref="Clear"/> reach through the reset to Standing) forgets the name, so name the state after setting its animation.
        /// </summary>
        public void SetStateName(string state)
        {
            m_stateName = state;
        }

        public UUID StateAnimationID
        {
            get { return m_stateAnimID; }
        }

        /// <summary>The animation played in addition to the state's own, or null: a script's override of Sitting on Ground, which Second Life plays beside the default and not in place of it.</summary>
        public UUID OverlayAnimationID
        {
            get { Halcyon.Framework.Animation overlay = m_overlay; return overlay == null ? UUID.Zero : overlay.AnimID; }
        }

        public AnimationSet()
        {
            ResetDefaultAnimation();
        }

        public bool HasAnimation(UUID animID)
        {
            if (m_defaultAnimation.AnimID == animID)
                return true;

            Halcyon.Framework.Animation overlay = m_overlay;
            if (overlay != null && overlay.AnimID == animID)
                return true;

            for (int i = 0; i < m_animations.Count; ++i)
            {
                if (m_animations[i].AnimID == animID)
                    return true;
            }

            return false;
        }

        public bool Add(UUID animID, int sequenceNum, UUID objectID)
        {
            lock (m_animations)
            {
                if (!HasAnimation(animID))
                {
                    m_animations.Add(new Halcyon.Framework.Animation(animID, sequenceNum, objectID));
                    return true;
                }
            }
            return false;
        }

        public bool Remove(UUID animID)
        {
            lock (m_animations)
            {
                if (m_defaultAnimation.AnimID == animID)
                {
                    ResetDefaultAnimation();
                    return true;
                }
                else if (m_overlay != null && m_overlay.AnimID == animID)
                {
                    m_overlay = null;
                    return true;
                }
                else if (HasAnimation(animID))
                {
                    for (int i = 0; i < m_animations.Count; i++)
                    {
                        if (m_animations[i].AnimID == animID)
                        {
                            m_animations.RemoveAt(i);
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        /// <summary>Stops the animations that one of <paramref name="objectIds"/> started (not the state's own animation, which the overrides rule); true when any was stopped.</summary>
        public bool RemoveStartedBy(ICollection<UUID> objectIds)
        {
            lock (m_animations)
                return m_animations.RemoveAll(a => objectIds.Contains(a.ObjectID)) > 0;
        }

        public void Clear(bool isSitting)
        {
            if (!isSitting)
                ResetDefaultAnimation();
            m_animations.Clear();
            m_overlay = null;
        }

        /// <summary>
        /// The default animation is reserved for "main" animations
        /// that are mutually exclusive, e.g. flying and sitting.
        /// </summary>
        public bool SetDefaultAnimation(UUID animID, int sequenceNum, UUID objectID)
        {
            bool rc = false;
            lock (m_defaultAnimation)
            {
                m_stateAnimID = animID;
                m_stateName = null;   // a name was given to the state animation before this
                if (m_defaultAnimation.AnimID != animID)
                {
                    m_defaultAnimation = new Halcyon.Framework.Animation(animID, sequenceNum, objectID);
                    rc = true;
                }
            }
//            if (!rc) m_log.ErrorFormat("SetDefaultAnimation: Animation '{0}' already set.", animID.ToString());
            return rc;
        }

        /// <summary>
        /// Sets the main animation to <paramref name="animID"/> as the state whose built-in animation is <paramref name="stateAnimID"/> plays it: the same call as <see cref="SetDefaultAnimation"/> where nothing is
        /// overridden (the two are one animation), and a script's override of the state where they differ. <paramref name="objectID"/> is the object that set the override, the viewers are sent it with the animation.
        /// </summary>
        public bool SetStateAnimation(UUID stateAnimID, UUID animID, int sequenceNum, UUID objectID)
        {
            bool rc;
            lock (m_defaultAnimation)
            {
                rc = SetDefaultAnimation(animID, sequenceNum, objectID);
                m_stateAnimID = stateAnimID;   // (the name was forgotten above: the caller names the state after)
                if (!rc && m_defaultAnimation.ObjectID != objectID)
                {
                    m_defaultAnimation = new Halcyon.Framework.Animation(animID, sequenceNum, objectID);
                    rc = true;
                }
            }
            return rc;
        }

        /// <summary>Plays <paramref name="animID"/> beside the main animation (null is none, <see cref="UUID.Zero"/>); true when that changed what is played.</summary>
        public bool SetOverlay(UUID animID, int sequenceNum, UUID objectID)
        {
            lock (m_animations)
            {
                Halcyon.Framework.Animation before = m_overlay;
                if (animID == UUID.Zero)
                {
                    m_overlay = null;
                    return before != null;
                }

                if (before != null && before.AnimID == animID && before.ObjectID == objectID)
                    return false;
                m_overlay = new Halcyon.Framework.Animation(animID, sequenceNum, objectID);
                return true;
            }
        }

        protected bool ResetDefaultAnimation()
        {
            return TrySetDefaultAnimation("STAND", 1, UUID.Zero);
        }

        /// <summary>
        /// Set the animation as the default animation if it's known
        /// </summary>
        public bool TrySetDefaultAnimation(string anim, int sequenceNum, UUID objectID)
        {
            if (Animations.AnimsUUID.ContainsKey(anim))
            {
                return SetDefaultAnimation(Animations.AnimsUUID[anim], sequenceNum, objectID);
            }
            m_log.ErrorFormat("TrySetDefaultAnimation: Animation '{0}' not found.", anim);
            return false;
        }

        public void GetArrays(out UUID[] animIDs, out int[] sequenceNums, out UUID[] objectIDs)
        {
            lock (m_animations)
            {
                int extra = m_overlay == null ? 0 : 1;
                animIDs = new UUID[m_animations.Count + 1 + extra];
                sequenceNums = new int[m_animations.Count + 1 + extra];
                objectIDs = new UUID[m_animations.Count + 1 + extra];

                animIDs[0] = m_defaultAnimation.AnimID;
                sequenceNums[0] = m_defaultAnimation.SequenceNum;
                objectIDs[0] = m_defaultAnimation.ObjectID;

                for (int i = 0; i < m_animations.Count; ++i)
                {
                    animIDs[i + 1] = m_animations[i].AnimID;
                    sequenceNums[i + 1] = m_animations[i].SequenceNum;
                    objectIDs[i + 1] = m_animations[i].ObjectID;
                }

                if (m_overlay != null)
                {
                    animIDs[m_animations.Count + 1] = m_overlay.AnimID;
                    sequenceNums[m_animations.Count + 1] = m_overlay.SequenceNum;
                    objectIDs[m_animations.Count + 1] = m_overlay.ObjectID;
                }
            }
        }

        public Halcyon.Framework.Animation[] ToArray()
        {
            Halcyon.Framework.Animation[] theArray = new Halcyon.Framework.Animation[m_animations.Count+1];

            if (m_animations == null)
                return theArray;    // let's try to keep known s%^t from happening

            uint i = 0;
            try
            {
                foreach (Halcyon.Framework.Animation anim in m_animations)
                    theArray[i++] = anim;
                theArray[i++] = m_defaultAnimation;
            }
            catch 
            {
                /* S%^t happens. Ignore. */ 
            }
            return theArray;
        }

        public void FromArray(Halcyon.Framework.Animation[] theArray)
        {
            m_animations.Clear();

            if (theArray == null)
                return; // no work to do, leave m_animations as is

            uint i = 0;
            foreach (Halcyon.Framework.Animation anim in theArray)
            {
                if (++i == theArray.Length)
                {
                    m_defaultAnimation = anim;
                    m_stateAnimID = anim.AnimID;   // what the sender played: the next movement animation of this region sets both again
                    m_stateName = null;
                }
                else
                    m_animations.Add(anim);
            }
        }
    }
}
