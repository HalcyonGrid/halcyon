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
using System.Threading.Tasks;
using LibreMetaverse;
using Halcyon.Framework;
using LibreMetaverse.StructuredData;

namespace Halcyon.Testing
{
    public class MockClientAPI : IClientAPI
    {
        /// <summary>Count of SendImageFirstPart calls.</summary>
        public int ImageFirstPartsSent { get; private set; }

        /// <summary>Count of SendImageNextPart calls.</summary>
        public int ImageNextPartsSent { get; private set; }

        public LibreMetaverse.Vector3 StartPos
        {
            get
            {
                return LibreMetaverse.Vector3.Zero;
            }
            set
            {
                
            }
        }

        public LibreMetaverse.UUID AgentId { get; set; }

        public LibreMetaverse.UUID SessionId { get; set; }

        /// <summary>The secure session id (zero unless a test sets one).</summary>
        public LibreMetaverse.UUID SecureSessionId { get; set; }

        /// <summary>The group the client has active; none unless a test sets one.</summary>
        public LibreMetaverse.UUID ActiveGroupIdOverride { get; set; }

        public LibreMetaverse.UUID ActiveGroupId
        {
            get { return ActiveGroupIdOverride; }
        }

        public string ActiveGroupName
        {
            get { return String.Empty; }
        }

        public ulong ActiveGroupPowers
        {
            get { return 0; }
        }

        public ulong GetGroupPowers(LibreMetaverse.UUID groupID)
        {
            return 0;
        }
        /// <summary>The groups this client is in, with the powers the groups service gave it; null (the default) means none are known (<see cref="GetGroupPowersOrNull"/> answers null).</summary>
        public System.Collections.Generic.Dictionary<LibreMetaverse.UUID, ulong> Memberships { get; set; }

        public ulong? GetGroupPowersOrNull(LibreMetaverse.UUID groupID)
        {
            if (Memberships != null && Memberships.TryGetValue(groupID, out ulong powers))
                return powers;
            return null;
        }

        /// <summary>The groups this client is in; null (the default) means every group.</summary>
        public System.Collections.Generic.HashSet<LibreMetaverse.UUID> MemberOfGroups { get; set; }

        /// <summary>How many times the region asked this client whether it is in a group (the sound rule asks for a speaker, at most once for each distinct group of a sound).</summary>
        public int IsGroupMemberCalls;

        public bool IsGroupMember(LibreMetaverse.UUID GroupID)
        {
            System.Threading.Interlocked.Increment(ref IsGroupMemberCalls);
            return MemberOfGroups == null || MemberOfGroups.Contains(GroupID);
        }

        public string FirstName
        {
            get { return "Mock"; }
        }

        public string LastName
        {
            get { return "User"; }
        }

        /// <summary>The scene the client is in; null unless a test sets it.</summary>
        public IScene Scene { get; set; }

        public int NextAnimationSequenceNumber
        {
            get { return 0; }
        }

        /// <summary>The name the client reports (the authenticated one); "Mock User" unless a test sets it.</summary>
        public string NameOverride { get; set; }

        public string Name
        {
            get { return NameOverride ?? "Mock User"; }
        }

        /// <summary>Whether the client is active (not closing); true unless a test says otherwise.</summary>
        public bool IsActiveOverride { get; set; } = true;

        public bool IsActive
        {
            get { return IsActiveOverride; }
        }

        public bool SendLogoutPacketWhenClosing
        {
            set {  }
        }

        private bool m_debugCrossings;
        public bool DebugCrossings
        {
            get { return m_debugCrossings; }
            set { m_debugCrossings = value; }
        }

        private uint m_neighborsRange = 2;
        public uint NeighborsRange
        {
            get { return m_neighborsRange; }
            set { m_neighborsRange = value; }
        }

        public uint CircuitCode { get; set; }

#pragma warning disable 0067 // disable "X is never used"
        public event Action<int> OnSetThrottles;


        public event ImprovedInstantMessage OnInstantMessage;

        public event ChatMessage OnChatFromClient;

        public event RezObject OnRezObject;
        public event RestoreObject OnRestoreObject;

        public event ModifyTerrain OnModifyTerrain;

        public event BakeTerrain OnBakeTerrain;

        public event EstateChangeInfo OnEstateChangeInfo;

        public event SimWideDeletesDelegate OnSimWideDeletes;

        public event SetAppearance OnSetAppearance;

        public event AvatarNowWearing OnAvatarNowWearing;

        public event RezSingleAttachmentFromInv OnRezSingleAttachmentFromInv;

        public event RezMultipleAttachmentsFromInv OnRezMultipleAttachmentsFromInv;

        public event UUIDNameRequest OnDetachAttachmentIntoInv;

        public event ObjectAttach OnObjectAttach;

        public event ObjectDeselect OnObjectDetach;

        public event ObjectDrop OnObjectDrop;

        public event StartAnim OnStartAnim;

        public event StopAnim OnStopAnim;

        public event RevokePermissions OnRevokePermissions;

        public void RaiseRevokePermissions(UUID target, uint permissions) { OnRevokePermissions?.Invoke(this, target, permissions); }

        public event LinkObjects OnLinkObjects;

        public event DelinkObjects OnDelinkObjects;

        public event RequestMapBlocks OnRequestMapBlocks;

        public event RequestMapName OnMapNameRequest;

        public event TeleportLocationRequest OnTeleportLocationRequest;


        public event RequestAvatarProperties OnRequestAvatarProperties;


        public event SetAlwaysRun OnSetAlwaysRun;

        public event TeleportLandmarkRequest OnTeleportLandmarkRequest;

        public event DeRezObjects OnDeRezObjects;

        public event Action<IClientAPI> OnRegionHandShakeReply;

        public event GenericCall2 OnRequestWearables;

        public event GenericCall2 OnCompleteMovementToRegion;

        public event UpdateAgent OnAgentUpdate;

        public event GameControlData OnGameControlData;

        /// <summary>Raises what the viewer's GameControlData message would, as the client stack decodes it (a test of the game-control module).</summary>
        public void RaiseGameControlData(GameControlState state) { OnGameControlData?.Invoke(this, state); }

        public event AgentFOV OnAgentFOV;
        public event AgentHeightWidth OnAgentHeightWidth;

        /// <summary>Raises what the viewer's AgentFOV message would (a test of the client stack's consumer).</summary>
        public void RaiseAgentFOV(float verticalAngle) { OnAgentFOV?.Invoke(this, verticalAngle); }

        /// <summary>Raises what the viewer's AgentHeightWidth message would.</summary>
        public void RaiseAgentHeightWidth(ushort height, ushort width) { OnAgentHeightWidth?.Invoke(this, height, width); }

        public event AgentRequestSit OnAgentRequestSit;

        public event AgentSit OnAgentSit;

        public event AvatarPickerRequest OnAvatarPickerRequest;

        public event Action<IClientAPI> OnRequestAvatarsData;

        public event AddNewPrim OnAddPrim;

        public event AgentDataUpdateRequest OnAgentDataUpdateRequest;

        public event TeleportLocationRequest OnSetStartLocationRequest;

        public event RequestGodlikePowers OnRequestGodlikePowers;

        public event GodKickUser OnGodKickUser;

        public event ObjectDuplicate OnObjectDuplicate;

        public event ObjectDuplicateOnRay OnObjectDuplicateOnRay;

        public event GrabObject OnGrabObject;

        public event DeGrabObject OnDeGrabObject;

        public event MoveObject OnGrabUpdate;

        public event SpinStart OnSpinStart;

        public event SpinObject OnSpinUpdate;

        public event SpinStop OnSpinStop;

        public event UpdateShape OnUpdatePrimShape;

        public event ObjectExtraParams OnUpdateExtraParams;

        public event ObjectRequest OnObjectRequest;

        public event ObjectSelect OnObjectSelect;

        public event ObjectDeselect OnObjectDeselect;

        public event GenericCall7 OnObjectDescription;

        public event GenericCall7 OnObjectName;

        public event GenericCall7 OnObjectClickAction;

        public event GenericCall7 OnObjectMaterial;

        public event RequestObjectPropertiesFamily OnRequestObjectPropertiesFamily;

        public event UpdatePrimFlags OnUpdatePrimFlags;

        public event UpdatePrimTexture OnUpdatePrimTexture;

        public event UpdateVectorWithUndoSupport OnUpdatePrimGroupPosition;

        public event UpdateVectorWithUndoSupport OnUpdatePrimSinglePosition;

