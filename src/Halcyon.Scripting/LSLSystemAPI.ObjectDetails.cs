// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using LibreMetaverse;
using LSL_Key = Halcyon.Phlox.Types.LSLKeyValue;
using LSL_List = Halcyon.Phlox.Types.LSLList;
using LSL_Vector = LibreMetaverse.Vector3;

namespace Halcyon.Scripting
{
    /// <summary>
    /// The <c>OBJECT_*</c> details of <c>llGetObjectDetails</c> that handoff brief 105 batch S1-2 adds (docs/lsl-coverage.md): each is a read of what the region already holds, and brief 123 item B1 adds
    /// <c>OBJECT_LOCKED</c> and <c>OBJECT_SELECT_COUNT</c>, and item B6 <c>OBJECT_HEALTH</c>, <c>OBJECT_DAMAGE</c> and <c>OBJECT_DAMAGE_TYPE</c>. A detail Halcyon does not hold (<c>OBJECT_ATTACHED_SLOTS_AVAILABLE</c>: the region sets no limit on attachments) is not answered, so asking for
    /// one gives <c>OBJECT_UNKNOWN_DETAIL</c> (-1), as the wiki says an unsupported integer does.
    /// </summary>
    public partial class LSLSystemAPI
    {
        /// <summary>The timestamp a time detail is written in: llGetTimestamp's form with six decimals (27 bytes, the wiki's limit), in UTC.</summary>
        private static string DetailTimestamp(DateTime utc)
        {
            return utc.ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ", CultureInfo.InvariantCulture);
        }

        /// <summary>Whether the list entry is an integer: the wiki says an entry of another type is ignored, and Halcyon reads a numeric string or a float as the integer it names, as it always did.</summary>
        private static bool IsIntegerEntry(LSL_List args, int index)
        {
            return args.Data[index] is int;
        }

        /// <summary>
        /// The permission masks of an object combined with every item in it: each of the five (base, owner, group, everyone, next owner) is the AND of the masks of all the object's prims and of all the
        /// items in all of them. Recalled for Second Life (the wiki says "combined with all of its inventory items").
        /// </summary>
        private static int[] CombinedPermissions(SceneObjectGroup group)
        {
            uint all = 0xFFFFFFFF;
            uint[] masks = { all, all, all, all, all };
            foreach (SceneObjectPart prim in group.GetParts())
            {
                masks[0] &= prim.BaseMask; masks[1] &= prim.OwnerMask; masks[2] &= prim.GroupMask; masks[3] &= prim.EveryoneMask; masks[4] &= prim.NextOwnerMask;
                lock (prim.TaskInventory)
                {
                    foreach (TaskInventoryItem item in prim.TaskInventory.Values)
                    {
                        masks[0] &= item.BasePermissions; masks[1] &= item.CurrentPermissions; masks[2] &= item.GroupPermissions; masks[3] &= item.EveryonePermissions; masks[4] &= item.NextPermissions;
                    }
                }
            }
            return masks.Select(m => (int)m).ToArray();
        }

