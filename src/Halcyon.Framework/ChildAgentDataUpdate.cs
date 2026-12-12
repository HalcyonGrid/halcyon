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
using System.Collections;
using System.Collections.Generic;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using ProtoBuf;

namespace Halcyon.Framework
{
    // Soon to be dismissed
    public class ChildAgentDataUpdate
    {
        public Guid ActiveGroupID;
        public Guid AgentID;
        public bool alwaysrun;
        public float AVHeight;
        public sLLVector3 cameraPosition;
        public float drawdistance;
        public float godlevel;
        public uint GroupAccess;
        public sLLVector3 Position;
        public ulong regionHandle;
        public byte[] throttles;
        public sLLVector3 Velocity;


        public ChildAgentDataUpdate()
        {
        }
    }

    public interface IAgentData
    {
        UUID AgentID { get; set; }

        OSDMap Pack();
        void Unpack(OSDMap map);
    }

    /// <summary>
    /// The privacy zone of a root avatar and the sound options of the parcel it is on, as its root region tells a neighbour in the optional <c>parcel_privacy</c> map of <see cref="AgentPosition"/> (ADR 0049 point 6).
    /// </summary>
    public sealed class ParcelPrivacyReport
    {
        /// <summary>The closed parcel's global id the avatar is on below the 50 m line, or <see cref="UUID.Zero"/> (the open zone).</summary>
        public UUID Zone;

        /// <summary>The parcel the avatar is on.</summary>
        public UUID Parcel;

        /// <summary>The parcel's "avatar sounds: everyone".</summary>
        public bool AnyAVSounds = true;

        /// <summary>The parcel's "avatar sounds: group".</summary>
        public bool GroupAVSounds = true;

        /// <summary>The parcel's group.</summary>
        public UUID Group;
    }

    /// <summary>
    /// Replacement for ChildAgentDataUpdate. Used over RESTComms and LocalComms.
    /// </summary>
    public class AgentPosition : IAgentData
    {
        private UUID m_id;
        public UUID AgentID
        {
            get { return m_id; }
            set { m_id = value; }
        }

        public ulong RegionHandle;
        public uint CircuitCode;
        public UUID SessionID;

        public float Far;
        public Vector3 Position;
        public Vector3 Velocity;
        public Vector3 Center;
        public Vector3 Size;
        public Vector3 AtAxis;
        public Vector3 LeftAxis;
        public Vector3 UpAxis;
        public bool ChangedGrid;

        // This probably shouldn't be here
        public byte[] Throttles;

        /// <summary>
        /// Optional (ADR 0049 point 6): the zone the root avatar is in and its parcel's avatar sound options, sent in the <c>parcel_privacy</c> map. Null is the open zone with every avatar sound allowed, which is
        /// what an update of the previous minor (no field) reads as, and what a root on an open parcel with every sound allowed sends.
        /// </summary>
        public ParcelPrivacyReport ParcelPrivacy;


        public OSDMap Pack()
        {
            OSDMap args = new OSDMap();
            args["message_type"] = OSD.FromString("AgentPosition");

            args["region_handle"] = OSD.FromString(RegionHandle.ToString());
            args["circuit_code"] = OSD.FromString(CircuitCode.ToString());
            args["agent_uuid"] = OSD.FromUUID(AgentID);
            args["session_uuid"] = OSD.FromUUID(SessionID);

            args["position"] = OSD.FromString(Position.ToString());
            args["velocity"] = OSD.FromString(Velocity.ToString());
            args["center"] = OSD.FromString(Center.ToString());
            args["size"] = OSD.FromString(Size.ToString());
            args["at_axis"] = OSD.FromString(AtAxis.ToString());
            args["left_axis"] = OSD.FromString(LeftAxis.ToString());
            args["up_axis"] = OSD.FromString(UpAxis.ToString());

            args["far"] = OSD.FromReal(Far);
            args["changed_grid"] = OSD.FromBoolean(ChangedGrid);

            if ((Throttles != null) && (Throttles.Length > 0))
                args["throttles"] = OSD.FromBinary(Throttles);

            // ADR 0049 point 6: a member only when the root avatar is not in the open zone with every avatar sound allowed. A region of the previous minor reads by key and knows no such key.
            if (ParcelPrivacy != null)
            {
                OSDMap privacy = new OSDMap();
                if (ParcelPrivacy.Zone != UUID.Zero)
                    privacy["zone"] = OSD.FromUUID(ParcelPrivacy.Zone);
                if (ParcelPrivacy.Parcel != UUID.Zero)
                    privacy["parcel"] = OSD.FromUUID(ParcelPrivacy.Parcel);
                // The text "1" or "0", and not a boolean or a number: the JSON the REST client sends leaves a map member that is false or zero out (LibreMetaverse's writer), and a member that is absent reads as allowed
                privacy["any_av_sounds"] = OSD.FromString(ParcelPrivacy.AnyAVSounds ? "1" : "0");
                privacy["group_av_sounds"] = OSD.FromString(ParcelPrivacy.GroupAVSounds ? "1" : "0");
                if (ParcelPrivacy.Group != UUID.Zero)
                    privacy["group"] = OSD.FromUUID(ParcelPrivacy.Group);
                args["parcel_privacy"] = privacy;
            }

            return args;
        }