        public event UpdatePrimRotation OnUpdatePrimGroupRotation;

        public event UpdatePrimSingleRotation OnUpdatePrimSingleRotation;

        public event UpdatePrimSingleRotationPosition OnUpdatePrimSingleRotationPosition;

        public event UpdatePrimGroupRotation OnUpdatePrimGroupMouseRotation;

        public event UpdateVector OnUpdatePrimScale;

        public event UpdateVector OnUpdatePrimGroupScale;




        public event ObjectPermissions OnObjectPermissions;

        public event CreateNewInventoryItem OnCreateNewInventoryItem;


        public event CreateInventoryFolder OnCreateNewInventoryFolder;

        public event MoveInventoryFolder OnMoveInventoryFolder;



        public event RequestTaskInventory OnRequestTaskInventory;

        public event CopyInventoryItem OnCopyInventoryItem;

        public event MoveInventoryItem OnMoveInventoryItem;

        public event UDPAssetUploadRequest OnAssetUploadRequest;

        public event XferReceive OnXferReceive;

        public event RequestXfer OnRequestXfer;

        public event ConfirmXfer OnConfirmXfer;

        public event AbortXfer OnAbortXfer;

        public event RezScript OnRezScript;

        public event UpdateTaskInventory OnUpdateTaskInventory;

        public event MoveTaskInventory OnMoveTaskItem;

        public event RemoveTaskInventory OnRemoveTaskItem;


        public event UUIDNameRequest OnNameFromUUIDRequest;

        public event ParcelAccessListRequest OnParcelAccessListRequest;

        public event ParcelAccessListUpdateRequest OnParcelAccessListUpdateRequest;

        public event ParcelPropertiesRequest OnParcelPropertiesRequest;

        public event ParcelDivideRequest OnParcelDivideRequest;

        public event ParcelJoinRequest OnParcelJoinRequest;

        public event ParcelPropertiesUpdateRequest OnParcelPropertiesUpdateRequest;

        public event ParcelSelectObjects OnParcelSelectObjects;

        public event ParcelObjectOwnerRequest OnParcelObjectOwnerRequest;

        public event ParcelAbandonRequest OnParcelAbandonRequest;

        public event ParcelGodForceOwner OnParcelGodForceOwner;

        public event ParcelReclaim OnParcelReclaim;

        public event ParcelReturnObjectsRequest OnParcelReturnObjectsRequest;

        public event ParcelDeedToGroup OnParcelDeedToGroup;

        public event RegionInfoRequest OnRegionInfoRequest;

        public event EstateCovenantRequest OnEstateCovenantRequest;

        public event FriendActionDelegate OnApproveFriendRequest;

        public event FriendActionDelegate OnDenyFriendRequest;

        public event FriendshipTermination OnTerminateFriendship;

        public event MoneyTransferRequest OnMoneyTransferRequest;

        public event EconomyDataRequest OnEconomyDataRequest;

        public event MoneyBalanceRequest OnMoneyBalanceRequest;

        public event UpdateAvatarProperties OnUpdateAvatarProperties;

        public event AvatarInterestsUpdate OnAvatarInterestsUpdate;

        public event ParcelBuy OnParcelBuy;

        public event RequestPayPrice OnRequestPayPrice;

        public event ObjectSaleInfo OnObjectSaleInfo;

        public event ObjectBuy OnObjectBuy;


        public event RequestTerrain OnRequestTerrain;

        public event RequestTerrain OnUploadTerrain;

        public event ObjectIncludeInSearch OnObjectIncludeInSearch;

        public event UUIDNameRequest OnTeleportHomeRequest;

        public event ScriptAnswer OnScriptAnswer;

        public event AgentSit OnUndo;

        public event AgentSit OnRedo;

        public event LandUndo OnLandUndo;

        public event ForceReleaseControls OnForceReleaseControls;

        public event GodLandStatRequest OnLandStatRequest;

        public event DetailedEstateDataRequest OnDetailedEstateDataRequest;

        public event SetEstateFlagsRequest OnSetEstateFlagsRequest;


        public event SetEstateTerrainDetailTextures OnSetEstateTerrainDetailTextures;

        public event SetEstateTerrainTextureHeights OnSetEstateTerrainTextureHeights;

        public event CommitEstateTerrainTextureRequest OnCommitEstateTerrainTextureRequest;

        public event SetRegionTerrainSettings OnSetRegionTerrainSettings;

        public event EstateRestartSimRequest OnEstateRestartSimRequest;

        public event EstateChangeCovenantRequest OnEstateChangeCovenantRequest;

        public event UpdateEstateAccessDeltaRequest OnUpdateEstateAccessDeltaRequest;

        public event SimulatorBlueBoxMessageRequest OnSimulatorBlueBoxMessageRequest;

        public event EstateBlueBoxMessageRequest OnEstateBlueBoxMessageRequest;

        public event EstateDebugRegionRequest OnEstateDebugRegionRequest;

        public event EstateTeleportOneUserHomeRequest OnEstateTeleportOneUserHomeRequest;

        public event EstateTeleportAllUsersHomeRequest OnEstateTeleportAllUsersHomeRequest;

        public event UUIDNameRequest OnUUIDGroupNameRequest;

        public event RegionHandleRequest OnRegionHandleRequest;

        public event ParcelInfoRequest OnParcelInfoRequest;

        public event RequestObjectPropertiesFamily OnObjectGroupRequest;

        public event ScriptReset OnScriptReset;

        public event GetScriptRunning OnGetScriptRunning;

        public event SetScriptRunning OnSetScriptRunning;


        public event ActivateGestures OnActivateGestures;

        public event DeactivateGestures OnDeactivateGestures;

        public event ObjectOwner OnObjectOwner;

        public event DirPlacesQuery OnDirPlacesQuery;

        public event DirFindQuery OnDirFindQuery;

        public event DirLandQuery OnDirLandQuery;

        public event DirPopularQuery OnDirPopularQuery;

        public event DirClassifiedQuery OnDirClassifiedQuery;

        public event EventInfoRequest OnEventInfoRequest;

        public event ParcelSetOtherCleanTime OnParcelSetOtherCleanTime;

        public event MapItemRequest OnMapItemRequest;

        public event OfferCallingCard OnOfferCallingCard;

        public event AcceptCallingCard OnAcceptCallingCard;

        public event DeclineCallingCard OnDeclineCallingCard;

        public event SoundTrigger OnSoundTrigger;

        public event StartLure OnStartLure;

        public event TeleportLureRequest OnTeleportLureRequest;


        public event ClassifiedInfoRequest OnClassifiedInfoRequest;

        public event ClassifiedInfoUpdate OnClassifiedInfoUpdate;

        public event ClassifiedDelete OnClassifiedDelete;

        public event ClassifiedDelete OnClassifiedGodDelete;

        public event EventNotificationAddRequest OnEventNotificationAddRequest;

        public event EventNotificationRemoveRequest OnEventNotificationRemoveRequest;

        public event EventGodDelete OnEventGodDelete;

        public event ParcelDwellRequest OnParcelDwellRequest;

        public event UserInfoRequest OnUserInfoRequest;

        public event UpdateUserInfo OnUpdateUserInfo;

        public event RetrieveInstantMessages OnRetrieveInstantMessages;

        public event PickDelete OnPickDelete;

        public event PickGodDelete OnPickGodDelete;

        public event PickInfoUpdate OnPickInfoUpdate;

        public event AvatarNotesUpdate OnAvatarNotesUpdate;

        public event MuteListRequest OnMuteListRequest;

        public event MuteListEntryUpdate OnUpdateMuteListEntry;

        public event MuteListEntryRemove OnRemoveMuteListEntry;

        public event PlacesQuery OnPlacesQuery;

        public event GrantUserRights OnGrantUserRights;

        public event FreezeUserUpdate OnParcelFreezeUser;

        public event EjectUserUpdate OnParcelEjectUser;

        public event GroupVoteHistoryRequest OnGroupVoteHistoryRequest;

        public event GroupAccountDetailsRequest OnGroupAccountDetailsRequest;

        public event GroupAccountSummaryRequest OnGroupAccountSummaryRequest;

        public event GroupAccountTransactionsRequest OnGroupAccountTransactionsRequest;

        public event AgentCachedTextureRequest OnAgentCachedTextureRequest;

        public event ActivateGroup OnActivateGroup;

        public event GodlikeMessage OnGodlikeMessage;

