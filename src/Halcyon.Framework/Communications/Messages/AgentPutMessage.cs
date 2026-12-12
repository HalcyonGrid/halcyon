/*
 * Copyright (c) 2015, InWorldz Halcyon Developers
 * All rights reserved.
 * 
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 * 
 *   * Redistributions of source code must retain the above copyright notice, this
 *     list of conditions and the following disclaimer.
 * 
 *   * Redistributions in binary form must reproduce the above copyright notice,
 *     this list of conditions and the following disclaimer in the documentation
 *     and/or other materials provided with the distribution.
 * 
 *   * Neither the name of halcyon nor the names of its
 *     contributors may be used to endorse or promote products derived from
 *     this software without specific prior written permission.
 * 
 * THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
 * AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
 * IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
 * FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
 * DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
 * SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
 * CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
 * OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
 * OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ProtoBuf;
using LibreMetaverse;

namespace Halcyon.Framework.Communications.Messages
{
    /// <summary>
    /// Message that corresponds to a PUT on /agent2/. This indicates a user is crossing over
    /// or teleporting from another region and carries all the data we may need to authenticate
    /// and service them
    /// </summary>
    [ProtoContract]
    public class AgentPutMessage
    {
        [ProtoMember(1)]
        public Guid AgentId;

        [ProtoMember(2)]
        public ulong RegionHandle;

        [ProtoMember(3)]
        public uint CircuitCode;

        [ProtoMember(4)]
        public Guid SessionId;

        [ProtoMember(5)]
        public Vector3 Position;

        [ProtoMember(6)]
        public Vector3 Velocity;

        [ProtoMember(7)]
        public Vector3 Center;

        [ProtoMember(8)]
        public Vector3 Size;

        [ProtoMember(9)]
        public Vector3 AtAxis;

        [ProtoMember(10)]
        public Vector3 LeftAxis;

        [ProtoMember(11)]
        public Vector3 UpAxis;


        [ProtoMember(12)]
        public float Far;
        
        [ProtoMember(13)]
        public float Aspect;
        
        [ProtoMember(14)]
        public byte[] Throttles;


        [ProtoMember(15)]
        public uint LocomotionState;

        [ProtoMember(16)]
        public Quaternion HeadRotation;

        [ProtoMember(17)]
        public Quaternion BodyRotation;

        [ProtoMember(18)]
        public uint ControlFlags;

        [ProtoMember(19)]
        public float EnergyLevel;

        [ProtoMember(20)]
        public Byte GodLevel;

        [ProtoMember(21)]
        public bool AlwaysRun;

        [ProtoMember(22)]
        public Guid PreyAgent;

        [ProtoMember(23)]
        public byte AgentAccess;


        [ProtoMember(24)]
        public Guid ActiveGroupID;

        [ProtoMember(25)]
        public PackedGroupMembership[] Groups;


        [ProtoMember(26)]
        public PackedAnimation[] Anims;


        [ProtoMember(27)]
        public string CallbackURI;


        [ProtoMember(28)]
        public Guid SatOnGroup;

        [ProtoMember(29)]
        public Guid SatOnPrim;

        [ProtoMember(30)]
        public Vector3 SatOnPrimOffset;

        [ProtoMember(31)]
        public PackedAppearance Appearance;

        [ProtoMember(32)]
        public List<byte[]> SerializedAttachments;

        [ProtoMember(33)]
        public int LocomotionFlags;

        [ProtoMember(34)]
        public List<RemotePresenceInfo> RemoteAgents;

        [ProtoMember(35)]
        public LibreMetaverse.Vector3 ConstantForces;

        [ProtoMember(36)]
        public bool ConstantForcesAreLocal;

        [ProtoMember(37)]
        public ulong PresenceFlags;

        [ProtoMember(38)]
        public bool AvatarAsAPrim;

        [ProtoMember(39)]
        public PackedAgentPrefs AgentPrefs;

        /// <summary>
        /// Optional: for each of <see cref="SerializedAttachments"/>, in order, the milliseconds between the sender stopping that attachment's scripts for the crossing and writing this message: a
        /// duration and not a clock, as <c>ObjectPostMessage.SuspendedMilliseconds</c> is for an object. A sender of a release before it leaves it null, and a region that does not know it ignores it
        /// (handoff brief 109; AGENTS.md rule 5: an optional field; the region entered gives the attachments' timers the time back).
        /// </summary>
        [ProtoMember(40)]
        public List<double> AttachmentStoppedMilliseconds;

        /// <summary>
        /// Optional: the authority epoch of this crossing or teleport (ADR 0045 point 1, handoff brief 63c-2; AGENTS.md rule 5: an optional field, added at the end). A sender of the previous minor does not write it and a
        /// region of the previous minor ignores it: 0 reads as "today's crossing" (ADR 0047 point 7).
        /// </summary>
        [ProtoMember(41)]
        public uint AuthorityEpoch;

        /// <summary>Optional, with <see cref="AuthorityEpoch"/>: the chain the epoch belongs to; epochs are compared only within one chain. A region of the previous minor ignores it.</summary>
        [ProtoMember(42)]
        public ulong AuthorityChain;

        /// <summary>
        /// Optional (ADR 0045 point 2, handoff brief 63c-3; AGENTS.md rule 5: an optional field, added at the end): how long the avatar was suspended in the region it left, in milliseconds, from its physics being stopped
        /// to this message being written. A duration, never a timestamp. A region of the previous minor does not write it and ignores it: 0 reads as none.
        /// </summary>
        [ProtoMember(43)]
        public float SuspendedMilliseconds;

        /// <summary>
        /// Optional (handoff brief 123 item B9, animation overrides; AGENTS.md rule 5: an optional field, added at the end): the animation overrides of the avatar, one for each state a script has overridden
        /// (llSetAnimationOverride), written only when there is one. Second Life keeps them over a region change, so they cross with the avatar. A region of the previous minor does not write it (the avatar then
        /// has none in the region it enters) and ignores it (the avatar is without them there, and loses them when it comes back through it, ADR 0047 point 3).
        /// </summary>
        [ProtoMember(44)]
        public PackedAnimationOverride[] AnimationOverrides;

        /// <summary>
        /// Optional (ADR 0050 point 9, handoff brief 63d-c stage C1; AGENTS.md rule 5: an optional field, added at the end): the avatar's own velocity in the world frame, everything its controls do not give it (a push, a fall, a jump's rise,
        /// a carried run, the speed of the floor it rides). Not written when zero: a zero and an absent field mean the same, and a message without it is the bytes of 10.0.x. A region of the previous minor ignores it (the avatar's own velocity ends
        /// at the line, as it did). Fields 45 and 46 are the ride the avatar stands on and its place on it.
        /// </summary>
        [ProtoMember(47)]
        public Vector3? OwnVelocity;

        /// <summary>Optional, with <see cref="OwnVelocity"/>: the share of it that a riding floor gave, world frame, horizontal (on the floor, or taken from it into the air). Not written when zero.</summary>
        [ProtoMember(48)]
        public Vector3? FloorVelocity;

        /// <summary>
        /// Optional (ADR 0050 points 2 and 6, handoff brief 63d-c stage C4): the link set the avatar stands on, by the id of its root, the ride it crosses with. Not written when the avatar rides nothing: an absent field and a zero
        /// mean the same, and a message without it is the bytes of 10.0.x. A region of the previous minor ignores it (the avatar arrives as a walker there).
        /// </summary>
        [ProtoMember(45)]
        public Guid? StandingOnGroup;

        /// <summary>Optional, with <see cref="StandingOnGroup"/>: where on the ride the avatar stands, in the frame of the ride's root, metres. Written with a ride and only with one (the centre of the root is a real offset, so a zero is written).</summary>
        [ProtoMember(46)]
        public Vector3? StandingOffset;

        /// <summary>
        /// Optional (ADR scripting/0010 points 3 and 17, handoff brief 123 item B6 stage 2; AGENTS.md rule 5: an optional field, added at the end): the avatar's health missing from 100, at the moment the message was written (the
        /// region left already counted what it had regenerated). Not written when 0: a zero and an absent field mean the same, full health, and a message without it is the bytes of 10.0.x. A region of the previous minor
        /// ignores it (the avatar arrives with full health there).
        /// </summary>
        [ProtoMember(49)]
        public float? HealthMissing;

        /// <summary>Optional, with <see cref="HealthMissing"/>: the milliseconds of invulnerability the avatar has left after a death. Not written when 0.</summary>
        [ProtoMember(50)]
        public int? InvulnerableMilliseconds;

        static AgentPutMessage()
        {
            ProtoBuf.Serializer.PrepareSerializer<AgentPutMessage>();
        }

        public static AgentPutMessage FromAgentData(AgentData data)
        {
            AgentPutMessage message = new AgentPutMessage
            {
                ActiveGroupID = data.ActiveGroupID.Guid,
                AgentAccess = data.AgentAccess,
                AgentId = data.AgentID.Guid,
                AgentPrefs = PackedAgentPrefs.FromAgentPrefs(data.AgentPrefs),
                AlwaysRun = data.AlwaysRun,
                Anims = PackedAnimation.FromAnimations(data.Anims),
                Appearance = PackedAppearance.FromAppearance(data.Appearance),
                Aspect = data.Aspect,
                AtAxis = data.AtAxis,
                BodyRotation = data.BodyRotation,
                CallbackURI = data.CallbackURI,
                Center = data.Center,
                CircuitCode = data.CircuitCode,
                ControlFlags = data.ControlFlags, 
                EnergyLevel = data.EnergyLevel,
                Far = data.Far,
                GodLevel = data.GodLevel,
                Groups = PackedGroupMembership.FromGroups(data.Groups),
                HeadRotation = data.HeadRotation,
                LeftAxis = data.LeftAxis,
                LocomotionState = data.LocomotionState,
                LocomotionFlags = (int)data.LocomotionFlags,
                Position = data.Position,
                PreyAgent = data.PreyAgent.Guid,
                RegionHandle = data.RegionHandle,
                SatOnGroup = data.SatOnGroup.Guid,
                SatOnPrim = data.SatOnPrim.Guid,
                SatOnPrimOffset = data.SatOnPrimOffset,
                SerializedAttachments = data.SerializedAttachments,
                SessionId = data.SessionID.Guid,
                Size = data.Size,
                Throttles = data.Throttles,
                UpAxis = data.UpAxis,
                Velocity = data.Velocity,
                RemoteAgents = data.RemoteAgents,
                ConstantForces = data.ConstantForces,
                ConstantForcesAreLocal = data.ConstantForcesAreLocal,
                PresenceFlags = data.PresenceFlags,
                AvatarAsAPrim = data.AvatarAsAPrim,
                AttachmentStoppedMilliseconds = StoppedNow(data.AttachmentTransitStartedTimestamps),
                AuthorityEpoch = data.AuthorityEpoch,
                AuthorityChain = data.AuthorityChain,
                SuspendedMilliseconds = data.SuspendedMilliseconds,
                AnimationOverrides = PackedAnimationOverride.FromEntries(data.AnimationOverrides),
                OwnVelocity = data.OwnVelocity == Vector3.Zero ? (Vector3?)null : data.OwnVelocity,
                FloorVelocity = data.FloorVelocity == Vector3.Zero ? (Vector3?)null : data.FloorVelocity,
                StandingOnGroup = data.StandingOnGroup == UUID.Zero ? (Guid?)null : data.StandingOnGroup.Guid,
                StandingOffset = data.StandingOnGroup == UUID.Zero ? (Vector3?)null : data.StandingOffset,
                HealthMissing = data.HealthMissing == 0f ? (float?)null : data.HealthMissing,
                InvulnerableMilliseconds = data.InvulnerableMilliseconds == 0 ? (int?)null : data.InvulnerableMilliseconds
            };

            return message;
        }

        /// <summary>How long each attachment's scripts have been stopped now, the moment the message is written (null when no attachment says when it was stopped).</summary>
        private static List<double> StoppedNow(List<long> startedTimestamps)
        {
            if (startedTimestamps == null)
                return null;

            List<double> stopped = new List<double>(startedTimestamps.Count);
            foreach (long started in startedTimestamps)
                stopped.Add(started == 0 ? 0 : System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return stopped;
        }

        public AgentData ToAgentData()
        {
            UUID agentId = new UUID(this.AgentId);

            AgentData agentData = new AgentData
            {
                ActiveGroupID = new UUID(this.ActiveGroupID),
                AgentAccess = this.AgentAccess,
                AgentID = agentId,
                AgentPrefs = (this.AgentPrefs != null) ? this.AgentPrefs.ToAgentPrefs(agentId) : new AgentPreferencesData(),
                AlwaysRun = this.AlwaysRun,
                Anims = PackedAnimation.ToAnimations(this.Anims),
                Appearance = this.Appearance.ToAppearance(agentId),
                Aspect = this.Aspect,
                AtAxis = this.AtAxis,
                BodyRotation = this.BodyRotation,
                CallbackURI = this.CallbackURI,
                Center = this.Center,
                ChangedGrid = false,
                CircuitCode = this.CircuitCode,
                ControlFlags = this.ControlFlags,
                EnergyLevel = this.EnergyLevel,
                Far = this.Far,
                GodLevel = this.GodLevel,
                Groups = PackedGroupMembership.ToGroups(this.Groups),
                HeadRotation = this.HeadRotation,
                LeftAxis = this.LeftAxis,
                LocomotionState = this.LocomotionState,
                LocomotionFlags = (AgentLocomotionFlags)this.LocomotionFlags,
                Position = this.Position,
                PreyAgent = new UUID(this.PreyAgent),
                RegionHandle = this.RegionHandle,
                SatOnGroup = new UUID(this.SatOnGroup),
                SatOnPrim = new UUID(this.SatOnPrim),
                SatOnPrimOffset = this.SatOnPrimOffset,
                SerializedAttachments = this.SerializedAttachments,
                SessionID = new UUID(this.SessionId),
                Size = this.Size,
                Throttles = this.Throttles,
                UpAxis = this.UpAxis,
                Velocity = this.Velocity,
                RemoteAgents = this.RemoteAgents,
                ConstantForces = this.ConstantForces,
                ConstantForcesAreLocal = this.ConstantForcesAreLocal,
                PresenceFlags = this.PresenceFlags,
                AvatarAsAPrim = this.AvatarAsAPrim,
                AttachmentStoppedMilliseconds = this.AttachmentStoppedMilliseconds,
                AuthorityEpoch = this.AuthorityEpoch,
                AuthorityChain = this.AuthorityChain,
                SuspendedMilliseconds = this.SuspendedMilliseconds,
                AnimationOverrides = PackedAnimationOverride.ToEntries(this.AnimationOverrides),
                OwnVelocity = this.OwnVelocity ?? Vector3.Zero,
                FloorVelocity = this.FloorVelocity ?? Vector3.Zero,
                StandingOnGroup = this.StandingOnGroup.HasValue ? new UUID(this.StandingOnGroup.Value) : UUID.Zero,
                StandingOffset = this.StandingOnGroup.HasValue ? this.StandingOffset ?? Vector3.Zero : Vector3.Zero,
                HealthMissing = this.HealthMissing ?? 0f,
                InvulnerableMilliseconds = this.InvulnerableMilliseconds ?? 0
            };

            return agentData;
        }
    }
}
