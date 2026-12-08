// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using LibreMetaverse;
using LSL_List = Halcyon.Phlox.Types.LSLList;

namespace Halcyon.Scripting
{
    /// <summary>
    /// Sit flags and scripted sitting (handoff brief 123 item B7, parity batch S2-3, ADR scripting/0008): <c>llSetLinkSitFlags</c>, <c>llGetLinkSitFlags</c>, <c>llSitOnLink</c> and the <c>PRIM_SIT_FLAGS</c>,
    /// <c>PRIM_ALLOW_UNSIT</c> and <c>PRIM_SCRIPTED_SIT_ONLY</c> rules. The flags are kept in the prim's server flags (<see cref="SceneObjectPart.SitFlags"/>); the seating is
    /// <see cref="ScenePresence.SitByScript"/>. <c>llSitOnLink</c> is Second Life's experience function with the avatar's own consent in place of the experience: the permission the viewers call
    /// "Force your avatar to sit", <c>HAL_PERMISSION_FORCE_SIT</c> (0x20000), granted by the avatar to be seated.
    /// </summary>
    public partial class LSLSystemAPI
    {
        /// <summary>Whether this script run has been told that <c>llSitOnLink</c> needs the permission (told once; a reset starts a new run).</summary>
        private bool m_sitPermissionShouted;

        /// <summary>The prim one link number names for the sit functions that read one prim: <c>LINK_THIS</c>, <c>LINK_ROOT</c> or a prim's number. Null for a constant that names several prims, a seated avatar's link and a number that is no prim.</summary>
        private SceneObjectPart SingleSitLink(int link)
        {
            switch (link)
            {
                case ScriptBaseClass.LINK_SET:
                case ScriptBaseClass.LINK_ALL_OTHERS:
                case ScriptBaseClass.LINK_ALL_CHILDREN:
                    return null;
            }

            List<object> parts = GetLinkParts(link, false);
            return parts.Count == 1 ? parts[0] as SceneObjectPart : null;
        }

        /// <summary>The flags <c>llGetLinkSitFlags</c> answers for a prim: the stored ones, and <c>SIT_FLAG_SIT_TARGET</c> while its sit target is active.</summary>
        private static int SitFlagsOf(SceneObjectPart part)
        {
            int flags = part.SitFlags;
            SitTargetInfo target = part.ParentGroup != null ? part.ParentGroup.SitTargetForPart(part.UUID) : null;
            if ((target != null && target.IsActive) || part.SitTargetActive)
                flags |= ScriptBaseClass.SIT_FLAG_SIT_TARGET;
            return flags;
        }

        /// <summary>The prims a link number names for a set (a seated avatar's link and a number that is no prim name none).</summary>
        private List<SceneObjectPart> SitFlagTargets(IEnumerable<object> links)
        {
            List<SceneObjectPart> parts = new List<SceneObjectPart>();
            foreach (object o in links)
            {
                if (o is SceneObjectPart part)
                    parts.Add(part);
            }
            return parts;
        }

        private void SetSitFlagsOfLinks(IEnumerable<object> links, int flags)
        {
            foreach (SceneObjectPart part in SitFlagTargets(links))
                part.SetSitFlags(flags);
        }

        public void llSetLinkSitFlags(int link, int flags)
        {
            SetSitFlagsOfLinks(GetLinkParts(link, false), flags);
        }

        public int llGetLinkSitFlags(int link)
        {
            SceneObjectPart part = SingleSitLink(link);
            return part == null ? 0 : SitFlagsOf(part);
        }

        /// <summary>One flag of every prim a rule names: <c>PRIM_ALLOW_UNSIT</c> and <c>PRIM_SCRIPTED_SIT_ONLY</c> set or clear that flag alone, any non-zero value being on.</summary>
        private void SetOneSitFlag(IEnumerable<object> links, int flag, bool on)
        {
            foreach (SceneObjectPart part in SitFlagTargets(links))
                part.SetSitFlags(on ? part.SitFlags | flag : part.SitFlags & ~flag);
        }