        public event GodlikeMessage OnEstateTelehubRequest;
#pragma warning restore 0067

        public System.Net.IPEndPoint RemoteEndPoint
        {
            get { return new System.Net.IPEndPoint(System.Net.IPAddress.Parse("127.0.0.1"), 18374); }
        }

        public bool IsLoggingOut
        {
            get
            {
                return false;
            }
            set
            {
                
            }
        }

        public void ProcessInPacket(LibreMetaverse.Packets.Packet NewPack)
        {
            
        }

        private int m_closed;
        /// <summary>How many times <see cref="Close"/> was called.</summary>
        public int ClosedCount { get { return System.Threading.Volatile.Read(ref m_closed); } }

        /// <summary>Raises OnCompleteMovementToRegion as the viewer's <c>CompleteAgentMovement</c> does.</summary>
        public void RaiseCompleteMovement()
        {
            OnCompleteMovementToRegion?.Invoke();
        }

        public void Close()
        {
            System.Threading.Interlocked.Increment(ref m_closed);
            var connClosed = this.OnConnectionClosed;
            if (connClosed != null)
            {
                connClosed(this);
            }
        }

        private string m_kickedWith;
        /// <summary>The message of the last <see cref="Kick"/> (null before one).</summary>
        public string KickedWith { get { return System.Threading.Volatile.Read(ref m_kickedWith); } }

        public void Kick(string message)
        {
            System.Threading.Volatile.Write(ref m_kickedWith, message);
        }

        private string m_kickedEvenIfChild;
        /// <summary>The message of the last <see cref="KickEvenIfChild"/> (null before one).</summary>
        public string KickedEvenIfChildWith { get { return System.Threading.Volatile.Read(ref m_kickedEvenIfChild); } }

        public void KickEvenIfChild(string message)
        {
            System.Threading.Volatile.Write(ref m_kickedEvenIfChild, message);
        }

        public void Start()
        {
            
        }

        public void SendWearables(AvatarWearable[] wearables, int serial)
        {
            
        }

        /// <summary>The owner of every appearance this client was sent, oldest first (ADR 0049 point 2).</summary>
        public readonly System.Collections.Generic.List<LibreMetaverse.UUID> AppearancesSent = new System.Collections.Generic.List<LibreMetaverse.UUID>();

        public void SendAppearance(AvatarAppearance app, Vector3 hover)
        {
            lock (AppearancesSent)
                AppearancesSent.Add(app.Owner);
        }

        public void SendStartPingCheck(byte seq)
        {

        }

        private int m_killsSent;
        /// <summary>How many kills of one object were sent to this viewer (<see cref="SendKillObject"/>).</summary>
        public int KillsSent { get { return System.Threading.Volatile.Read(ref m_killsSent); } }

        public void SendKillObject(ulong regionHandle, uint localID)
        {
            System.Threading.Interlocked.Increment(ref m_killsSent);
            RecordKill(true, new[] { localID });
        }

        public void SendKillObjects(ulong regionHandle, uint[] localIDs)
        {
            RecordKill(true, localIDs);
        }

        public void SendNonPermanentKillObject(ulong regionHandle, uint localID)
        {
            RecordKill(false, new[] { localID });
        }

        public void SendNonPermanentKillObjects(ulong regionHandle, uint[] localIDs)
        {
            RecordKill(false, localIDs);
        }

        /// <summary>One thing the viewer was sent that is about an object or an avatar, in the order it was sent (ADR 0049 point 4): what, the local id and, for a terse update, the position.</summary>
        public readonly struct WireEvent
        {
            public WireEvent(string kind, uint localId, LibreMetaverse.Vector3 position)
            {
                Kind = kind;
                LocalId = localId;
                Position = position;
            }

            /// <summary><c>AvatarData</c>, <c>AvatarTerse</c>, <c>Kill</c> (one that is not permanent), <c>KillPermanent</c>, <c>PrimFull</c> or <c>PrimTerse</c>.</summary>
            public string Kind { get; }
            public uint LocalId { get; }
            public LibreMetaverse.Vector3 Position { get; }

            public override string ToString()
            {
                return Kind + " " + LocalId;
            }
        }

        /// <summary>Everything this viewer was sent about an avatar or a prim, oldest first: the order is what the transitions of ADR 0049 point 4 are tested on.</summary>
        public readonly System.Collections.Generic.List<WireEvent> Wire = new System.Collections.Generic.List<WireEvent>();

        /// <summary>The local ids of every kill this viewer was sent, in order, one list for each message; true for a permanent one.</summary>
        public readonly System.Collections.Generic.List<(bool Permanent, uint[] LocalIds)> KillMessages = new System.Collections.Generic.List<(bool, uint[])>();

        private static uint LocalIdOf(object part)
        {
            return part is Halcyon.Region.Framework.Scenes.SceneObjectPart sop ? sop.LocalId : 0u;
        }

        private void RecordKill(bool permanent, uint[] localIds)
        {
            lock (Wire)
            {
                KillMessages.Add((permanent, (uint[])localIds.Clone()));
                foreach (uint id in localIds)
                    Wire.Add(new WireEvent(permanent ? "KillPermanent" : "Kill", id, LibreMetaverse.Vector3.Zero));
            }
        }

        /// <summary>The events of the wire about one local id, oldest first.</summary>
        public System.Collections.Generic.List<WireEvent> WireOf(params uint[] localIds)
        {
            lock (Wire)
                return Wire.FindAll(e => System.Array.IndexOf(localIds, e.LocalId) >= 0);
        }

        /// <summary>Every animation set this client was sent about an avatar: the avatar, the animation ids (the default one first) and the objects they came from.</summary>
        public readonly System.Collections.Generic.List<(LibreMetaverse.UUID Avatar, LibreMetaverse.UUID[] Animations, LibreMetaverse.UUID[] Objects)> AnimationsSent
            = new System.Collections.Generic.List<(LibreMetaverse.UUID, LibreMetaverse.UUID[], LibreMetaverse.UUID[])>();

        public void SendAnimations(LibreMetaverse.UUID[] animID, int[] seqs, LibreMetaverse.UUID sourceAgentId, LibreMetaverse.UUID[] objectIDs)
        {
            lock (AnimationsSent)
                AnimationsSent.Add((sourceAgentId, animID == null ? null : (LibreMetaverse.UUID[])animID.Clone(), objectIDs == null ? null : (LibreMetaverse.UUID[])objectIDs.Clone()));
        }

        /// <summary>Every ObjectAnimation this client was sent: the prim and the whole list of animation ids.</summary>
        public readonly System.Collections.Generic.List<(LibreMetaverse.UUID ObjectId, LibreMetaverse.UUID[] Animations, int[] Sequences)> ObjectAnimationsSent
            = new System.Collections.Generic.List<(LibreMetaverse.UUID, LibreMetaverse.UUID[], int[])>();

        public void SendObjectAnimation(LibreMetaverse.UUID objectId, LibreMetaverse.UUID[] animIDs, int[] seqs)
        {
            lock (ObjectAnimationsSent)
                ObjectAnimationsSent.Add((objectId, animIDs, seqs));
        }

        /// <summary>Every GenericStreamingMessage this client was sent: the method and its data.</summary>
        public readonly System.Collections.Generic.List<(ushort Method, byte[] Data)> GenericStreamingMessagesSent
            = new System.Collections.Generic.List<(ushort, byte[])>();

        public void SendGenericStreamingMessage(ushort method, byte[] data)
        {
            lock (GenericStreamingMessagesSent)
                GenericStreamingMessagesSent.Add((method, data));
        }

        /// <summary>The region handshakes sent to this client (the arguments of each), oldest first.</summary>
        public List<RegionHandshakeArgs> RegionHandshakes { get; } = new List<RegionHandshakeArgs>();

        public void SendRegionHandshake(RegionInfo regionInfo, RegionHandshakeArgs args)
        {
            lock (RegionHandshakes)
                RegionHandshakes.Add(args);
        }

        /// <summary>The viewer's <c>texturedetail</c> estate message, as the client stack hands it on (handoff brief 61): the parsed entries, one event.</summary>
        public void RaiseTerrainDetailTextures(IReadOnlyList<KeyValuePair<int, LibreMetaverse.UUID>> entries)
        {
            OnSetEstateTerrainDetailTextures?.Invoke(this, entries);
        }

        /// <summary>The chat lines sent to this client, in order (what its viewer would show).</summary>
        public List<ChatLine> ChatLines { get; } = new List<ChatLine>();

