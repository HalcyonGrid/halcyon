// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Text;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared;
using Halcyon.Scripting.Shared.ScriptBase;
using LibreMetaverse;
using LSL_List = Halcyon.Phlox.Types.LSLList;
using LSL_Rotation = LibreMetaverse.Quaternion;
using LSL_Vector = LibreMetaverse.Vector3;

namespace Halcyon.Scripting
{
    /// <summary>
    /// The agent functions of handoff brief 105 batch S1-2 (docs/lsl-coverage.md): <c>llRequestUserKey</c>, <c>llIsFriend</c>, <c>llSetAgentRot</c> and <c>llMapBeacon</c>. Three of them are
    /// listed for the security review in the batch's report: a script loop must not become a flood to the user server (<see cref="ScriptRegionLimits"/>), a script may turn only the avatar that
    /// granted <c>PERMISSION_TRIGGER_ANIMATION</c>, and a map beacon shows a viewer something it did not ask for (to the owner, or in a touch event to the toucher: nobody else).
    /// </summary>
    public partial class LSLSystemAPI
    {
        /// <summary>Where a user key is looked up when the avatar is not in the region: the user server, and a test's own.</summary>
        internal Func<string, string, UUID> UserKeyLookup;

        /// <summary>
        /// Looks an avatar up by name and answers a handle at once, the avatar's key in a <c>dataserver</c> event after it; NULL_KEY when nobody has that name (and no event). A long system call, as the
        /// user server may be asked. Throttled per owner and region (<see cref="ScriptRegionLimits.UserKeyBurst"/> then <see cref="ScriptRegionLimits.UserKeyPerSecond"/> a second, the wiki's observed
        /// figures); a request beyond it is refused with one message on the debug channel and NULL_KEY. Only an account's current name resolves (Halcyon keeps no name history).
        /// </summary>
        public void llRequestUserKey(string username)
        {
            UUID found = UUID.Zero;
            try
            {
                string name = username == null ? string.Empty : username.Trim();
                if (name.Length > 0)
                {
                    if (!ScriptRegionLimits.For(World).TryTakeUserKeyRequest(m_host.OwnerID))
                        ScriptShoutError("llRequestUserKey: too many requests too quickly; the average rate must fall before more are made");
                    else
                        found = ResolveUserKey(name);
                }
            }
            catch (Exception)
            {
                found = UUID.Zero;   // a user server that fails is "nobody" to the script, and never stops it
            }

            if (found == UUID.Zero)
            {
                m_ScriptEngine.SysReturn(m_itemID, UUID.Zero.ToString(), 0);
                return;
            }

            string handle = UUID.Random().ToString();
            m_ScriptEngine.SysReturn(m_itemID, handle, 0);
            m_ScriptEngine.PostObjectEvent(m_localID, new EventParams("dataserver", new object[] { handle, found.ToString() }, new DetectParams[0]));
        }

        private UUID ResolveUserKey(string name)
        {
            UUID inRegion = new UUID(llName2Key(name));   // an avatar in the region, by every form of its name, with no query
            if (inRegion != UUID.Zero)
                return inRegion;

            string normalized;
            try
            {
                normalized = name.Normalize(NormalizationForm.FormC);
            }
            catch (ArgumentException)
            {
                return UUID.Zero;   // a lone surrogate is no one's name
            }

            // "First Last", "first.last" or "First" (whose last name is Resident). Account names are one word each.
            string first, last;
            int space = normalized.IndexOf(' ');
            if (space > 0)
            {
                first = normalized.Substring(0, space);
                last = normalized.Substring(space + 1).Trim();
            }
            else
            {
                int dot = normalized.IndexOf('.');
                if (dot > 0)
                {
                    first = normalized.Substring(0, dot);
                    last = normalized.Substring(dot + 1);
                }
                else
                {
                    first = normalized;
                    last = string.Empty;
                }
            }
            if (last.Length == 0)
                last = "Resident";

            Func<string, string, UUID> lookup = UserKeyLookup ?? ((f, l) => World.CommsManager.UserService.Name2Key(f, l));
            return lookup(first, last);
        }