        /// <summary>The answers of a read of the sit flag rules, one for each prim or avatar the rule names: an avatar is no prim and answers 0 (strict output).</summary>
        private void GetSitFlagRule(IEnumerable<object> links, int rule, List<object> res)
        {
            foreach (object o in links)
            {
                SceneObjectPart part = o as SceneObjectPart;
                if (part == null)
                {
                    res.Add(0);
                    continue;
                }

                switch (rule)
                {
                    case ScriptBaseClass.PRIM_SIT_FLAGS:
                        res.Add(SitFlagsOf(part));
                        break;
                    case ScriptBaseClass.PRIM_ALLOW_UNSIT:
                        res.Add((part.SitFlags & ScriptBaseClass.SIT_FLAG_ALLOW_UNSIT) != 0 ? 1 : 0);
                        break;
                    default:
                        res.Add((part.SitFlags & ScriptBaseClass.SIT_FLAG_SCRIPTED_ONLY) != 0 ? 1 : 0);
                        break;
                }
            }
        }

        /// <summary>
        /// The avatar a call of <c>llSitOnLink</c> may seat: a root avatar of this region that is not in transit. Null for a string that is no key, an avatar that is not here, a child agent, an avatar in transit and
        /// a held one, and for an avatar this script may not see (a hidden avatar is absent: ADR 0049 point 8, whatever it granted). <b>This is the one place the avatar of <c>llSitOnLink</c> is looked up.</b>
        /// </summary>
        private ScenePresence SitOnLinkAvatar(string agent_id)
        {
            if (!UUID.TryParse(agent_id, out UUID agentID) || agentID == UUID.Zero)
                return null;

            ScenePresence presence = VisiblePresence(agentID);   // a hidden avatar is not there for the script: the answer is the one for a key that is not in the region, at the same step (ADR 0049 point 8)
            if (presence == null || presence.IsChildAgent || presence.IsInTransit || presence.IsHeld)
                return null;

            return presence;
        }

        /// <summary>Whether this script holds <c>HAL_PERMISSION_FORCE_SIT</c> granted by <paramref name="agent"/>. A bot has no viewer to answer the question, so it is never seated this way, whatever the item holds.</summary>
        private bool HasForceSitPermission(ScenePresence agent)
        {
            if (agent.IsBot)
                return false;

            UUID itemId = InventorySelf();
            if (itemId == UUID.Zero)
                return false;

            TaskInventoryItem item;
            lock (m_host.TaskInventory)
            {
                if (!m_host.TaskInventory.TryGetValue(itemId, out item))
                    return false;
            }

            return CheckRuntimePerms(item, agent.UUID, ScriptBaseClass.HAL_PERMISSION_FORCE_SIT);
        }

        public int llSitOnLink(string agent_id, int link)
        {
            // 1. the link: the constants that name several prims, a seated avatar's link and a number that is no prim
            SceneObjectPart linkPart = SingleSitLink(link);
            if (linkPart == null)
                return ScriptBaseClass.SIT_INVALID_LINK;

            // 2. the object: an attachment, or an object being deleted, taken or crossing
            SceneObjectGroup group = linkPart.ParentGroup;
            if (group == null || group.IsAttachment || group.IsDeleted || group.IsBeingDerezzed || group.InTransit)
                return ScriptBaseClass.SIT_INVALID_OBJECT;

            // 3. the avatar
            ScenePresence agent = SitOnLinkAvatar(agent_id);
            if (agent == null)
                return ScriptBaseClass.SIT_INVALID_AGENT;

            // 4. the permission: never implicit, granted by this avatar (ADR scripting/0008 point 7)
            if (!HasForceSitPermission(agent))
            {
                if (!m_sitPermissionShouted)
                {
                    m_sitPermissionShouted = true;
                    ScriptShoutError("llSitOnLink: needs HAL_PERMISSION_FORCE_SIT granted by the avatar: ask for it with llRequestPermissions(avatar, HAL_PERMISSION_FORCE_SIT)");
                }
                return ScriptBaseClass.HAL_SIT_NO_PERMISSION;
            }

            // 5. the parcel of the script's prim: an avatar banned from it, or not allowed into it
            ILandObject parcel = World.LandChannel?.GetLandObject(m_host.AbsolutePosition.X, m_host.AbsolutePosition.Y);
            if (parcel != null && parcel.DenyParcelAccess(agent.UUID, out _))
                return ScriptBaseClass.SIT_NO_ACCESS;

            // 6. the target: the named prim's, then the others in link order; none is no sit target
            return agent.SitByScript(linkPart) != null ? ScriptBaseClass.SIT_OK : ScriptBaseClass.SIT_NO_SIT_TARGET;
        }
    }
}