        public void Unpack(OSDMap args)
        {
            if (args.ContainsKey("region_handle"))
                UInt64.TryParse(args["region_handle"].AsString(), out RegionHandle);

            if (args.ContainsKey("circuit_code"))
                UInt32.TryParse((string)args["circuit_code"].AsString(), out CircuitCode);

            if (args.ContainsKey("agent_uuid"))
                AgentID = args["agent_uuid"].AsUUID();

            if (args.ContainsKey("session_uuid"))
                SessionID = args["session_uuid"].AsUUID();

            if (args.ContainsKey("position"))
                Vector3.TryParse(args["position"].AsString(), out Position);

            if (args.ContainsKey("velocity"))
                Vector3.TryParse(args["velocity"].AsString(), out Velocity);

            if (args.ContainsKey("center"))
                Vector3.TryParse(args["center"].AsString(), out Center);

            if (args.ContainsKey("size"))
                Vector3.TryParse(args["size"].AsString(), out Size);

            if (args.ContainsKey("at_axis"))
                Vector3.TryParse(args["at_axis"].AsString(), out AtAxis);

            if (args.ContainsKey("left_axis"))
                Vector3.TryParse(args["left_axis"].AsString(), out AtAxis);

            if (args.ContainsKey("up_axis"))
                Vector3.TryParse(args["up_axis"].AsString(), out AtAxis);

            if (args.ContainsKey("changed_grid"))
                ChangedGrid = args["changed_grid"].AsBoolean();

            if (args.ContainsKey("far"))
                Far = (float)(args["far"].AsReal());

            if (args.ContainsKey("throttles"))
                Throttles = args["throttles"].AsBinary();

            // Optional (ADR 0049 point 6): no map, or one of another form, is no report (the open zone, every avatar sound allowed); a member the map lacks is the open value.
            ParcelPrivacy = null;
            if (args.TryGetValue("parcel_privacy", out OSD privacyValue) && privacyValue is OSDMap privacy)
            {
                ParcelPrivacy = new ParcelPrivacyReport
                {
                    Zone = privacy.ContainsKey("zone") ? privacy["zone"].AsUUID() : UUID.Zero,
                    Parcel = privacy.ContainsKey("parcel") ? privacy["parcel"].AsUUID() : UUID.Zero,
                    AnyAVSounds = !privacy.ContainsKey("any_av_sounds") || ReadOption(privacy["any_av_sounds"]),
                    GroupAVSounds = !privacy.ContainsKey("group_av_sounds") || ReadOption(privacy["group_av_sounds"]),
                    Group = privacy.ContainsKey("group") ? privacy["group"].AsUUID() : UUID.Zero,
                };
            }
        }

        /// <summary>A sound option as the map holds it: the text "0" or "false" is off, any other text is on; a boolean or a number reads as the library reads it.</summary>
        private static bool ReadOption(OSD value)
        {
            if (value.Type == OSDType.String)
            {
                string text = value.AsString();
                return !(text == "0" || text.Equals("false", StringComparison.OrdinalIgnoreCase));
            }

            return value.AsBoolean();
        }