        public readonly record struct ChatLine(string Message, byte Type, LibreMetaverse.Vector3 FromPos, string FromName, LibreMetaverse.UUID FromAgentID, LibreMetaverse.UUID OwnerID, byte Source);

        public void SendChatMessage(string message, byte type, LibreMetaverse.Vector3 fromPos, string fromName, LibreMetaverse.UUID fromAgentID, LibreMetaverse.UUID ownerID, byte source, byte audible)
        {
            lock (ChatLines)
                ChatLines.Add(new ChatLine(message, type, fromPos, fromName, fromAgentID, ownerID, source));
        }

        /// <summary>The instant messages sent to this client.</summary>
        public List<GridInstantMessage> InstantMessages { get; } = new List<GridInstantMessage>();

        public void SendInstantMessage(GridInstantMessage im)
        {
            InstantMessages.Add(im);
        }

        /// <summary>Raises OnRetrieveInstantMessages as if the viewer had asked for its offline messages (a login does).</summary>
        public void RaiseRetrieveInstantMessages()
        {
            OnRetrieveInstantMessages?.Invoke(this);
        }

        /// <summary>Raises OnInstantMessage as if the viewer had sent the message.</summary>
        public void RaiseInstantMessage(GridInstantMessage im)
        {
            OnInstantMessage?.Invoke(this, im);
        }

        public void SendGenericMessage(string method, List<string> message)
        {
            
        }

        public void SendLayerData(float[] map)
        {
            
        }

        public void SendLayerData(int px, int py, float[] map)
        {
            
        }

        public void SendWindData(LibreMetaverse.Vector2[] windSpeeds)
        {
            
        }

        public void SendCloudData(float[] cloudCover)
        {
            
        }

        private int m_movedIntoRegion;
        /// <summary>How many times the viewer was told it is in the region (<c>AgentMovementComplete</c>).</summary>
        public int MovedIntoRegion { get { return System.Threading.Volatile.Read(ref m_movedIntoRegion); } }

        public void MoveAgentIntoRegion(RegionInfo regInfo, LibreMetaverse.Vector3 pos, LibreMetaverse.Vector3 look)
        {
            System.Threading.Interlocked.Increment(ref m_movedIntoRegion);
        }

        public void InformClientOfNeighbour(ulong neighbourHandle, System.Net.IPEndPoint neighbourExternalEndPoint)
        {
            
        }

        public AgentCircuitData RequestClientInfo()
        {
            AgentCircuitData agentData = new AgentCircuitData();

            agentData.AgentID = AgentId;
            // agentData.Appearance
            // agentData.BaseFolder
            agentData.CapsPath = LibreMetaverse.UUID.Random().ToString();
            agentData.child = false;
            agentData.CircuitCode = 100;
            agentData.ClientVersion = "Test Client";
            agentData.FirstName = "Mock";
            // agentData.InventoryFolder
            agentData.LastName = "User";
            agentData.SecureSessionID = LibreMetaverse.UUID.Random();
            agentData.SessionID = LibreMetaverse.UUID.Random();

            return agentData;
        }

        public void SendMapBlock(List<MapBlockData> mapBlocks, uint flag)
        {
            
        }

        /// <summary>The destination of each local teleport sent, in order.</summary>
        public List<(LibreMetaverse.Vector3 Position, LibreMetaverse.Vector3 LookAt, uint Flags)> LocalTeleports { get; } = new List<(LibreMetaverse.Vector3, LibreMetaverse.Vector3, uint)>();

        public void SendLocalTeleport(LibreMetaverse.Vector3 position, LibreMetaverse.Vector3 lookAt, uint flags)
        {
            LocalTeleports.Add((position, lookAt, flags));
        }

        /// <summary>The reason of each teleport failure sent, in order.</summary>
        public List<string> TeleportFailures { get; } = new List<string>();

        public void SendTeleportFailed(string reason)
        {
            TeleportFailures.Add(reason);
        }

        private int m_teleportLocationStarts;
        /// <summary>How many times the viewer was told a teleport starts (<see cref="SendTeleportLocationStart"/>).</summary>
        public int TeleportLocationStarts { get { return System.Threading.Volatile.Read(ref m_teleportLocationStarts); } }

        public void SendTeleportLocationStart()
        {
            System.Threading.Interlocked.Increment(ref m_teleportLocationStarts);
        }


        public void SendPayPrice(LibreMetaverse.UUID objectID, int[] payPrice)
        {
            
        }

        /// <summary>Every full avatar update this client was sent: the avatar, its local id and its parent's.</summary>
        public List<(LibreMetaverse.UUID Avatar, uint LocalId, uint ParentId)> AvatarDataSent { get; } = new List<(LibreMetaverse.UUID, uint, uint)>();

        /// <summary>How many full updates of <paramref name="avatar"/> this client was sent.</summary>
        public int AvatarDataSentOf(LibreMetaverse.UUID avatar)
        {
            lock (AvatarDataSent)
                return AvatarDataSent.FindAll(a => a.Avatar == avatar).Count;
        }

        /// <summary>The rotation of the last full avatar update this client was sent (identity before any).</summary>
        public LibreMetaverse.Quaternion LastAvatarDataRotation { get; private set; } = LibreMetaverse.Quaternion.Identity;

        /// <summary>The rotation of the last avatar terse update this client was sent (identity before any).</summary>
        public LibreMetaverse.Quaternion LastAvatarTerseRotation { get; private set; } = LibreMetaverse.Quaternion.Identity;

        public void SendAvatarData(ulong regionHandle, string firstName, string lastName, string grouptitle, LibreMetaverse.UUID avatarID, uint avatarLocalID, 
            LibreMetaverse.Vector3 Pos, byte[] textureEntry, uint parentID, LibreMetaverse.Quaternion rotation, LibreMetaverse.Vector4 collisionPlane, 
            LibreMetaverse.Vector3 velocity, bool immediate)
        {
            LastAvatarDataRotation = rotation;
            lock (Wire)
            {
                lock (AvatarDataSent)
                    AvatarDataSent.Add((avatarID, avatarLocalID, parentID));
                Wire.Add(new WireEvent("AvatarData", avatarLocalID, Pos));
            }
        }

        public void SendAvatarTerseUpdate(ulong regionHandle, ushort timeDilation, uint localID, LibreMetaverse.Vector3 position, LibreMetaverse.Vector3 velocity, LibreMetaverse.Vector3 acceleration, LibreMetaverse.Quaternion rotation, LibreMetaverse.UUID agentid, LibreMetaverse.Vector4 collisionPlane)
        {
            LastAvatarTerseRotation = rotation;
            System.Threading.Interlocked.Increment(ref m_avatarTerseUpdates);
            lock (Wire)
            {
                lock (AvatarTersesSent)
                    AvatarTersesSent.Add((agentid, localID, position));
                Wire.Add(new WireEvent("AvatarTerse", localID, position));
            }
        }

        /// <summary>Every terse update of an avatar this client was sent: the avatar, its local id and the position, oldest first (ADR 0049 point 2).</summary>
        public readonly System.Collections.Generic.List<(LibreMetaverse.UUID Avatar, uint LocalId, LibreMetaverse.Vector3 Position)> AvatarTersesSent
            = new System.Collections.Generic.List<(LibreMetaverse.UUID, uint, LibreMetaverse.Vector3)>();

        private int m_avatarTerseUpdates;

        /// <summary>How many terse updates of an avatar this client was sent.</summary>
        public int AvatarTerseUpdatesSent { get { return System.Threading.Volatile.Read(ref m_avatarTerseUpdates); } }

        /// <summary>Every coarse location list this client was sent: the avatars and their positions (copies), oldest first (ADR 0049 point 2).</summary>
        public readonly System.Collections.Generic.List<(LibreMetaverse.UUID[] Users, LibreMetaverse.Vector3[] Locations)> CoarseLocationsSent
            = new System.Collections.Generic.List<(LibreMetaverse.UUID[], LibreMetaverse.Vector3[])>();

        public void SendCoarseLocationUpdate(List<LibreMetaverse.UUID> users, List<LibreMetaverse.Vector3> CoarseLocations)
        {
            lock (CoarseLocationsSent)
                CoarseLocationsSent.Add((users.ToArray(), CoarseLocations.ToArray()));
        }

        public void AttachObject(uint localID, LibreMetaverse.Quaternion rotation, byte attachPoint, LibreMetaverse.UUID ownerID)
        {
            
        }

