using System;
using System.Collections.Generic;
using JoltPhysicsSharp;

namespace Halcyon.Physics
{
    /// <summary>Why the probe of a climb said no (ADR physics/0009 section 3).</summary>
    internal enum ClimbRefusal
    {
        /// <summary>Not a refusal: there is a ledge and a way up.</summary>
        None,
        /// <summary>No face to climb: nothing within reach ahead, a wall too far or turned away, a slope the avatar walks, a curb below what it walks up (a jump).</summary>
        NoLedge,
        /// <summary>The top is above the reach (or the wall goes on above it).</summary>
        TooHigh,
        /// <summary>The top ray found nothing in the band: a post or a board seen edge-on, a drop behind the face.</summary>
        NoTop,
        /// <summary>The top is steeper than the controller walks.</summary>
        TooSteep,
        /// <summary>Not room to stand: a rail, a fence top, the edge of a narrow shelf, a pole.</summary>
        NoFootprint,
        /// <summary>The avatar would not fit upright on the top, or in the way up.</summary>
        NoHeadroom,
        /// <summary>A wall or a slot narrower than the body, or a thin wall, on the way.</summary>
        WayBlocked,
        /// <summary>Another avatar is the face, the top, or in the way.</summary>
        AvatarInTheWay,
        /// <summary>The face or the top moves relative to the floor the avatar stands on.</summary>
        MovingTop,
        /// <summary>A free body lighter than the avatar.</summary>
        LightTop,
    }

    /// <summary>The probe's answer: a destination or a refusal. It moves nothing.</summary>
    internal readonly struct ClimbProbe
    {
        public readonly ClimbRefusal Refusal;
        public readonly float TopHeight;
        public readonly float FaceDistance;
        public readonly float Over;
        public readonly LibreMetaverse.Vector3 Destination;

        public ClimbProbe(ClimbRefusal refusal, float topHeight, float faceDistance, float over, LibreMetaverse.Vector3 destination)
        {
            Refusal = refusal;
            TopHeight = topHeight;
            FaceDistance = faceDistance;
            Over = over;
            Destination = destination;
        }

        public bool Climbable { get { return Refusal == ClimbRefusal.None; } }
    }

    public partial class JoltCharacter
    {
        /// <summary>NOT BUILT YET (the red commit).</summary>
        internal ClimbProbe ProbeClimb(LibreMetaverse.Vector3 heading)
        {
            throw new NotImplementedException();
        }
    }
}