        /// <summary>Adds the answer to a detail S1-2 added for an object's prim, and answers whether the number is one of them.</summary>
        private bool AddObjectDetail(List<object> ret, SceneObjectPart part, int param)
        {
            SceneObjectGroup group = part.ParentGroup;
            switch (param)
            {
                case ScriptBaseClass.OBJECT_OMEGA:
                    ret.Add(new LSL_Vector(part.AngularVelocity));
                    return true;
                case ScriptBaseClass.OBJECT_PRIM_COUNT:
                    ret.Add(group.PartCount);
                    return true;
                case ScriptBaseClass.OBJECT_TOTAL_INVENTORY_COUNT:
                    ret.Add(group.GetParts().Sum(p => GetInventoryNumber(p, -1)));
                    return true;
                case ScriptBaseClass.OBJECT_GROUP_TAG:
                    ret.Add(string.Empty);
                    return true;
                case ScriptBaseClass.OBJECT_TEMP_ATTACHED:
                    ret.Add(group.IsTempAttachment ? 1 : 0);
                    return true;
                case ScriptBaseClass.OBJECT_CREATION_TIME:
                    ret.Add(part.CreationDate > 0 ? DetailTimestamp(DateTime.UnixEpoch.AddSeconds(part.CreationDate)) : string.Empty);
                    return true;
                case ScriptBaseClass.OBJECT_SIT_COUNT:
                    ret.Add(group.GetAvatarsAsList().Count(sitter => Visible(sitter) != null));   // a sitter this script may not see is not counted (one on the script's own object always is)
                    return true;
                case ScriptBaseClass.OBJECT_ANIMATED_COUNT:
                    ret.Add(group.RootPart != null && group.RootPart.Shape.AnimatedMeshEnabled ? 1 : 0);
                    return true;
                case ScriptBaseClass.OBJECT_ANIMATED_SLOTS_AVAILABLE:
                    ret.Add(0);
                    return true;
                case ScriptBaseClass.OBJECT_ACCOUNT_LEVEL:
                    ret.Add(-1);
                    return true;
                case ScriptBaseClass.OBJECT_MATERIAL:
                    ret.Add((int)part.Material);
                    return true;
                case ScriptBaseClass.OBJECT_MASS:
                    ret.Add((float)part.GetMass());
                    return true;
                case ScriptBaseClass.OBJECT_TEXT:
                    ret.Add(part.Text);
                    return true;
                case ScriptBaseClass.OBJECT_REZ_TIME:
                    ret.Add(DetailTimestamp((group.RootPart ?? part).Rezzed.ToUniversalTime()));
                    return true;
                case ScriptBaseClass.OBJECT_HEALTH:
                    ret.Add(part.Health);   // the prim's own health (brief 123 item B6)
                    return true;
                case ScriptBaseClass.OBJECT_DAMAGE:
                    ret.Add(part.Damage);
                    return true;
                case ScriptBaseClass.OBJECT_DAMAGE_TYPE:
                    ret.Add(part.DamageType);
                    return true;
                case ScriptBaseClass.OBJECT_LINK_NUMBER:
                    ret.Add(group.PartCount > 1 ? part.LinkNum : 0);   // as llGetLinkNumber: a lone prim is link 0
                    return true;
                case ScriptBaseClass.OBJECT_SCALE:
                    ret.Add(new LSL_Vector(part.Scale));
                    return true;
                case ScriptBaseClass.OBJECT_TEXT_COLOR:
                    ret.Add(new LSL_Vector(part.TextColor.R / 255f, part.TextColor.G / 255f, part.TextColor.B / 255f));
                    return true;
                case ScriptBaseClass.OBJECT_TEXT_ALPHA:
                    ret.Add((255f - part.TextColor.A) / 255f);   // SceneObjectPart.SetText keeps the transparency, as a byte
                    return true;
                case ScriptBaseClass.OBJECT_PERMS:
                    ret.Add((int)part.BaseMask); ret.Add((int)part.OwnerMask); ret.Add((int)part.GroupMask); ret.Add((int)part.EveryoneMask); ret.Add((int)part.NextOwnerMask);
                    return true;
                case ScriptBaseClass.OBJECT_PERMS_COMBINED:
                    foreach (int mask in CombinedPermissions(group))
                        ret.Add(mask);
                    return true;
                case ScriptBaseClass.OBJECT_VOLUME_DETECT:
                    ret.Add((group.RootPart ?? part).VolumeDetectActive ? 1 : 0);
                    return true;
                case ScriptBaseClass.OBJECT_LOCKED:
                    // The viewer's Locked check box takes the owner's move and modify bits off the root prim, and the permission checks read it back as "neither bit is on" (PermissionsModule): the object's, whichever prim is asked about.
                    ret.Add(((group.RootPart ?? part).OwnerMask & ((uint)PermissionMask.Move | (uint)PermissionMask.Modify)) == 0 ? 1 : 0);
                    return true;
                case ScriptBaseClass.OBJECT_SELECT_COUNT:
                    ret.Add(group.CountSelectingAgents(id =>
                    {
                        ScenePresence agent = VisiblePresence(id);   // a hidden avatar that selected the object is not counted
                        return agent != null && !agent.IsChildAgent && !agent.IsDeleted;
                    }));
                    return true;
                case ScriptBaseClass.OBJECT_REZZER_KEY:
                    ret.Add(new LSL_Key(group.RezzerId));   // the group's, whichever prim is asked about: the null key when it was never recorded (docs/lsl-coverage.md, batch S1-4)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Adds the answer to a detail S1-2 added for an avatar, and answers whether the number is one of them. An avatar answers as the avatar-as-a-prim reads of llGetPrimitiveParams do (flesh,
        /// no text, its size from llGetAgentSize) and the wiki's avatar cases (an account level, a group tag, an animated count, no creation time); what the wiki does not say for an avatar is zero
        /// or empty (listed in docs/lsl-coverage.md for the check request).
        /// </summary>
        private bool AddAgentDetail(List<object> ret, ScenePresence av, int param)
        {
            switch (param)
            {
                case ScriptBaseClass.OBJECT_REZZER_KEY:
                    {
                        // an avatar sitting on an object answers what that object's root answers (the wiki); any other avatar has none (the wiki is silent: listed for the check request)
                        SceneObjectPart seat = av.GetPosInfo().Parent;
                        ret.Add(new LSL_Key(seat?.ParentGroup != null ? seat.ParentGroup.RezzerId : UUID.Zero));
                        return true;
                    }
                case ScriptBaseClass.OBJECT_OMEGA:
                    ret.Add(new LSL_Vector(Vector3.Zero));
                    return true;
                case ScriptBaseClass.OBJECT_PRIM_COUNT:
                case ScriptBaseClass.OBJECT_TOTAL_INVENTORY_COUNT:
                case ScriptBaseClass.OBJECT_SIT_COUNT:
                case ScriptBaseClass.OBJECT_TEMP_ATTACHED:
                case ScriptBaseClass.OBJECT_LINK_NUMBER:
                case ScriptBaseClass.OBJECT_VOLUME_DETECT:
                case ScriptBaseClass.OBJECT_LOCKED:
                case ScriptBaseClass.OBJECT_SELECT_COUNT:
                    ret.Add(0);   // an avatar is not an object that is locked or selected (the wiki says 0 for the count; the lock is not stated for an avatar: listed for the check request)
                    return true;
                case ScriptBaseClass.OBJECT_GROUP_TAG:
                    ret.Add(av.Grouptitle ?? string.Empty);
                    return true;
                case ScriptBaseClass.OBJECT_HEALTH:
                    ret.Add(av.Health);   // the avatar's health now, 0 to 100 (the region's regeneration is counted)
                    return true;
                case ScriptBaseClass.OBJECT_DAMAGE:
                    ret.Add(0.0f);        // an avatar delivers no damage of its own
                    return true;
                case ScriptBaseClass.OBJECT_DAMAGE_TYPE:
                    ret.Add(0);
                    return true;
                case ScriptBaseClass.OBJECT_CREATION_TIME:
                case ScriptBaseClass.OBJECT_REZ_TIME:
                case ScriptBaseClass.OBJECT_TEXT:
                    ret.Add(string.Empty);
                    return true;
                case ScriptBaseClass.OBJECT_ANIMATED_COUNT:
                    ret.Add(WornAnimatedCount(av));
                    return true;
                case ScriptBaseClass.OBJECT_ANIMATED_SLOTS_AVAILABLE:
                    {
                        var settings = World.ObjectAnimations.Settings;
                        ret.Add(settings.Enabled ? Math.Max(0, settings.MaxAgentAttachments - WornAnimatedCount(av)) : 0);
                        return true;
                    }
                case ScriptBaseClass.OBJECT_ACCOUNT_LEVEL:
                    ret.Add(iwIsPlusUser(av.UUID.ToString()) != 0 ? 5 : 0);   // Second Life's levels are 0 Basic, 1 Premium, 5 Plus, 10 Premium Plus: Halcyon has Basic and Plus
                    return true;
                case ScriptBaseClass.OBJECT_MATERIAL:
                    ret.Add((int)ScriptBaseClass.PRIM_MATERIAL_FLESH);
                    return true;
                case ScriptBaseClass.OBJECT_MASS:
                    ret.Add(GetObjectMassKG(av.UUID.ToString()));
                    return true;
                case ScriptBaseClass.OBJECT_SCALE:
                    ret.Add(llGetAgentSize(av.UUID.ToString()));
                    return true;
                case ScriptBaseClass.OBJECT_TEXT_COLOR:
                    ret.Add(new LSL_Vector(Vector3.Zero));
                    return true;
                case ScriptBaseClass.OBJECT_TEXT_ALPHA:
                    ret.Add(1.0f);
                    return true;
                case ScriptBaseClass.OBJECT_PERMS:
                case ScriptBaseClass.OBJECT_PERMS_COMBINED:
                    for (int i = 0; i < 5; i++)
                        ret.Add(0);
                    return true;
            }
            return false;
        }

        private static int WornAnimatedCount(ScenePresence av)
        {
            return av.GetAttachments().Count(a => a.RootPart != null && a.RootPart.Shape.AnimatedMeshEnabled);
        }
    }
}