        public void SetChildAgentThrottle(byte[] throttle)
        {
            
        }

        /// <summary>Every prim this client was sent a full update for (the part, as the scene gave it).</summary>
        public readonly System.Collections.Generic.List<object> PrimitivesSent = new System.Collections.Generic.List<object>();

        /// <summary>The update flags each prim of <see cref="PrimitivesSent"/> was sent with (the part, as the scene gave it, and the flags): a prim sent "without its sound" carries <c>PrimUpdateFlags.WithoutSound</c>.</summary>
        public readonly System.Collections.Generic.List<(object Part, PrimUpdateFlags Flags)> PrimitiveUpdateFlags = new System.Collections.Generic.List<(object, PrimUpdateFlags)>();

        public void SendPrimitiveToClient(object sop, uint clientFlags, LibreMetaverse.Vector3 lpos, PrimUpdateFlags updateFlags)
        {
            lock (Wire)
            {
                lock (PrimitivesSent)
                    PrimitivesSent.Add(sop);
                lock (PrimitiveUpdateFlags)
                    PrimitiveUpdateFlags.Add((sop, updateFlags));
                Wire.Add(new WireEvent("PrimFull", LocalIdOf(sop), lpos));
            }
        }

        /// <summary>Every prim this client was sent a full update for at once, without the queue (the part, as the scene gave it).</summary>
        public readonly System.Collections.Generic.List<object> PrimitivesSentImmediately = new System.Collections.Generic.List<object>();

        public void SendPrimitiveToClientImmediate(object sop, uint clientFlags, LibreMetaverse.Vector3 lpos)
        {
            lock (Wire)
            {
                lock (PrimitivesSentImmediately)
                    PrimitivesSentImmediately.Add(sop);
                Wire.Add(new WireEvent("PrimFull", LocalIdOf(sop), lpos));
            }
        }

        /// <summary>Every prim this client was sent a terse update for (the part, as the scene gave it).</summary>
        public readonly System.Collections.Generic.List<object> PrimTersesSent = new System.Collections.Generic.List<object>();

        public void SendPrimTerseUpdate(object sop)
        {
            lock (Wire)
            {
                lock (PrimTersesSent)
                    PrimTersesSent.Add(sop);
                Wire.Add(new WireEvent("PrimTerse", LocalIdOf(sop), LibreMetaverse.Vector3.Zero));
            }
        }

        public void SendInventoryFolderDetails(LibreMetaverse.UUID ownerID, InventoryFolderBase folder, List<InventoryItemBase> items, List<InventoryFolderBase> folders, bool fetchFolders, bool fetchItems)
        {
            
        }

        public void FlushPrimUpdates()
        {
            
        }

        /// <summary>The items sent to this client as an item's details (a viewer that must see what is stored).</summary>
        public List<InventoryItemBase> InventoryItemDetails { get; } = new List<InventoryItemBase>();

        public void SendInventoryItemDetails(LibreMetaverse.UUID ownerID, InventoryItemBase item)
        {
            InventoryItemDetails.Add(item);
        }

        /// <summary>The items sent to this client as created or updated.</summary>
        public List<InventoryItemBase> InventoryItemUpdates { get; } = new List<InventoryItemBase>();

        /// <summary>When set, <see cref="SendInventoryItemCreateUpdate"/> throws it (tests: a viewer send that fails after the item was stored).</summary>
        public System.Exception SendInventoryItemCreateUpdateFailure { get; set; }

        /// <summary>When set, <see cref="SendInventoryItemCreateUpdate"/> calls it first (tests: act in the window between an item being stored for this avatar and whatever the region does next).</summary>
        public System.Action<InventoryItemBase> SendInventoryItemCreateUpdateHook { get; set; }

        public void SendInventoryItemCreateUpdate(InventoryItemBase Item, uint callbackId)
        {
            SendInventoryItemCreateUpdateHook?.Invoke(Item);
            if (SendInventoryItemCreateUpdateFailure != null)
                throw SendInventoryItemCreateUpdateFailure;
            InventoryItemUpdates.Add(Item);
        }

        public void SendRemoveInventoryItem(LibreMetaverse.UUID itemID)
        {
            
        }

        public void SendTakeControls(int controls, bool TakeControls, bool passToAgent)
        {
            
        }
        public void SendTakeControls2(int controls1, bool takeControls1, bool passToAgent1,
                                      int controls2, bool takeControls2, bool passToAgent2)
        {
        }

        public void SendTaskInventory(LibreMetaverse.UUID taskID, short serial, byte[] fileName)
        {
            
        }

        public void SendBulkUpdateInventory(InventoryNodeBase node)
        {
            
        }

        public void SendXferPacket(ulong xferID, uint packet, byte[] data)
        {
            
        }

        public void SendEconomyData(float EnergyEfficiency, int ObjectCapacity, int ObjectCount, int PriceEnergyUnit, int PriceGroupCreate, int PriceObjectClaim, float PriceObjectRent, float PriceObjectScaleFactor, int PriceParcelClaim, float PriceParcelClaimFactor, int PriceParcelRent, int PricePublicObjectDecay, int PricePublicObjectDelete, int PriceRentLight, int PriceUpload, int TeleportMinPrice, float TeleportPriceExponent)
        {
            EconomyDataSent = true;
            EconomyObjectCapacity = ObjectCapacity;
        }

        /// <summary>True once <see cref="SendEconomyData"/> was called, with the capacity of the last call in <see cref="EconomyObjectCapacity"/>.</summary>
        public bool EconomyDataSent { get; private set; }

        public int EconomyObjectCapacity { get; private set; }

        /// <summary>Raises <c>OnEconomyDataRequest</c> as the viewer's request does.</summary>
        public void RaiseEconomyDataRequest(LibreMetaverse.UUID agentId)
        {
            OnEconomyDataRequest?.Invoke(this, agentId);
        }

        public void SendAvatarPickerReply(AvatarPickerReplyAgentDataArgs AgentData, List<AvatarPickerReplyDataArgs> Data)
        {
            
        }

        public void SendAgentDataUpdate(LibreMetaverse.UUID agentid, LibreMetaverse.UUID activegroupid, string firstname, string lastname, ulong grouppowers, string groupname, string grouptitle)
        {
            
        }

        /// <summary>The sounds the region told this client to load ahead, in order (the object, the sound).</summary>
        public List<(LibreMetaverse.UUID ObjectId, LibreMetaverse.UUID SoundId)> PreloadedSounds { get; } = new List<(LibreMetaverse.UUID, LibreMetaverse.UUID)>();

        public void SendPreLoadSound(LibreMetaverse.UUID objectID, LibreMetaverse.UUID ownerID, LibreMetaverse.UUID soundID)
        {
            PreloadedSounds.Add((objectID, soundID));
        }

        /// <summary>The owner and object ids the region put on a triggered sound it sent this client, in order.</summary>
        public List<(LibreMetaverse.UUID Owner, LibreMetaverse.UUID Object)> TriggeredSoundSpeakers { get; } = new List<(LibreMetaverse.UUID, LibreMetaverse.UUID)>();

        /// <summary>What the viewer does when its resident plays a gesture's sound, a sound from inventory or takes a snapshot: it sends a sound trigger with ids the region does not trust.</summary>
        public void RaiseSoundTrigger(LibreMetaverse.UUID soundId, LibreMetaverse.UUID owner, LibreMetaverse.UUID obj, LibreMetaverse.UUID parent, float gain, LibreMetaverse.Vector3 position, ulong handle)
        {
            OnSoundTrigger?.Invoke(soundId, owner, obj, parent, gain, position, handle);
        }

        /// <summary>The attached sounds the region sent this client, in order.</summary>
        public List<(LibreMetaverse.UUID SoundId, LibreMetaverse.UUID ObjectId, float Gain, byte Flags)> AttachedSounds { get; } = new List<(LibreMetaverse.UUID, LibreMetaverse.UUID, float, byte)>();

        /// <summary>The triggered sounds the region sent this client, in order.</summary>
        public List<(LibreMetaverse.UUID SoundId, LibreMetaverse.UUID ObjectId, LibreMetaverse.UUID ParentId, LibreMetaverse.Vector3 Position, float Gain)> TriggeredSounds { get; } = new List<(LibreMetaverse.UUID, LibreMetaverse.UUID, LibreMetaverse.UUID, LibreMetaverse.Vector3, float)>();

