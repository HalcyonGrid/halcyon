using System;
using System.Collections.Generic;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Agent.SceneView
{
    /// <summary>The three bands a region sends a viewer its objects in, in the order of the values.</summary>
    public enum SendBand
    {
        /// <summary>Attachments, and groups with sitting avatars.</summary>
        AttachedOrSeated = 0,

        /// <summary>Groups in front of the camera.</summary>
        InFront = 1,

        /// <summary>The rest.</summary>
        Rest = 2,
    }

    /// <summary>One group to send: the band it is in, the key that orders it within the band (the squared distance), the group's local id (the last tie-break) and the group.</summary>
    public readonly struct SendEntry
    {
        public readonly SendBand Band;
        public readonly double Key;
        public readonly uint LocalId;
        public readonly SceneObjectGroup Group;

        public SendEntry(SendBand band, double key, uint localId, SceneObjectGroup group)
        {
            Band = band;
            Key = key;
            LocalId = localId;
            Group = group;
        }
    }

    /// <summary>
    /// The order a region sends a viewer the objects it comes to show it in. Nothing is withheld by it: the same objects are sent, in three bands, each nearest first: attachments and groups with sitting
    /// avatars, then groups in front of the camera, then the rest. The viewer's queue keeps the order they are sent in.
    /// </summary>
    public static class SendOrder
    {
        /// <summary>
        /// How far off the camera's at-axis a group may lie, at its nearest edge, and still count as in front of the camera. A viewer's default vertical field of view is 60 degrees, and on a screen up to 21:9 the
        /// angle from the at-axis to a corner of the view is about 54 degrees, so 60 degrees leaves a margin for a camera that is turning. The angle is a constant and not a setting.
        /// </summary>
        public const double FrontHalfAngleDegrees = 60.0;

        private const double FrontHalfAngle = FrontHalfAngleDegrees * Math.PI / 180.0;

        /// <summary>An at-axis shorter than this (squared) is no direction: the viewer has not sent its first agent update.</summary>
        private const double NoDirectionLengthSquared = 1e-12;

        /// <summary>
        /// The band of a group: attachments and groups with sitting avatars are first; a group is in front when its bounding sphere (<paramref name="centre"/> and <paramref name="radius"/>) holds the camera or its
        /// nearest edge is within <see cref="FrontHalfAngleDegrees"/> of the at-axis; with no at-axis every group is in front, so that the order falls back to distance alone.
        /// </summary>
        public static SendBand BandOf(Vector3 cameraPosition, Vector3 cameraAtAxis, Vector3 centre, float radius, bool isAttachment, bool hasSittingAvatars)
        {
            if (isAttachment || hasSittingAvatars)
                return SendBand.AttachedOrSeated;

            double ax = cameraAtAxis.X, ay = cameraAtAxis.Y, az = cameraAtAxis.Z;
            double atLengthSquared = ax * ax + ay * ay + az * az;
            if (!(atLengthSquared > NoDirectionLengthSquared) || double.IsInfinity(atLengthSquared))
                return SendBand.InFront;   // zero, not a number or not finite: no direction to measure from

            double dx = (double)centre.X - cameraPosition.X, dy = (double)centre.Y - cameraPosition.Y, dz = (double)centre.Z - cameraPosition.Z;
            double distance = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            double r = Math.Max(0.0, (double)radius);
            if (!(distance > r))
                return SendBand.InFront;   // the camera is inside the sphere (or the numbers say nothing)

            double cos = (ax * dx + ay * dy + az * dz) / (Math.Sqrt(atLengthSquared) * distance);
            double angle = Math.Acos(Math.Clamp(cos, -1.0, 1.0));
            double angularRadius = Math.Asin(Math.Min(1.0, r / distance));
            return angle - angularRadius <= FrontHalfAngle ? SendBand.InFront : SendBand.Rest;
        }

        /// <summary>Band first, then the key (nearest first), then the local id, so that the order does not depend on the order the groups were collected in.</summary>
        public static readonly IComparer<SendEntry> Comparer = new EntryComparer();

        private sealed class EntryComparer : IComparer<SendEntry>
        {
            public int Compare(SendEntry x, SendEntry y)
            {
                int band = x.Band.CompareTo(y.Band);
                if (band != 0)
                    return band;
                int key = x.Key.CompareTo(y.Key);
                if (key != 0)
                    return key;
                return x.LocalId.CompareTo(y.LocalId);
            }
        }
    }
}