        /// <summary>
        /// Soon to be decommissioned
        /// </summary>
        /// <param name="cAgent"></param>
        public void CopyFrom(ChildAgentDataUpdate cAgent)
        {
            AgentID = new UUID(cAgent.AgentID);

            Size = new Vector3();
            Size = Size.WithZ(cAgent.AVHeight);

            Center = new Vector3(cAgent.cameraPosition.x, cAgent.cameraPosition.y, cAgent.cameraPosition.z);
            Far = cAgent.drawdistance;
            Position = new Vector3(cAgent.Position.x, cAgent.Position.y, cAgent.Position.z);
            RegionHandle = cAgent.regionHandle;
            Throttles = cAgent.throttles;
            Velocity = new Vector3(cAgent.Velocity.x, cAgent.Velocity.y, cAgent.Velocity.z);
        }

    }

    [ProtoContract]
    public class AgentGroupData
    {
        [ProtoMember(1)]
        private Guid _GroupID
        {
            get { return GroupID.Guid; }
            set { GroupID = new UUID(value); }
        }

        public UUID GroupID;

        [ProtoMember(2)]
        public ulong GroupPowers;
        [ProtoMember(3)]
        public bool AcceptNotices;

        public AgentGroupData()
        {
            //required for protobuf
        }

        public AgentGroupData(UUID id, ulong powers, bool notices)
        {
            GroupID = id;
            GroupPowers = powers;
            AcceptNotices = notices;
        }

        public AgentGroupData(OSDMap args)
        {
            UnpackUpdateMessage(args);
        }

        public OSDMap PackUpdateMessage()
        {
            OSDMap groupdata = new OSDMap();
            groupdata["group_id"] = OSD.FromUUID(GroupID);
            groupdata["group_powers"] = OSD.FromString(GroupPowers.ToString());
            groupdata["accept_notices"] = OSD.FromBoolean(AcceptNotices);

            return groupdata;
        }

        public void UnpackUpdateMessage(OSDMap args)
        {
            if (args.ContainsKey("group_id"))
                GroupID = args["group_id"].AsUUID();
            if (args.ContainsKey("group_powers"))
                UInt64.TryParse((string)args["group_powers"].AsString(), out GroupPowers);
            if (args.ContainsKey("accept_notices"))
                AcceptNotices = args["accept_notices"].AsBoolean();
        }
    }

    [Flags]
    public enum AgentLocomotionFlags
    {
        Teleport = (1 << 0),
        Crossing = (1 << 1)
    }

    [Flags]
    public enum PresenceFlags
    {
        DebugCrossings = (1 << 0),
        LimitNeighbors = (1 << 1),  // when set, neighbors range is only 1

        // The avatar was seated by llSitOnLink (ADR scripting/0008 point 9): a seat whose sit flags do not allow standing holds it against its own viewer's request. A region of 10.0.x tests bits 0 and
        // 1 only and writes the field again from zero, so it ignores the mark and drops it when the avatar crosses on (ADR 0047 point 3: a new value of an existing field, every older reader checked).
        SeatedByScript = (1 << 2)
    }

    public class AgentData : IAgentData
    {
        public ulong AgentDataCreatedOn = Util.GetLongTickCount();

        private UUID m_id;
        public UUID AgentID
        {
            get { return m_id; }
            set { m_id = value; }
        }
        public ulong RegionHandle;
        public uint CircuitCode;
        public UUID SessionID;

        public Vector3 Position;
        public Vector3 Velocity;
        /// <summary>The avatar's own velocity, world frame (ADR 0050 point 9, handoff brief 63d-c stage C1): what its controls do not give it (a push, a fall, a jump's rise, a carried run, the speed of the floor it rides). Zero is none: a sender that does not know it (the previous minor) writes none.</summary>
        public Vector3 OwnVelocity;
        /// <summary>The floor's share of <see cref="OwnVelocity"/>, world frame, horizontal: what a riding floor gave it, standing on it or taken into the air from it.</summary>
        public Vector3 FloorVelocity;
        /// <summary>The link set the avatar stands on, by its id: the ride it crosses with (ADR 0050 points 2 and 6, handoff brief 63d-c stage C4). Zero when it rides nothing; a sender that does not know it (the previous minor) writes none.</summary>
        public UUID StandingOnGroup;
        /// <summary>The avatar's place in the frame of the root of <see cref="StandingOnGroup"/>, metres: where on the deck it stands. Meaningful only with a ride.</summary>
        public Vector3 StandingOffset;
        /// <summary>The avatar's health missing from 100, at the moment it was sent (ADR scripting/0010 point 17, field 49 of the message): 0 is full health, and a sender that does not know it (the previous minor) writes none.</summary>
        public float HealthMissing;
        /// <summary>The milliseconds of invulnerability the avatar has left after a death (field 50 of the message): 0 is none.</summary>
        public int InvulnerableMilliseconds;
        public Vector3 Center;
        public Vector3 Size;
        public Vector3 AtAxis;
        public Vector3 LeftAxis;
        public Vector3 UpAxis;
        public bool ChangedGrid;