        /// <summary>The gain changes of attached sounds the region sent this client, in order.</summary>
        public List<(LibreMetaverse.UUID ObjectId, float Gain)> SoundGainChanges { get; } = new List<(LibreMetaverse.UUID, float)>();

        public void SendPlayAttachedSound(LibreMetaverse.UUID soundID, LibreMetaverse.UUID objectID, LibreMetaverse.UUID ownerID, float gain, byte flags)
        {
            AttachedSounds.Add((soundID, objectID, gain, flags));
        }

        public void SendTriggeredSound(LibreMetaverse.UUID soundID, LibreMetaverse.UUID ownerID, LibreMetaverse.UUID objectID, LibreMetaverse.UUID parentID, ulong handle, LibreMetaverse.Vector3 position, float gain)
        {
            TriggeredSounds.Add((soundID, objectID, parentID, position, gain));
            TriggeredSoundSpeakers.Add((ownerID, objectID));
        }

        public void SendAttachedSoundGainChange(LibreMetaverse.UUID objectID, float gain)
        {
            SoundGainChanges.Add((objectID, gain));
        }

        /// <summary>The names the region answered to name requests, in order.</summary>
        public List<(LibreMetaverse.UUID Id, string First, string Last)> NameReplies { get; } = new List<(LibreMetaverse.UUID, string, string)>();

        public void SendNameReply(LibreMetaverse.UUID profileId, string firstname, string lastname)
        {
            NameReplies.Add((profileId, firstname, lastname));
        }

        public void SendAlertMessage(string message)
        {
            
        }

        public void SendAlertMessage(string message, string infoMessage, OSD extraParams)
        {
            /* no op */
        }

        /// <summary>The alert messages sent to this client.</summary>
        public List<string> Alerts { get; } = new List<string>();

        public void SendAgentAlertMessage(string message, bool modal)
        {
            Alerts.Add(message);
        }

        public void SendLoadURL(string objectname, LibreMetaverse.UUID objectID, LibreMetaverse.UUID ownerID, bool groupOwned, string message, string url)
        {
            
        }

        public void SendDialog(string objectname, LibreMetaverse.UUID objectID, LibreMetaverse.UUID ownerID, string ownerFirstname, string ownerLastname, string msg, LibreMetaverse.UUID textureID, int ch, string[] buttonlabels)
        {
            
        }

        public bool AddMoney(int debit)
        {
            return true;
        }

        public void SendSunPos(LibreMetaverse.Vector3 sunPos, LibreMetaverse.Vector3 sunVel, ulong CurrentTime, uint SecondsPerSunCycle, uint SecondsPerYear, float OrbitalPosition)
        {
            
        }

        /// <summary>Every viewer effect this client was sent: the blocks of each message, oldest first (ADR 0049 point 2).</summary>
        public readonly System.Collections.Generic.List<LibreMetaverse.Packets.ViewerEffectPacket.EffectBlock[]> ViewerEffectsSent = new System.Collections.Generic.List<LibreMetaverse.Packets.ViewerEffectPacket.EffectBlock[]>();

        public void SendViewerEffect(LibreMetaverse.Packets.ViewerEffectPacket.EffectBlock[] effectBlocks)
        {
            lock (ViewerEffectsSent)
                ViewerEffectsSent.Add(effectBlocks);
        }

        public void SendViewerTime(int phase)
        {
            
        }

        public LibreMetaverse.UUID GetDefaultAnimation(string name)
        {
            return LibreMetaverse.UUID.Zero;
        }

        public void SendAvatarProperties(LibreMetaverse.UUID avatarID, string aboutText, string bornOn, byte[] charterMember, string flAbout, uint flags, LibreMetaverse.UUID flImageID, LibreMetaverse.UUID imageID, string profileURL, LibreMetaverse.UUID partnerID)
        {
            
        }

        public void SendAvatarInterests(LibreMetaverse.UUID avatarID, uint skillsMask, string skillsText, uint wantToMask, string wantToText, string languagesText)
        {
            
        }

        /// <summary>The permission questions scripts put to this avatar, in order (the question is the mask asked for).</summary>
        public System.Collections.Generic.List<(LibreMetaverse.UUID TaskId, LibreMetaverse.UUID ItemId, int Question)> ScriptQuestions { get; } = new System.Collections.Generic.List<(LibreMetaverse.UUID, LibreMetaverse.UUID, int)>();

        public void SendScriptQuestion(LibreMetaverse.UUID taskID, string taskName, string ownerName, LibreMetaverse.UUID itemID, int question)
        {
            ScriptQuestions.Add((taskID, itemID, question));
        }

        /// <summary>What a viewer does when its user answers a permission question: the answer is whatever mask the viewer sends, asked for or not.</summary>
        public void AnswerScript(LibreMetaverse.UUID taskID, LibreMetaverse.UUID itemID, int answer)
        {
            OnScriptAnswer?.Invoke(this, taskID, itemID, answer);
        }

        /// <summary>The health values this viewer was sent in <c>HealthMessage</c>, in order.</summary>
        public List<float> HealthsSent { get; } = new List<float>();

        /// <summary>Run for each health message, with its value (a test that notes when it came).</summary>
        public System.Action<float> OnHealthSent { get; set; }

        public void SendHealth(float health)
        {
            lock (HealthsSent)
                HealthsSent.Add(health);
            OnHealthSent?.Invoke(health);
        }

        public void SendEstateUUIDList(LibreMetaverse.UUID invoice, int whichList, LibreMetaverse.UUID[] UUIDList, uint estateID)
        {
            
        }

        public void SendBannedUserList(LibreMetaverse.UUID invoice, EstateBan[] banlist, uint estateID)
        {
            
        }

        public void SendRegionInfoToEstateMenu(RegionInfoForEstateMenuArgs args)
        {
            
        }

        public void SendEstateCovenantInformation(LibreMetaverse.UUID covenant, uint lastUpdated)
        {
            
        }

        public void SendDetailedEstateData(LibreMetaverse.UUID invoice, string estateName, uint estateID, uint parentEstate, uint estateFlags, uint sunPosition, LibreMetaverse.UUID covenant, uint covenantLastUpdated, string abuseEmail, LibreMetaverse.UUID estateOwner)
        {
            
        }

        /// <summary>The parcel properties the viewer was sent: the request result (a parcel's entry refusal for a ban line, 0 for the parcel the avatar is on) and the parcel.</summary>
        public readonly List<(int RequestResult, LandData Parcel)> LandPropertiesSent = new List<(int, LandData)>();

        public void SendLandProperties(int sequence_id, bool snap_selection, int request_result, LandData landData, float simObjectBonusFactor, int parcelObjectCapacity, int simObjectCapacity, uint regionFlags)
        {
            lock (LandPropertiesSent)
                LandPropertiesSent.Add((request_result, landData));
        }

        /// <summary>What the viewer was sent of a parcel's pass and ban lists: the kind (1 pass, 2 ban) and the entries, one call each.</summary>
        public readonly List<KeyValuePair<uint, List<LibreMetaverse.ParcelAccessEntry>>> SentLandAccessLists = new List<KeyValuePair<uint, List<LibreMetaverse.ParcelAccessEntry>>>();

        public void SendLandAccessListData(List<LibreMetaverse.ParcelAccessEntry> entries, uint accessFlag, int localLandID)
        {
            SentLandAccessLists.Add(new KeyValuePair<uint, List<LibreMetaverse.ParcelAccessEntry>>(accessFlag, new List<LibreMetaverse.ParcelAccessEntry>(entries)));
        }

        public void SendForceClientSelectObjects(List<uint> objectIDs)
        {
            
        }

        public void SendLandObjectOwners(LandData land, List<LibreMetaverse.UUID> groups, Dictionary<LibreMetaverse.UUID, int> ownersAndCount)
        {
            
        }

        public void SendLandParcelOverlay(byte[] data, int sequence_id)
        {
            
        }

        public void SendParcelMediaCommand(uint flags, ParcelMediaCommandEnum command, float time)
        {
            
        }

        public void SendParcelMediaUpdate(string mediaUrl, LibreMetaverse.UUID mediaTextureID, byte autoScale, string mediaType, string mediaDesc, int mediaWidth, int mediaHeight, byte mediaLoop)
        {
            
        }

        /// <summary>What the region told the viewer about the uploads it completed: the asset type, whether it worked, and the asset's ID.</summary>
        public List<(sbyte Type, bool Success, LibreMetaverse.UUID Asset)> UploadsCompleted { get; } = new List<(sbyte, bool, LibreMetaverse.UUID)>();