        /// <summary>
        /// True when the avatar and the owner of the prim are friends. A group-owned prim answers as <c>llSameGroup</c> does; the owner is not their own friend; an avatar that is no one is false.
        /// The friends list comes from a per-region cache (<see cref="ScriptFriendsCache"/>): never one query to the user server per call. The wiki says false when "neither the owner, nor the
        /// target agent are in the region": read as both absent, so one present is enough (listed for the check request).
        /// </summary>
        public int llIsFriend(string agent)
        {
            if (!UUID.TryParse(agent, out UUID agentId) || agentId == UUID.Zero)
                return 0;

            UUID owner = m_host.OwnerID;
            if (m_host.GroupID != UUID.Zero && owner == m_host.GroupID)
                return llSameGroup(agent);
            if (agentId == owner)
                return 0;

            ScenePresence ownerPresence = World.GetScenePresence(owner);
            ScenePresence agentPresence = World.GetScenePresence(agentId);
            bool ownerHere = ownerPresence != null && !ownerPresence.IsChildAgent;
            bool agentHere = agentPresence != null && !agentPresence.IsChildAgent;
            if (!ownerHere && !agentHere)
                return 0;

            return ScriptRegionLimits.For(World).Friends.IsFriend(owner, agentId) ? 1 : 0;
        }

        /// <summary>
        /// Turns the avatar that granted <c>PERMISSION_TRIGGER_ANIMATION</c> to face the yaw of <paramref name="rot"/> (the other angles are dropped; the identity faces east). A seated avatar is not
        /// turned (the wiki: update its sit target instead), nor an agent outside the region. Without the permission nothing happens and one fixed message goes to the debug channel. The flags are
        /// reserved. SECURITY: this can turn only the avatar that said yes, whose own viewer sends its facing every moment: Second Life's newer viewers take the turn; the region sets the body
        /// rotation and tells the other viewers.
        /// </summary>
        public void llSetAgentRot(LSL_Rotation rot, int flags)
        {
            TaskInventoryItem item;
            lock (m_host.TaskInventory)
            {
                if (!m_host.TaskInventory.TryGetValue(InventorySelf(), out item))
                    return;
            }

            if (item.PermsGranter == UUID.Zero || !CheckRuntimePerms(item, item.PermsGranter, ScriptBaseClass.PERMISSION_TRIGGER_ANIMATION))
            {
                ScriptShoutError("llSetAgentRot: PERMISSION_TRIGGER_ANIMATION is not granted");
                return;
            }

            ScenePresence presence = World.GetScenePresence(item.PermsGranter);
            if (presence == null || presence.IsChildAgent)
                return;
            if (presence.GetPosInfo().Parent != null)
                return;   // sitting on an object

            // The yaw is the Z angle llRot2Euler reads (it is well defined even when the rotation faces straight up or down, where it forces the other two to 0).
            float yaw = llRot2Euler(Quaternion.Normalize(rot)).Z;
            presence.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, yaw);
        }

        /// <summary>True while the script runs a touch event: the only one whose first detected avatar is a person who pointed at the object.</summary>
        private bool InTouchEvent()
        {
            Halcyon.Phlox.VM.PostedEvent running = _thisScript.ScriptState.RunningEvent;
            return running != null && (running.EventType == Halcyon.Phlox.Types.SupportedEventList.Events.TOUCH || running.EventType == Halcyon.Phlox.Types.SupportedEventList.Events.TOUCH_START || running.EventType == Halcyon.Phlox.Types.SupportedEventList.Events.TOUCH_END);
        }

        /// <summary>
        /// Shows the owner (or, in a touch event (<c>touch_start</c>, <c>touch</c>, <c>touch_end</c>) only, the toucher: the wiki's "first or last touch") a map beacon at the position in the named region. Halcyon has one viewer message for this, the one
        /// <c>llMapDestination</c> sends, which also opens the map: the options' open and focus flags are not separate (listed for the check request). Nothing is shown to anyone else and no
        /// permission is asked (the wiki lists none). The script sleeps a second.
        /// </summary>
        public void llMapBeacon(string regionName, LSL_Vector pos, LSL_List options)
        {
            if (options.Length >= 1 && options.GetLSLIntegerItem(0) == ScriptBaseClass.BEACON_MAP)
            {
                // The toucher only in a touch event: a sensor or a collision detects whoever is near or walks past, and a script is not to steer their map.
                UUID target = m_host.OwnerID;
                if (InTouchEvent())
                {
                    Halcyon.Phlox.VM.DetectVariables detected = _thisScript.ScriptState.GetDetectVariables(0);
                    if (detected != null && UUID.TryParse(detected.Key, out UUID toucher) && toucher != UUID.Zero)
                        target = toucher;
                }

                ScenePresence avatar = World.GetScenePresence(target);
                if (avatar != null && !avatar.IsChildAgent && avatar.ControllingClient != null)
                    avatar.ControllingClient.SendScriptTeleportRequest(m_host.Name, regionName ?? string.Empty, new Vector3(pos.X, pos.Y, pos.Z), Vector3.Zero);
            }
            ScriptSleep(1000);
        }
    }
}