        public float Far;
        public float Aspect;
        public byte[] Throttles;

        public uint LocomotionState;
        public Quaternion HeadRotation;
        public Quaternion BodyRotation;
        public uint ControlFlags;
        public float EnergyLevel;
        public Byte GodLevel;
        public bool AlwaysRun;
        public UUID PreyAgent;
        public Byte AgentAccess;
        public UUID ActiveGroupID;

        public AgentGroupData[] Groups;
        public Animation[] Anims;
        public AnimationOverrideEntry[] AnimationOverrides;

        // Appearance
        public AvatarAppearance Appearance;

        // AgentPreferences from viewer
        public AgentPreferencesData AgentPrefs;

        public string CallbackURI;

        public UUID SatOnGroup;
        public UUID SatOnPrim;
        public Vector3 SatOnPrimOffset;

        public List<byte[]> SerializedAttachments;

        /// <summary>
        /// What the sender of the update records when it stops each attachment's scripts for the crossing: the <see cref="System.Diagnostics.Stopwatch"/> timestamp, one for each of
        /// <see cref="SerializedAttachments"/>. Not sent as it is (a timestamp means nothing in another process): the message turns it into <see cref="AttachmentStoppedMilliseconds"/> as it is written.
        /// </summary>
        public List<long> AttachmentTransitStartedTimestamps;

        /// <summary>For each of <see cref="SerializedAttachments"/>, how long its scripts had been stopped when the sender wrote the update: null when the sender does not say (handoff brief 109).</summary>
        public List<double> AttachmentStoppedMilliseconds;

        public AgentLocomotionFlags LocomotionFlags;

        public List<RemotePresenceInfo> RemoteAgents;

        public Vector3 ConstantForces;
        public bool ConstantForcesAreLocal;

        public ulong PresenceFlags;

        public bool AvatarAsAPrim;

        /// <summary>
        /// The authority epoch of a crossing or a teleport (ADR 0045 point 1, handoff brief 63c-2): the region that sends the update sets it to one more than the epoch it holds for the avatar. 0 means the update
        /// is from a region of the previous minor, which knows no epochs, and is a crossing of today's kind: it is never compared with an epoch the receiving region holds (ADR 0047 point 7).
        /// </summary>
        public uint AuthorityEpoch;

        /// <summary>
        /// The chain <see cref="AuthorityEpoch"/> belongs to (a random non-zero 64-bit number the first region of a chain draws): epochs are compared only within one chain, so that a fresh chain, started after a crossing that
        /// touched a region of the previous minor ended the old one, is not refused by a region that still holds a record of the old chain. 0 with an epoch of 0.
        /// </summary>
        public ulong AuthorityChain;

        /// <summary>
        /// Never sent: set on the <b>sender's</b> object after the call, true when the region entered said it took <see cref="AuthorityEpoch"/> (the acknowledgement header of its answer, or, for a region of this
        /// process, the scene itself). False means a region of the previous minor (or an update that was not accepted as a new epoch): the sender then does what it does today for that crossing.
        /// </summary>
        public bool AuthorityEpochTaken;

        /// <summary>
        /// Optional (ADR 0045 point 2, handoff brief 63c-3): how long the avatar was suspended in the region it left, in milliseconds, from its physics being stopped to this update being sent. A <b>duration</b> and
        /// never a timestamp, so that no two clocks have to agree. The region entered moves the avatar on by its velocity times this and its own time since it received the update. 0 for none: an update of the previous minor.
        /// </summary>
        public float SuspendedMilliseconds;