        public void SendAssetUploadCompleteMessage(sbyte AssetType, bool Success, LibreMetaverse.UUID AssetFullID)
        {
            UploadsCompleted.Add((AssetType, Success, AssetFullID));
        }

        public void SendConfirmXfer(ulong xferID, uint PacketID)
        {
            
        }

        public void SendXferRequest(ulong XferID, short AssetType, LibreMetaverse.UUID vFileID, byte FilePath, byte[] FileName)
        {
            
        }

        public void SendInitiateDownload(string simFileName, string clientFileName)
        {
            
        }

        public void SendImageFirstPart(ushort numParts, LibreMetaverse.UUID ImageUUID, uint ImageSize, byte[] ImageData, byte imageCodec)
        {
            ImageFirstPartsSent++;
        }

        public void SendImageNextPart(ushort partNumber, LibreMetaverse.UUID imageUuid, byte[] imageData)
        {
            ImageNextPartsSent++;
        }

        public void SendImageNotFound(LibreMetaverse.UUID imageid)
        {
            
        }

        public void SendDisableSimulator()
        {
            
        }

        /// <summary>Every statistics message this client was sent, oldest first (ADR 0049 point 2).</summary>
        public readonly System.Collections.Generic.List<SimStats> SimStatsSent = new System.Collections.Generic.List<SimStats>();

        public void SendSimStats(SimStats stats)
        {
            lock (SimStatsSent)
                SimStatsSent.Add(stats);
        }

        /// <summary>The object of every family property reply this client was sent, oldest first (ADR 0049 point 2).</summary>
        public readonly System.Collections.Generic.List<LibreMetaverse.UUID> ObjectFamiliesSent = new System.Collections.Generic.List<LibreMetaverse.UUID>();

        public void SendObjectPropertiesFamilyData(uint RequestFlags, LibreMetaverse.UUID ObjectUUID, LibreMetaverse.UUID OwnerID, LibreMetaverse.UUID GroupID, uint BaseMask, uint OwnerMask, uint GroupMask, uint EveryoneMask, uint NextOwnerMask, int OwnershipCost, byte SaleType, int SalePrice, uint Category, LibreMetaverse.UUID LastOwnerID, string ObjectName, string Description)
        {
            lock (ObjectFamiliesSent)
                ObjectFamiliesSent.Add(ObjectUUID);
        }

        /// <summary>The object of every property reply this client was sent, oldest first (ADR 0049 point 2).</summary>
        public readonly System.Collections.Generic.List<LibreMetaverse.UUID> ObjectPropertiesSent = new System.Collections.Generic.List<LibreMetaverse.UUID>();

        public void SendObjectPropertiesReply(LibreMetaverse.UUID ItemID, ulong CreationDate, LibreMetaverse.UUID CreatorUUID, LibreMetaverse.UUID FolderUUID, LibreMetaverse.UUID FromTaskUUID, LibreMetaverse.UUID GroupUUID, short InventorySerial, LibreMetaverse.UUID LastOwnerUUID, LibreMetaverse.UUID ObjectUUID, LibreMetaverse.UUID OwnerUUID, string TouchTitle, byte[] TextureID, string SitTitle, string ItemName, string ItemDescription, uint OwnerMask, uint NextOwnerMask, uint GroupMask, uint EveryoneMask, uint BaseMask, uint FoldedOwnerMask, uint FoldedNextOwnerMask, byte saleType, int salePrice)
        {
            lock (ObjectPropertiesSent)
                ObjectPropertiesSent.Add(ObjectUUID);
        }

        public void SendAgentOffline(LibreMetaverse.UUID[] agentIDs)
        {
            
        }

        public void SendAgentOnline(LibreMetaverse.UUID[] agentIDs)
        {
            
        }

        public void SendSitResponse(LibreMetaverse.UUID TargetID, LibreMetaverse.Vector3 OffsetPos, LibreMetaverse.Quaternion SitOrientation, bool autopilot, LibreMetaverse.Vector3 CameraAtOffset, LibreMetaverse.Vector3 CameraEyeOffset, bool ForceMouseLook)
        {
            
        }

        public void SendAdminResponse(LibreMetaverse.UUID Token, uint AdminLevel)
        {
            
        }

        /// <summary>Every group membership list sent to this client as an AgentGroupDataUpdate (the UDP one).</summary>
        public List<GroupMembershipData[]> GroupMembershipSent { get; } = new List<GroupMembershipData[]>();

        public void SendGroupMembership(GroupMembershipData[] GroupMembership)
        {
            GroupMembershipSent.Add(GroupMembership);
        }

        public void SendGroupNameReply(LibreMetaverse.UUID groupLLUID, string GroupName)
        {
            
        }

        public void SendJoinGroupReply(LibreMetaverse.UUID groupID, bool success)
        {
            
        }

        public void SendEjectGroupMemberReply(LibreMetaverse.UUID agentID, LibreMetaverse.UUID groupID, bool success)
        {
            
        }

        public void SendLeaveGroupReply(LibreMetaverse.UUID groupID, bool success)
        {
            
        }

        public void SendCreateGroupReply(LibreMetaverse.UUID groupID, bool success, string message)
        {
            
        }

        public void SendLandStatReply(uint reportType, uint requestFlags, uint resultCount, List<LandStatReportItem> lsrpl)
        {
            
        }

        public void SendScriptRunningReply(LibreMetaverse.UUID objectID, LibreMetaverse.UUID itemID, bool running)
        {
            
        }

        public void SendAsset(AssetBase asset, AssetRequestInfo req)
        {
            
        }

        public void SendTexture(AssetBase TextureAsset)
        {
            
        }

        public byte[] GetThrottlesPacked(float multiplier)
        {
            return new byte[0];
        }

#pragma warning disable CS0067 // Part of IClientAPI; the mock never raises it.
        public event ViewerEffectEventHandler OnViewerEffect;
#pragma warning restore CS0067

        public event Action<IClientAPI> OnLogout;

        /// <summary>The viewer's <c>LogoutRequest</c>: what the client stack raises for a deliberate logout.</summary>
        public void RaiseLogout()
        {
            OnLogout?.Invoke(this);
        }

        public event Action<IClientAPI> OnConnectionClosed;

        public void SendBlueBoxMessage(LibreMetaverse.UUID FromAvatarID, string FromAvatarName, string Message)
        {
            
        }

        public void SendLogoutPacket()
        {
            
        }

        public void SetClientInfo(ClientInfo info)
        {
            
        }

        public void SetClientOption(string option, string value)
        {
            
        }

        public string GetClientOption(string option)
        {
            return String.Empty;
        }

        public void SendSetFollowCamProperties(LibreMetaverse.UUID objectID, Dictionary<int, float> parameters)
        {
            
        }

        public void SendClearFollowCamProperties(LibreMetaverse.UUID objectID)
        {
            
        }

        public void SendRegionHandle(LibreMetaverse.UUID regoinID, ulong handle)
        {
            
        }

        public void SendParcelInfo(RegionInfo info, LandData land, LibreMetaverse.UUID parcelID, uint x, uint y)
        {
            
        }

        /// <summary>What a script asked this viewer to show on the map (llMapDestination, llMapBeacon).</summary>
        public System.Collections.Generic.List<(string Object, string Sim, LibreMetaverse.Vector3 Pos, LibreMetaverse.Vector3 LookAt)> ScriptTeleportRequests { get; } =
            new System.Collections.Generic.List<(string, string, LibreMetaverse.Vector3, LibreMetaverse.Vector3)>();

        public void SendScriptTeleportRequest(string objName, string simName, LibreMetaverse.Vector3 pos, LibreMetaverse.Vector3 lookAt)
        {
            ScriptTeleportRequests.Add((objName, simName, pos, lookAt));
        }

        public void SendDirPlacesReply(LibreMetaverse.UUID queryID, DirPlacesReplyData[] data)
        {
            
        }

        public void SendDirPeopleReply(LibreMetaverse.UUID queryID, DirPeopleReplyData[] data)
        {
            
        }

        public void SendDirEventsReply(LibreMetaverse.UUID queryID, DirEventsReplyData[] data)
        {
            
        }

        public void SendDirGroupsReply(LibreMetaverse.UUID queryID, DirGroupsReplyData[] data)
        {
            
        }

        public void SendDirClassifiedReply(LibreMetaverse.UUID queryID, DirClassifiedReplyData[] data)
        {
            
        }

