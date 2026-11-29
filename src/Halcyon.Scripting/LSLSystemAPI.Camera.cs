// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using LibreMetaverse;
using LSL_Vector = LibreMetaverse.Vector3;

namespace Halcyon.Scripting
{
    /// <summary>
    /// The camera functions of handoff brief 105 batch S1-3 (docs/lsl-coverage.md): <c>llGetCameraAspect</c>, <c>llGetCameraFOV</c> and <c>llWorldPosToHUD</c>. All three need
    /// <c>PERMISSION_TRACK_CAMERA</c> from an avatar who is in the region (as <c>llGetCameraPos</c> does) and read what the viewer sent: the window ratio and the vertical field of view the
    /// presence keeps (bounded: <see cref="ViewerCameraSettings"/>) and the camera frame of the agent update. None of them has a forced delay. A value the viewer has not sent yet reads 0.
    /// </summary>
    public partial class LSLSystemAPI
    {
        /// <summary>
        /// The avatar whose camera a script may read: the one that granted <c>PERMISSION_TRACK_CAMERA</c> to this script and is in the region as a root agent. A script without the permission
        /// (one never granted, or granted something else) shouts one fixed line naming <paramref name="function"/> and gets null; so does the answer when the avatar has gone.
        /// </summary>
        private ScenePresence CameraGranter(string function)
        {
            UUID itemId = InventorySelf();
            TaskInventoryItem item = null;
            if (itemId != UUID.Zero)
            {
                lock (m_host.TaskInventory)
                {
                    m_host.TaskInventory.TryGetValue(itemId, out item);
                }
            }

            if (item == null || item.PermsGranter == UUID.Zero || !CheckRuntimePerms(item, item.PermsGranter, ScriptBaseClass.PERMISSION_TRACK_CAMERA))
            {
                ScriptShoutError(function + ": the script has no PERMISSION_TRACK_CAMERA");
                return null;
            }

            ScenePresence presence = World.GetScenePresence(item.PermsGranter);
            return (presence != null && !presence.IsChildAgent) ? presence : null;
        }

        public float llGetCameraAspect()
        {
            ScenePresence presence = CameraGranter("llGetCameraAspect");
            return presence == null ? 0f : presence.CameraAspect;
        }

        public float llGetCameraFOV()
        {
            ScenePresence presence = CameraGranter("llGetCameraFOV");
            return presence == null ? 0f : presence.CameraFieldOfView;
        }

        /// <summary>
        /// Where a HUD object should sit to cover a world position, in the HUD's own frame (the HUD plane is 1 unit tall and its width is the window's aspect, the centre the origin, y to the
        /// left and z up). x is 1 for a position in front of the camera and -1 for one behind it (or level with it: its projection has no end); then y and z are 0. The projection is the
        /// camera's own: the viewer's vertical field of view and the camera axes of its last agent update (normalised: a viewer that sends a longer axis is read by its direction).
        /// Only a HUD attachment gets an answer (any other object, and a camera whose frame or field of view the viewer has not sent, get the zero vector) and a position or camera that is not a
        /// finite number gives the zero vector as well.
        /// </summary>
        public LSL_Vector llWorldPosToHUD(LSL_Vector world_pos)
        {
            ScenePresence presence = CameraGranter("llWorldPosToHUD");
            if (presence == null || !m_host.ParentGroup.IsAttachedHUD)
                return new LSL_Vector();

            float fov = presence.CameraFieldOfView;
            if (fov <= 0f || !IsFinite(world_pos))
                return new LSL_Vector();

            Vector3 at = presence.CameraAtAxis, left = presence.CameraLeftAxis, up = presence.CameraUpAxis, center = presence.CameraPosition;
            if (!IsFinite(center) || !TryNormalise(ref at) || !TryNormalise(ref left) || !TryNormalise(ref up))
                return new LSL_Vector();

            Vector3 d = world_pos - center;
            double ahead = (double)d.X * at.X + (double)d.Y * at.Y + (double)d.Z * at.Z;
            if (ahead <= MinAheadDistance)
                return new LSL_Vector(-1f, 0f, 0f);

            double toLeft = (double)d.X * left.X + (double)d.Y * left.Y + (double)d.Z * left.Z;
            double upward = (double)d.X * up.X + (double)d.Y * up.Y + (double)d.Z * up.Z;
            double scale = 2.0 * ahead * Math.Tan(fov / 2.0);   // the window's height, in the distance of the point: 1 HUD unit
            float y = (float)(toLeft / scale);
            float z = (float)(upward / scale);
            if (!float.IsFinite(y) || !float.IsFinite(z))
                return new LSL_Vector();

            return new LSL_Vector(1f, y, z);
        }

        /// <summary>A point nearer than this in front of the camera counts as not in front of it (its projection would run off to infinity).</summary>
        private const double MinAheadDistance = 1e-4;

        private static bool IsFinite(Vector3 v)
        {
            return float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
        }

        /// <summary>Scales an axis to length 1; false for one that is zero, not a number or too large to scale.</summary>
        private static bool TryNormalise(ref Vector3 axis)
        {
            if (!IsFinite(axis))
                return false;

            double length = Math.Sqrt((double)axis.X * axis.X + (double)axis.Y * axis.Y + (double)axis.Z * axis.Z);
            if (length < 1e-12 || double.IsInfinity(length))
                return false;

            axis = new Vector3((float)(axis.X / length), (float)(axis.Y / length), (float)(axis.Z / length));
            return true;
        }
    }
}