        public virtual OSDMap Pack()
        {
            OSDMap args = new OSDMap();
            args["message_type"] = OSD.FromString("AgentData");

            args["region_handle"] = OSD.FromString(RegionHandle.ToString());
            args["circuit_code"] = OSD.FromString(CircuitCode.ToString());
            args["agent_uuid"] = OSD.FromUUID(AgentID);
            args["session_uuid"] = OSD.FromUUID(SessionID);

            args["position"] = OSD.FromString(Position.ToString());
            args["velocity"] = OSD.FromString(Velocity.ToString());
            args["center"] = OSD.FromString(Center.ToString());
            args["size"] = OSD.FromString(Size.ToString());
            args["at_axis"] = OSD.FromString(AtAxis.ToString());
            args["left_axis"] = OSD.FromString(LeftAxis.ToString());
            args["up_axis"] = OSD.FromString(UpAxis.ToString());

            args["changed_grid"] = OSD.FromBoolean(ChangedGrid);
            args["far"] = OSD.FromReal(Far);
            args["aspect"] = OSD.FromReal(Aspect);

            if ((Throttles != null) && (Throttles.Length > 0))
                args["throttles"] = OSD.FromBinary(Throttles);

            args["locomotion_state"] = OSD.FromString(LocomotionState.ToString());
            args["head_rotation"] = OSD.FromString(HeadRotation.ToString());
            args["body_rotation"] = OSD.FromString(BodyRotation.ToString());
            args["control_flags"] = OSD.FromString(ControlFlags.ToString());

            args["energy_level"] = OSD.FromReal(EnergyLevel);
            args["god_level"] = OSD.FromString(GodLevel.ToString());
            args["always_run"] = OSD.FromBoolean(AlwaysRun);
            args["prey_agent"] = OSD.FromUUID(PreyAgent);
            args["agent_access"] = OSD.FromString(AgentAccess.ToString());

            args["active_group_id"] = OSD.FromUUID(ActiveGroupID);

            if ((Groups != null) && (Groups.Length > 0))
            {
                OSDArray groups = new OSDArray(Groups.Length);
                foreach (AgentGroupData agd in Groups)
                    groups.Add(agd.PackUpdateMessage());
                args["groups"] = groups;
            }

            if ((Anims != null) && (Anims.Length > 0))
            {
                OSDArray anims = new OSDArray(Anims.Length);
                foreach (Animation aanim in Anims)
                    anims.Add(aanim.PackUpdateMessage());
                args["animations"] = anims;
            }

            if (Appearance != null)
            {
                // We might not pass this in all cases...
                if (Appearance.Texture != null)
                    args["texture_entry"] = OSD.FromBinary(Appearance.Texture.GetBytes());
                if ((Appearance.VisualParams != null) && (Appearance.VisualParams.Length > 0))
                    args["visual_params"] = OSD.FromBinary(Appearance.VisualParams);

                OSDArray wears = new OSDArray(AvatarWearable.MAX_WEARABLES * 2);
                for (int i = 0; i < AvatarWearable.MAX_WEARABLES; i++)
                {
                    AvatarWearable wearable = Appearance.GetWearableOfType(i);
                    wears.Add(OSD.FromUUID(wearable.ItemID));
                    wears.Add(OSD.FromUUID(wearable.AssetID));
                }

                args["wearables"] = wears;
            }

            // AgentPreferences from viewer
            if (AgentPrefs != null)
            {
                args["hover_height"] = AgentPrefs.HoverHeight;
                args["access_prefs"] = AgentPrefs.AccessPrefs;
                args["perm_everyone"] = AgentPrefs.PermEveryone;
                args["perm_group"] = AgentPrefs.PermGroup;
                args["perm_next_owner"] = AgentPrefs.PermNextOwner;
                args["language"] = AgentPrefs.Language;
                args["language_is_public"] = AgentPrefs.LanguageIsPublic;
                args["principal_id"] = m_id;
            }

            if (!String.IsNullOrEmpty(CallbackURI))
                args["callback_uri"] = OSD.FromString(CallbackURI);

            if (SatOnGroup != UUID.Zero)
            {
                args["sat_on_group"] = OSD.FromUUID(SatOnGroup);
                args["sat_on_prim"] = OSD.FromUUID(SatOnPrim);
                args["sit_offset"] = OSD.FromString(SatOnPrimOffset.ToString());
            }

            args["avatar_as_a_prim"] = OSD.FromBoolean(AvatarAsAPrim);

            return args;
        }

