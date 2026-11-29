// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using LibreMetaverse;
using LSL_Key = Halcyon.Phlox.Types.LSLKeyValue;
using LSL_List = Halcyon.Phlox.Types.LSLList;
using LSL_Vector = LibreMetaverse.Vector3;

namespace Halcyon.Scripting
{
    /// <summary>
    /// The avatar and physics reads of handoff brief 105 batch S1-2 (docs/lsl-coverage.md): <c>llGetVisualParams</c>, <c>llGetAttachedListFiltered</c>, <c>llGetCenterOfMass</c> and
    /// <c>llCollisionFilter</c>. None sleeps (the wiki lists no forced delay) and none asks a permission: each reads what the region holds or sets a filter on the script's own prim.
    /// </summary>
    public partial class LSLSystemAPI
    {
        /// <summary>One visual parameter <c>llGetVisualParams</c> knows: its id in the appearance file, its name as the wiki gives it, its position in the appearance message's array and its range.</summary>
        public readonly struct VisualParameter
        {
            public readonly int Id;
            public readonly string Name;
            public readonly int Position;
            public readonly float Min;
            public readonly float Max;

            public VisualParameter(int id, string name, int position, float min, float max)
            {
                Id = id; Name = name; Position = position; Min = min; Max = max;
            }
        }

        /// <summary>
        /// The fourteen parameters the wiki lists. The message carries a parameter as one byte, p = b / 255 running from its minimum to its maximum (the order and the ranges are those of
        /// <see cref="AvatarBody.Parameters"/>' file; a test rebuilds this table from <c>avatar_lad.xml</c> and fails when a row differs). Recalled: Second Life answers the parameter's weight as a float.
        /// </summary>
        public static readonly VisualParameter[] VisualParameters =
        {
            new VisualParameter(33, "height", 25, -2.3f, 2f),
            new VisualParameter(38, "torso_length", 30, -1f, 1f),
            new VisualParameter(80, "male", 31, 0f, 1f),
            new VisualParameter(198, "heel_height", 77, 0f, 1f),
            new VisualParameter(503, "platform_height", 78, 0f, 1f),
            new VisualParameter(616, "shoe_height", 95, 0f, 1f),
            new VisualParameter(675, "hand_size", 117, -0.3f, 0.3f),
            new VisualParameter(682, "head_size", 120, 0f, 1f),
            new VisualParameter(692, "leg_length", 125, -1f, 1f),
            new VisualParameter(693, "arm_length", 126, -1f, 1f),
            new VisualParameter(756, "neck_length", 148, -1f, 1f),
            new VisualParameter(814, "waist_height", 179, 0f, 1f),
            new VisualParameter(842, "hip_length", 201, -1f, 1f),
            new VisualParameter(11001, "hover", 252, -2f, 2f),
        };

        private static bool TryFindVisualParameter(object entry, out VisualParameter found)
        {
            found = default;
            if (entry is int id)
            {
                foreach (VisualParameter p in VisualParameters)
                {
                    if (p.Id == id) { found = p; return true; }
                }
            }
            else if (entry is string text)
            {
                // A name (case does not matter), or a number written as text, which Halcyon reads as the integer it names (forgiving input).
                string name = text.Trim();
                foreach (VisualParameter p in VisualParameters)
                {
                    if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) { found = p; return true; }
                }
                if (int.TryParse(name, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
                    return TryFindVisualParameter(number, out found);
            }
            return false;
        }

        public LSL_List llGetVisualParams(string agent, LSL_List parameters)
        {
            // An avatar of this region only (the wiki: "Avatar ID in the same region"): anything else is the empty list.
            if (!UUID.TryParse(agent, out UUID id))
                return new LSL_List();
            ScenePresence presence = World.GetScenePresence(id);
            if (presence == null || presence.IsChildAgent || presence.Appearance == null)
                return new LSL_List();

            byte[] visual = presence.Appearance.VisualParams;
            List<object> result = new List<object>(parameters.Length);
            foreach (object entry in parameters.Data)
            {
                if (!TryFindVisualParameter(entry, out VisualParameter p))
                {
                    result.Add(string.Empty);   // the wiki: an unsupported parameter is an empty string in its place
                    continue;
                }

                float slider = visual != null && p.Position < visual.Length ? visual[p.Position] / 255f : AvatarAppearance.VISUALPARAM_DEFAULT / 255f;
                result.Add(p.Min + slider * (p.Max - p.Min));
            }
            return new LSL_List(result);
        }

        public LSL_List llGetAttachedListFiltered(string avatar, LSL_List options)
        {
            LSL_List notFound = new LSL_List().Append("NOT FOUND");
            if (!UUID.TryParse(avatar, out UUID agentId))
                return notFound;
            ScenePresence sp = World.GetScenePresence(agentId);
            if (sp == null)
                return notFound;
            if (sp.IsChildAgent)
                return new LSL_List().Append("NOT ON REGION");

            // [FILTER_INCLUDE, point] adds an attachment point (and may be repeated), [FILTER_FLAGS, flags] sets flags. An entry that is not understood is passed over, with its value if it
            // has one (forgiving input). No FILTER_INCLUDE at all means every point.
            HashSet<int> points = new HashSet<int>();
            bool includeAnyHud = false;
            for (int i = 0; i + 1 < options.Length; i += 2)
            {
                int option = options.GetLSLIntegerItem(i);
                if (option == ScriptBaseClass.FILTER_INCLUDE)
                {
                    int point = options.GetLSLIntegerItem(i + 1);
                    if (point == ScriptBaseClass.ATTACH_ANY_HUD)
                        includeAnyHud = true;
                    else
                        points.Add(point);
                }
                // FILTER_FLAGS: its one flag, FILTER_FLAG_HUDS, only matters for a script compiled with an experience that the avatar accepted; Halcyon has no experiences, so a HUD is never listed.
            }
            bool filtered = points.Count > 0 || includeAnyHud;

            LSL_List result = new LSL_List();
            foreach (SceneObjectGroup worn in sp.GetAttachments())
            {
                if (worn.IsAttachedHUD)
                    continue;
                if (filtered && !points.Contains(worn.AttachmentPoint & 0x7F))
                    continue;
                result = result.Append(new LSL_Key(worn.UUID));
            }
            return result;
        }

        public LSL_Vector llGetCenterOfMass()
        {
            // Region coordinates. A physical root has the centre of its whole body (the root's frame holds it); a child prim's centre is its own; an object that is not physical has none of its own to
            // give and answers where it is (the wiki: llGetPos's answer when there is no centre cached from a physical spell, which Halcyon does not keep).
            JoltPrim physics = m_host.PhysActor;
            if (m_host.IsRootPart() && physics != null && physics.IsPhysical)
            {
                Vector3 centre = m_host.GetWorldPosition() + physics.CenterOfMass * m_host.GetWorldRotation();
                return new LSL_Vector(centre.X, centre.Y, centre.Z);
            }
            return llGetPos();
        }

        public void llCollisionFilter(string name, string id, int accept)
        {
            // A filter on the script's own prim: a collision is kept or dropped by its name and its key or group (SceneObjectPart.CollisionPasses). Blank name and key with TRUE is no filter.
            UUID key = UUID.Zero;
            if (!string.IsNullOrEmpty(id))
                UUID.TryParse(id, out key);   // an invalid key is blank
            m_host.SetCollisionFilter(name ?? string.Empty, key, accept != 0);
        }
    }
}