        public void SendDirLandReply(LibreMetaverse.UUID queryID, DirLandReplyData[] data)
        {
            
        }

        public void SendDirPopularReply(LibreMetaverse.UUID queryID, DirPopularReplyData[] data)
        {
            
        }

        public void SendEventInfoReply(EventData info)
        {
            
        }

        /// <summary>Every map item reply this client was sent: the items of each, oldest first (ADR 0049 point 2).</summary>
        public readonly System.Collections.Generic.List<mapItemReply[]> MapItemsSent = new System.Collections.Generic.List<mapItemReply[]>();

        public void SendMapItemReply(mapItemReply[] replies, uint mapitemtype, uint flags)
        {
            lock (MapItemsSent)
                MapItemsSent.Add(replies);
        }

        /// <summary>Every avatar's groups sent to this client: the groups module's update of what a member holds.</summary>
        public List<KeyValuePair<LibreMetaverse.UUID, GroupMembershipData[]>> AvatarGroupsReplies { get; } = new List<KeyValuePair<LibreMetaverse.UUID, GroupMembershipData[]>>();

        public void SendAvatarGroupsReply(LibreMetaverse.UUID avatarID, GroupMembershipData[] data)
        {
            AvatarGroupsReplies.Add(new KeyValuePair<LibreMetaverse.UUID, GroupMembershipData[]>(avatarID, data));
        }

        public void SendOfferCallingCard(LibreMetaverse.UUID srcID, LibreMetaverse.UUID transactionID)
        {
            
        }

        public void SendAcceptCallingCard(LibreMetaverse.UUID transactionID)
        {
            
        }

        public void SendDeclineCallingCard(LibreMetaverse.UUID transactionID)
        {
            
        }

        public void SendTerminateFriend(LibreMetaverse.UUID exFriendID)
        {
            
        }

        public void SendAvatarClassifiedReply(LibreMetaverse.UUID targetID, LibreMetaverse.UUID[] classifiedID, string[] name)
        {
            
        }

        public void SendAvatarInterestsReply(LibreMetaverse.UUID avatarID, uint skillsMask, string skillsText, uint wantToMask, string wantToTask, string languagesText)
        {
            
        }

        public void SendClassifiedInfoReply(LibreMetaverse.UUID classifiedID, LibreMetaverse.UUID creatorID, uint creationDate, uint expirationDate, uint category, string name, string description, LibreMetaverse.UUID parcelID, uint parentEstate, LibreMetaverse.UUID snapshotID, string simName, LibreMetaverse.Vector3 globalPos, string parcelName, byte classifiedFlags, int price)
        {
            
        }

        /// <summary>The groups this client was told to drop.</summary>
        public List<LibreMetaverse.UUID> DroppedGroups { get; } = new List<LibreMetaverse.UUID>();

        public void SendAgentDropGroup(LibreMetaverse.UUID groupID)
        {
            DroppedGroups.Add(groupID);
        }

        /// <summary>How many times the group power cache was refreshed.</summary>
        public int GroupMembershipRefreshes;

        /// <summary>Run by <see cref="RefreshGroupMembership"/>: what the groups service would now say (a test changes <see cref="Memberships"/> here).</summary>
        public Action OnRefreshGroupMembership;

        public void RefreshGroupMembership()
        {
            GroupMembershipRefreshes++;
            OnRefreshGroupMembership?.Invoke();
        }

        public void SendAvatarNotesReply(LibreMetaverse.UUID targetID, string text)
        {
            
        }

        public void SendAvatarPicksReply(LibreMetaverse.UUID targetID, Dictionary<LibreMetaverse.UUID, string> picks)
        {
            
        }

        public void SendPickInfoReply(LibreMetaverse.UUID pickID, LibreMetaverse.UUID creatorID, bool topPick, LibreMetaverse.UUID parcelID, string name, string desc, LibreMetaverse.UUID snapshotID, string user, string originalName, string simName, LibreMetaverse.Vector3 posGlobal, int sortOrder, bool enabled)
        {
            
        }

        public void SendAvatarClassifiedReply(LibreMetaverse.UUID targetID, Dictionary<LibreMetaverse.UUID, string> classifieds)
        {
            
        }

        public void SendParcelDwellReply(int localID, LibreMetaverse.UUID parcelID, float dwell)
        {
            
        }

        public void SendUserInfoReply(bool imViaEmail, bool visible, string email)
        {
            
        }

        public void SendUseCachedMuteList()
        {
            
        }

        public void SendMuteListUpdate(string filename)
        {
            
        }

        public void KillEndDone()
        {
            
        }

        public bool AddGenericPacketHandler(string MethodName, GenericMessage handler)
        {
            return true;
        }

        public void SendChangeUserRights(LibreMetaverse.UUID agent, LibreMetaverse.UUID agentRelated, int relatedRights)
        {
            
        }

        public void SendTextBoxRequest(string message, int chatChannel, string objectname, LibreMetaverse.UUID ownerID, string firstName, string lastName, LibreMetaverse.UUID objectId)
        {
            
        }

        /// <summary>Every freeze or unfreeze the client was given: the flags (bit 0 set is an unfreeze), who and their name.</summary>
        public System.Collections.Generic.List<(uint Flags, LibreMetaverse.UUID Who, string Name)> Freezes { get; } = new System.Collections.Generic.List<(uint, LibreMetaverse.UUID, string)>();

        public void FreezeMe(uint flags, LibreMetaverse.UUID whoKey, string who)
        {
            lock (Freezes)
                Freezes.Add((flags, whoKey, who));
        }

        public void SendAbortXfer(ulong id, int result)
        {
            
        }

        public void RunAttachmentOperation(Action action)
        {
            
        }

        public void SendAgentCachedTexture(List<CachedAgentArgs> args)
        {
            
        }

        /// <summary>What the viewer's telehub window was told, in order (the spawn points are copied).</summary>
        public List<(LibreMetaverse.Vector3 Position, LibreMetaverse.Quaternion Rotation, List<LibreMetaverse.Vector3> SpawnPoints, LibreMetaverse.UUID ObjectId, string Name)> TelehubInfos { get; } = new List<(LibreMetaverse.Vector3, LibreMetaverse.Quaternion, List<LibreMetaverse.Vector3>, LibreMetaverse.UUID, string)>();

        public void SendTelehubInfo(LibreMetaverse.Vector3 TelehubPos, LibreMetaverse.Quaternion TelehubRot, List<LibreMetaverse.Vector3> SpawnPoint, LibreMetaverse.UUID ObjectID, string nameT)
        {
            TelehubInfos.Add((TelehubPos, TelehubRot, new List<LibreMetaverse.Vector3>(SpawnPoint), ObjectID, nameT));
        }

        public virtual void HandleWithInventoryWriteThread(Action toHandle)
        {
            // Inline: a test sees the write as soon as the handler returns.
            toHandle();
        }


        public Task PauseUpdatesAndFlush()
        {
            return null;
        }

        public void ResumeUpdates(IEnumerable<uint> excludeObjectIds)
        {
        }

        public void WaitForClose()
        {
        }

        public void AfterAttachedToConnection(Halcyon.Framework.AgentCircuitData c)
        {
        }


        /// <summary>The balance replies sent to this client: the description of each, the balance and whether it was a success.</summary>
        public List<(string Description, int Balance, bool Success)> MoneyBalances { get; } = new List<(string, int, bool)>();

        public void SendMoneyBalance(LibreMetaverse.UUID transaction, bool success, string description, int balance, LibreMetaverse.Packets.MoneyBalanceReplyPacket.TransactionInfoBlock transInfo)
        {
            MoneyBalances.Add((description, balance, success));
        }


        public List<AgentGroupData> GetAllGroupPowers()
        {
            return new List<AgentGroupData>();
        }

        /// <summary>How many times a caller set the whole group power table (a region does this from what the groups service says, never from another region's message).</summary>
        public int SetGroupPowersCalls;

        public void SetGroupPowers(IEnumerable<AgentGroupData> groupPowers)
        {
            SetGroupPowersCalls++;
        }

        public int GetThrottleTotal()
        {
            return 0;
        }


        /// <summary>The active group the last <see cref="SetActiveGroupInfo"/> call set, or null.</summary>
        public AgentGroupData ActiveGroupSet;

        public void SetActiveGroupInfo(AgentGroupData activeGroup)
        {
            ActiveGroupSet = activeGroup;
        }
    }
}
