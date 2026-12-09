using ProtoBuf;
using LibreMetaverse;

namespace Halcyon.Framework.Communications.Messages
{
    /// <summary>
    /// The body of <c>PUT /agent2/&lt;agent id&gt;/&lt;region handle&gt;/controls</c> (ADR 0045 point 3, handoff brief 63c-2): the viewer's latest <c>AgentUpdate</c> that the region it is leaving received, sent to the region
    /// it entered. It is what the viewer itself says it is doing (the keys, where it faces, where its camera is) and <b>nothing about where the avatar is</b>: no position, no velocity, no force, now or ever
    /// (<c>ControlsFollowTheAvatarTests</c> holds the member list to that). Fields are added at new numbers, never renumbered; a reader ignores a field it does not know.
    /// </summary>
    [ProtoContract]
    public class ControlsForwardMessage
    {
        /// <summary>
        /// The region that sends it, by handle: the region entered checks it is the region recorded as the avatar's sender for <see cref="Epoch"/> and that the grid has it registered.
        /// <para>
        /// <b>Field 1 must never become length-delimited</b> (a string, bytes, a message or a Guid). A region of the previous minor reads <i>every</i> body sent to <c>/agent2/</c> as an <c>AgentPutMessage</c>, whose
        /// field 1 is a length-delimited Guid; this field is a varint, so the old reader throws on its wire type and answers 400 without touching the avatar. With a length-delimited field 1 it could read this
        /// message as an agent update (ADR 0047 point 7). <c>ControlsFollowTheAvatarTests.AControlsBodyDoesNotReadAsAnAgentUpdate...</c> holds it.
        /// </para>
        /// </summary>
        [ProtoMember(1)]
        public ulong SenderRegion;

        /// <summary>The authority epoch of the crossing this message belongs to.</summary>
        [ProtoMember(2)]
        public uint Epoch;

        /// <summary>Counts up from 1 within one crossing: a message that is not higher than the last taken is dropped as older.</summary>
        [ProtoMember(3)]
        public uint Sequence;

        [ProtoMember(4)]
        public uint ControlFlags;

        [ProtoMember(5)]
        public Quaternion BodyRotation;

        [ProtoMember(6)]
        public Quaternion HeadRotation;

        [ProtoMember(7)]
        public Vector3 CameraCenter;

        [ProtoMember(8)]
        public Vector3 CameraAtAxis;

        [ProtoMember(9)]
        public Vector3 CameraLeftAxis;

        [ProtoMember(10)]
        public Vector3 CameraUpAxis;

        [ProtoMember(11)]
        public float Far;

        /// <summary>A duration and not a clock: the milliseconds between the sender receiving the viewer's update and writing this message. The region entered adds its own time to it for the delay histogram.</summary>
        [ProtoMember(12)]
        public float AgeMilliseconds;

        /// <summary>
        /// How many regions have relayed this message already (ADR 0048 point 4: a region that holds a forward pointer sends on what the region before it forwarded, at most <see cref="AuthorityEpoch.MaxChainDepth"/> deep). 0, and
        /// absent from the wire, for a message that comes straight from the region the viewer was attached to.
        /// </summary>
        [ProtoMember(13)]
        public uint Hops;

        /// <summary>
        /// The viewer's game-controller state, optional (ADR scripting/0009 point 7.2, new in 10.1): the whole latest state as the viewer sent it, forwarded beside the keys. Absent when the region left holds none for the
        /// avatar, and an absent field changes nothing at the receiver. A reader that does not know the field skips it.
        /// </summary>
        [ProtoMember(14)]
        public ForwardedGameControl GameControl;

        static ControlsForwardMessage()
        {
            ProtoBuf.Serializer.PrepareSerializer<ControlsForwardMessage>();
        }
    }
}