        /// <summary>
        /// Deserialization of agent data.
        /// Avoiding reflection makes it painful to write, but that's the price!
        /// </summary>
        /// <param name="hash"></param>
        public virtual void Unpack(OSDMap args)
        {
            if (args.ContainsKey("region_handle"))
                UInt64.TryParse(args["region_handle"].AsString(), out RegionHandle);

            if (args.ContainsKey("circuit_code"))
                UInt32.TryParse((string)args["circuit_code"].AsString(), out CircuitCode);

            if (args.ContainsKey("agent_uuid"))
                AgentID = args["agent_uuid"].AsUUID();

            if (args.ContainsKey("session_uuid"))
                SessionID = args["session_uuid"].AsUUID();

            if (args.ContainsKey("position"))
                Vector3.TryParse(args["position"].AsString(), out Position);

            if (args.ContainsKey("velocity"))
                Vector3.TryParse(args["velocity"].AsString(), out Velocity);

            if (args.ContainsKey("center"))
                Vector3.TryParse(args["center"].AsString(), out Center);

            if (args.ContainsKey("size"))
                Vector3.TryParse(args["size"].AsString(), out Size);

            if (args.ContainsKey("at_axis"))
                Vector3.TryParse(args["at_axis"].AsString(), out AtAxis);

            if (args.ContainsKey("left_axis"))
                Vector3.TryParse(args["left_axis"].AsString(), out AtAxis);

            if (args.ContainsKey("up_axis"))
                Vector3.TryParse(args["up_axis"].AsString(), out AtAxis);

            if (args.ContainsKey("changed_grid"))
                ChangedGrid = args["changed_grid"].AsBoolean();

            if (args.ContainsKey("far"))
                Far = (float)(args["far"].AsReal());

            if (args.ContainsKey("aspect"))
                Aspect = (float)args["aspect"].AsReal();

            if (args.ContainsKey("throttles"))
                Throttles = args["throttles"].AsBinary();

            if (args.ContainsKey("locomotion_state"))
                UInt32.TryParse(args["locomotion_state"].AsString(), out LocomotionState);

            if (args.ContainsKey("head_rotation"))
                Quaternion.TryParse(args["head_rotation"].AsString(), out HeadRotation);

            if (args.ContainsKey("body_rotation"))
                Quaternion.TryParse(args["body_rotation"].AsString(), out BodyRotation);

            if (args.ContainsKey("control_flags"))
                UInt32.TryParse(args["control_flags"].AsString(), out ControlFlags);

            if (args.ContainsKey("energy_level"))
                EnergyLevel = (float)(args["energy_level"].AsReal());

            if (args.ContainsKey("god_level"))
                Byte.TryParse(args["god_level"].AsString(), out GodLevel);

            if (args.ContainsKey("always_run"))
                AlwaysRun = args["always_run"].AsBoolean();

            if (args.ContainsKey("prey_agent"))
                PreyAgent = args["prey_agent"].AsUUID();

            if (args.ContainsKey("agent_access"))
                Byte.TryParse(args["agent_access"].AsString(), out AgentAccess);

            if (args.ContainsKey("active_group_id"))
                ActiveGroupID = args["active_group_id"].AsUUID();

            if ((args.ContainsKey("groups")) && (args["groups"]).Type == OSDType.Array)
            {
                OSDArray groups = (OSDArray)(args["groups"]);
                Groups = new AgentGroupData[groups.Count];
                int i = 0;
                foreach (OSD o in groups)
                {
                    if (o.Type == OSDType.Map)
                    {
                        Groups[i++] = new AgentGroupData((OSDMap)o);
                    }
                }
            }

            if ((args.ContainsKey("animations")) && (args["animations"]).Type == OSDType.Array)
            {
                OSDArray anims = (OSDArray)(args["animations"]);
                Anims = new Animation[anims.Count];
                int i = 0;
                foreach (OSD o in anims)
                {
                    if (o.Type == OSDType.Map)
                    {
                        Anims[i++] = new Animation((OSDMap)o);
                    }
                }
            }

            // Initialize an Appearance
            Appearance = new AvatarAppearance(AgentID);

            if (args.ContainsKey("texture_entry"))
            {
                byte[] data = args["texture_entry"].AsBinary();
                Primitive.TextureEntry textureEntries = new Primitive.TextureEntry(data, 0, data.Length);
                Appearance.SetTextureEntries(textureEntries);
            }

            if (args.ContainsKey("visual_params"))
            {
                byte[] visualParams = args["visual_params"].AsBinary();
                Appearance.SetVisualParams(visualParams);
            }

            if ((args.ContainsKey("wearables")) && (args["wearables"]).Type == OSDType.Array)
            {
                OSDArray wears = (OSDArray)(args["wearables"]);
                List<AvatarWearable> wearables = new List<AvatarWearable>();

                int offset = 0;
                for (int i = 0; i < AvatarWearable.MAX_WEARABLES; i++)
                {
                    if ((offset + 1) < wears.Count)
                    {
                        UUID itemID = wears[offset++].AsUUID();
                        UUID assetID = wears[offset++].AsUUID();
                        wearables.Add(new AvatarWearable(i, itemID, assetID));
                    }
                    else
                    {
                        break;
                    }
                }

                Appearance.SetWearables(wearables);
            }

            if (args.ContainsKey("callback_uri"))
                CallbackURI = args["callback_uri"].AsString();

            if (args.ContainsKey("avatar_as_a_prim"))
                AvatarAsAPrim = args["avatar_as_a_prim"].AsBoolean();

            if (args.ContainsKey("sat_on_group"))
            {
                SatOnGroup = args["sat_on_group"].AsUUID();
                SatOnPrim = args["sat_on_prim"].AsUUID();
                try
                {
                    // "sit_offset" previously used OSD.FromVector3(vec) was used to store the data.
                    // Other Vector3 storage uses OSD.FromString(vec.ToString()).
                    // If originating from old region code, that will still be the case
                    // and the TryParse will trigger a format exception.
                    Vector3.TryParse(args["sit_offset"].ToString(), out SatOnPrimOffset);
                }
                catch (Exception)
                {
                    // The following is compatible with OSD.FromVector3(vec), since Vector3.TryParse is not.
                    SatOnPrimOffset = args["sit_offset"].AsVector3();
                }
            }

            // Initialize AgentPrefs from viewer
            AgentPrefs = new AgentPreferencesData();
            if (args.ContainsKey("hover_height"))
            {
                AgentPrefs.HoverHeight = args["hover_height"];
            }
            if (args.ContainsKey("access_prefs"))
            {
                AgentPrefs.AccessPrefs = args["access_prefs"];
            }
            if (args.ContainsKey("perm_everyone"))
            {
                AgentPrefs.PermEveryone = args["perm_everyone"];
            }
            if (args.ContainsKey("perm_group"))
            {
                AgentPrefs.PermGroup = args["perm_group"];
            }
            if (args.ContainsKey("perm_next_owner"))
            {
                AgentPrefs.PermNextOwner = args["perm_next_owner"];
            }
            if (args.ContainsKey("language"))
            {
                AgentPrefs.Language = args["language"];
            }
            if (args.ContainsKey("language_is_public"))
            {
                AgentPrefs.LanguageIsPublic = args["language_is_public"];
            }
            if (args.ContainsKey("principal_id"))
            {
                AgentPrefs.PrincipalID = args["principal_id"];
            }
        }

        public AgentData()
        {
        }

        public void Dump()
        {
            System.Console.WriteLine("------------ AgentData ------------");
            System.Console.WriteLine("UUID: " + AgentID);
            System.Console.WriteLine("Region: " + RegionHandle);
            System.Console.WriteLine("Position: " + Position);
        }
    }

    public class CompleteAgentData : AgentData
    {
        public override OSDMap Pack() 
        {
            return base.Pack();
        }

        public override void Unpack(OSDMap map)
        {
            base.Unpack(map);
        }
    }
}
