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
using System.Net;
using System.Reflection;
using System.Xml;
using Halcyon.Framework;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using log4net;
using TransactionInfoBlock = LibreMetaverse.Packets.MoneyBalanceReplyPacket.TransactionInfoBlock;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// A client of the region's own that sends nothing to any network and raises no input: what a bot's avatar has (<c>BotClient</c>), and what a held avatar has while its viewer is late (<see cref="HeldClient"/>,
    /// ADR 0048 point 2). Every send is dropped; the identity it was made with (agent, session, secure session, circuit code, names) is what the scene reads of it.
    /// </summary>
    public abstract class SilentClient : IClientAPI
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        protected readonly UUID m_UUID;
        protected readonly UUID m_sessionId;
        protected readonly UUID m_secureSessionId;
        protected string m_firstName, m_lastName;
        protected readonly uint m_circuitCode;
        protected readonly Scene m_scene;
        protected bool m_closing = false;
        private int m_animationSequenceNumber = 1;
        private Dictionary<string, UUID> m_defaultAnimations = new Dictionary<string, UUID>();

        protected SilentClient(UUID agentId, UUID sessionId, UUID secureSessionId, uint circuitCode, string firstName, string lastName, Scene scene, Vector3 startPos)
        {
            m_UUID = agentId;
            m_sessionId = sessionId;
            m_secureSessionId = secureSessionId;
            m_circuitCode = circuitCode;
            m_firstName = firstName;
            m_lastName = lastName;
            m_scene = scene;
            StartPos = startPos;

            InitDefaultAnimations();
        }

        /// <summary>What <see cref="RequestClientInfo"/> names as the client's version.</summary>
        protected abstract string ClientVersion { get; }

        /// <summary>Closes the client: what a bot or a held avatar does when the scene ends it.</summary>
        public abstract void Close();

        /// <summary>Raises <see cref="OnConnectionClosed"/> (a derived class cannot raise the event itself).</summary>
        protected void RaiseConnectionClosed()
        {
            OnConnectionClosed?.Invoke(this);
        }

        /// <summary>Raises <see cref="OnChatFromClient"/>, for a bot that speaks.</summary>
        protected void RaiseChatFromClient(OSChatMessage chat)
        {
            OnChatFromClient?.Invoke(this, chat);
        }

        #region IClientAPI Properties / Methods

        public LibreMetaverse.Vector3 StartPos
        {
            get;
            set;
        }

        public LibreMetaverse.UUID AgentId
        {
            get { return m_UUID; }
        }

        public LibreMetaverse.UUID SessionId
        {
            get { return m_sessionId; }
        }

        public LibreMetaverse.UUID SecureSessionId
        {
            get { return m_secureSessionId; }
        }

        public virtual LibreMetaverse.UUID ActiveGroupId
        {
            get { return UUID.Zero; }
        }

        public virtual string ActiveGroupName
        {
            get { return String.Empty; }
        }

        public virtual ulong ActiveGroupPowers
        {
            get { return 0; }
        }

        public virtual ulong GetGroupPowers(LibreMetaverse.UUID groupID) { return 0; }
        public virtual ulong? GetGroupPowersOrNull(LibreMetaverse.UUID groupID) { return null; }

        public virtual bool IsGroupMember(LibreMetaverse.UUID GroupID) { return false; }

        public string FirstName
        {
            get { return m_firstName; }
        }

        public string LastName
        {
            get { return m_lastName; }
        }

        public IScene Scene
        {
            get { return m_scene; }
        }

        public int NextAnimationSequenceNumber
        {
            get { return m_animationSequenceNumber++; }
        }

        public string Name
        {
            get { return FirstName + " " + LastName; }
        }

        /// <summary>The client is active from its creation until it is closed (the message transfer module hands nothing to a client that is not).</summary>
        public bool IsActive
        {
            get { return !m_closing; }
            set { }
        }

        public bool SendLogoutPacketWhenClosing
        {
            set { }
        }

        public virtual bool DebugCrossings
        {
            get { return false; }
            set { }
        }

        public virtual uint NeighborsRange
        {
            get { return 1U; }
            set { }
        }

        public uint CircuitCode
        {
            get { return m_circuitCode; }
        }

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
        public event AgentFOV OnAgentFOV;
        public event AgentHeightWidth OnAgentHeightWidth;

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
            get { return new IPEndPoint(IPAddress.Loopback, 0); }
        }

        public bool IsLoggingOut
        {
            get;
            set;
        }

        public void ProcessInPacket(LibreMetaverse.Packets.Packet NewPack)
        {
        }

        public virtual void Kick(string message)
        {
        }

        public virtual void KickEvenIfChild(string message)
        {
        }

        public void Start()
        {
        }

        public void SendWearables(AvatarWearable[] wearables, int serial)
        {
        }

        public void SendAppearance(AvatarAppearance app, Vector3 hover)
        {
        }

        public void SendStartPingCheck(byte seq)
        {
        }

        public void SendKillObject(ulong regionHandle, uint localID)
        {
        }

        public void SendKillObjects(ulong regionHandle, uint[] localIDs)
        {
        }

        public void SendNonPermanentKillObject(ulong regionHandle, uint localID)
        {
        }

        public void SendNonPermanentKillObjects(ulong regionHandle, uint[] localIDs)
        {
        }

        public void SendAnimations(LibreMetaverse.UUID[] animID, int[] seqs, LibreMetaverse.UUID sourceAgentId, LibreMetaverse.UUID[] objectIDs)
        {
        }

        public void SendObjectAnimation(LibreMetaverse.UUID objectId, LibreMetaverse.UUID[] animIDs, int[] seqs)
        {
        }

        public void SendGenericStreamingMessage(ushort method, byte[] data)
        {
        }

        public void SendRegionHandshake(RegionInfo regionInfo, RegionHandshakeArgs args)
        {
        }

        public virtual void SendInstantMessage(GridInstantMessage im)
        {
        }

        public void SendChatMessage(string message, byte type, LibreMetaverse.Vector3 fromPos, string fromName, LibreMetaverse.UUID fromAgentID, LibreMetaverse.UUID ownerID, byte source, byte audible)
        {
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

        public void MoveAgentIntoRegion(RegionInfo regInfo, LibreMetaverse.Vector3 pos, LibreMetaverse.Vector3 look)
        {
        }

        public void InformClientOfNeighbour(ulong neighbourHandle, System.Net.IPEndPoint neighbourExternalEndPoint)
        {
        }

        public virtual AgentCircuitData RequestClientInfo()
        {
            AgentCircuitData agentData = new AgentCircuitData();

            agentData.AgentID = AgentId;
            // agentData.Appearance
            // agentData.BaseFolder
            agentData.CapsPath = String.Empty;
            agentData.child = false;
            agentData.CircuitCode = m_circuitCode;
            agentData.ClientVersion = ClientVersion;
            agentData.FirstName = m_firstName;
            // agentData.InventoryFolder
            agentData.LastName = m_lastName;
            agentData.SecureSessionID = SecureSessionId;
            agentData.SessionID = m_sessionId;
            // agentData.startpos

            return agentData;
        }

        public void SendMapBlock(List<MapBlockData> mapBlocks, uint flag)
        {
        }

        public void SendLocalTeleport(LibreMetaverse.Vector3 position, LibreMetaverse.Vector3 lookAt, uint flags)
        {
        }

        public void SendTeleportFailed(string reason)
        {
        }

        public void SendTeleportLocationStart()
        {
        }

        public void SendMoneyBalance(UUID transaction, bool success, string description, int balance, TransactionInfoBlock transInfo)
        {
        }

        public void SendPayPrice(LibreMetaverse.UUID objectID, int[] payPrice)
        {
        }

        public void SendAvatarData(ulong regionHandle, string firstName, string lastName, string grouptitle, LibreMetaverse.UUID avatarID, uint avatarLocalID, 
            LibreMetaverse.Vector3 Pos, byte[] textureEntry, uint parentID, LibreMetaverse.Quaternion rotation, LibreMetaverse.Vector4 collisionPlane, 
            LibreMetaverse.Vector3 velocity, bool immediate)
        {
        }

        public void SendAvatarTerseUpdate(ulong regionHandle, ushort timeDilation, uint localID, LibreMetaverse.Vector3 position, LibreMetaverse.Vector3 velocity, LibreMetaverse.Vector3 acceleration, LibreMetaverse.Quaternion rotation, LibreMetaverse.UUID agentid, LibreMetaverse.Vector4 collisionPlane)
        {
        }

        public void SendCoarseLocationUpdate(List<LibreMetaverse.UUID> users, List<LibreMetaverse.Vector3> CoarseLocations)
        {
        }

        public void AttachObject(uint localID, LibreMetaverse.Quaternion rotation, byte attachPoint, LibreMetaverse.UUID ownerID)
        {
        }

        public virtual void SetChildAgentThrottle(byte[] throttle)
        {
        }

        public void SendPrimitiveToClient(object sop, uint clientFlags, LibreMetaverse.Vector3 lpos, PrimUpdateFlags updateFlags)
        {
        }

        public void SendPrimitiveToClientImmediate(object sop, uint clientFlags, LibreMetaverse.Vector3 lpos)
        {
        }

        public void SendPrimTerseUpdate(object sop)
        {
        }

        public void SendInventoryFolderDetails(LibreMetaverse.UUID ownerID, InventoryFolderBase folder, List<InventoryItemBase> items, List<InventoryFolderBase> folders, bool fetchFolders, bool fetchItems)
        {
        }

        public void FlushPrimUpdates()
        {
        }

        public void SendInventoryItemDetails(LibreMetaverse.UUID ownerID, InventoryItemBase item)
        {
        }

        public void SendInventoryItemCreateUpdate(InventoryItemBase Item, uint callbackId)
        {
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
        }

        public void SendAvatarPickerReply(AvatarPickerReplyAgentDataArgs AgentData, List<AvatarPickerReplyDataArgs> Data)
        {
        }

        public void SendAgentDataUpdate(LibreMetaverse.UUID agentid, LibreMetaverse.UUID activegroupid, string firstname, string lastname, ulong grouppowers, string groupname, string grouptitle)
        {
        }

        public void SendPreLoadSound(LibreMetaverse.UUID objectID, LibreMetaverse.UUID ownerID, LibreMetaverse.UUID soundID)
        {
        }

        public void SendPlayAttachedSound(LibreMetaverse.UUID soundID, LibreMetaverse.UUID objectID, LibreMetaverse.UUID ownerID, float gain, byte flags)
        {
        }

        public void SendTriggeredSound(LibreMetaverse.UUID soundID, LibreMetaverse.UUID ownerID, LibreMetaverse.UUID objectID, LibreMetaverse.UUID parentID, ulong handle, LibreMetaverse.Vector3 position, float gain)
        {
        }

        public void SendAttachedSoundGainChange(LibreMetaverse.UUID objectID, float gain)
        {
        }

        public void SendNameReply(LibreMetaverse.UUID profileId, string firstname, string lastname)
        {
        }

        public void SendAlertMessage(string message)
        {
        }

        public void SendAlertMessage(string message, string infoMessage, OSD extraParams)
        {
            /* no op */
        }

        public void SendAgentAlertMessage(string message, bool modal)
        {
        }

        public void SendLoadURL(string objectname, LibreMetaverse.UUID objectID, LibreMetaverse.UUID ownerID, bool groupOwned, string message, string url)
        {
        }

        public void SendDialog(string objectname, LibreMetaverse.UUID objectID, LibreMetaverse.UUID ownerID, string ownerFirstname, string ownerLastname, string msg, LibreMetaverse.UUID textureID, int ch, string[] buttonlabels)
        {
        }

        public void SendSunPos(LibreMetaverse.Vector3 sunPos, LibreMetaverse.Vector3 sunVel, ulong CurrentTime, uint SecondsPerSunCycle, uint SecondsPerYear, float OrbitalPosition)
        {
        }

        public void SendViewerEffect(LibreMetaverse.Packets.ViewerEffectPacket.EffectBlock[] effectBlocks)
        {
        }

        public void SendViewerTime(int phase)
        {
        }

        private void InitDefaultAnimations()
        {
            try
            {

                using (XmlTextReader reader = new XmlTextReader("data/avataranimations.xml"))
                {
                    XmlDocument doc = new XmlDocument();
                    doc.Load(reader);
                    if (doc.DocumentElement != null)
                        foreach (XmlNode nod in doc.DocumentElement.ChildNodes)
                        {
                            if (nod.Attributes["name"] != null)
                            {
                                string name = nod.Attributes["name"].Value.ToLowerInvariant();
                                string id = nod.InnerText;
                                m_defaultAnimations.Add(name, (UUID)id);
                            }
                        }
                }
            }
            catch (Exception)
            {
            }
        }

        public LibreMetaverse.UUID GetDefaultAnimation(string name)
        {
            if (m_defaultAnimations.ContainsKey(name.ToLowerInvariant()))
                return m_defaultAnimations[name.ToLowerInvariant()];
            return UUID.Zero;
        }

        public void SendAvatarProperties(LibreMetaverse.UUID avatarID, string aboutText, string bornOn, byte[] charterMember, string flAbout, uint flags, LibreMetaverse.UUID flImageID, LibreMetaverse.UUID imageID, string profileURL, LibreMetaverse.UUID partnerID)
        {
        }

        public void SendAvatarInterests(LibreMetaverse.UUID avatarID, uint skillsMask, string skillsText, uint wantToMask, string wantToText, string languagesText)
        {
        }

        public void SendScriptQuestion(LibreMetaverse.UUID taskID, string taskName, string ownerName, LibreMetaverse.UUID itemID, int question)
        {
        }

        public void SendHealth(float health)
        {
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

        public void SendLandProperties(int sequence_id, bool snap_selection, int request_result, LandData landData, float simObjectBonusFactor, int parcelObjectCapacity, int simObjectCapacity, uint regionFlags)
        {
        }

        public void SendLandAccessListData(List<LibreMetaverse.ParcelAccessEntry> entries, uint accessFlag, int localLandID)
        {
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

        public void SendAssetUploadCompleteMessage(sbyte AssetType, bool Success, LibreMetaverse.UUID AssetFullID)
        {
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
        }

        public void SendImageNextPart(ushort partNumber, LibreMetaverse.UUID imageUuid, byte[] imageData)
        {
        }

        public void SendImageNotFound(LibreMetaverse.UUID imageid)
        {
        }

        public void SendDisableSimulator()
        {
        }

        public void SendSimStats(SimStats stats)
        {
        }

        public void SendObjectPropertiesFamilyData(uint RequestFlags, LibreMetaverse.UUID ObjectUUID, LibreMetaverse.UUID OwnerID, LibreMetaverse.UUID GroupID, uint BaseMask, uint OwnerMask, uint GroupMask, uint EveryoneMask, uint NextOwnerMask, int OwnershipCost, byte SaleType, int SalePrice, uint Category, LibreMetaverse.UUID LastOwnerID, string ObjectName, string Description)
        {
        }

        public void SendObjectPropertiesReply(LibreMetaverse.UUID ItemID, ulong CreationDate, LibreMetaverse.UUID CreatorUUID, LibreMetaverse.UUID FolderUUID, LibreMetaverse.UUID FromTaskUUID, LibreMetaverse.UUID GroupUUID, short InventorySerial, LibreMetaverse.UUID LastOwnerUUID, LibreMetaverse.UUID ObjectUUID, LibreMetaverse.UUID OwnerUUID, string TouchTitle, byte[] TextureID, string SitTitle, string ItemName, string ItemDescription, uint OwnerMask, uint NextOwnerMask, uint GroupMask, uint EveryoneMask, uint BaseMask, uint FoldedOwnerMask, uint FoldedNextOwnerMask, byte saleType, int salePrice)
        {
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

        public void SendGroupMembership(GroupMembershipData[] GroupMembership)
        {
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

        public virtual byte[] GetThrottlesPacked(float multiplier)
        {
            return new byte[0];
        }

#pragma warning disable CS0067 // Part of IClientAPI; a bot has no viewer to raise it.
        public event ViewerEffectEventHandler OnViewerEffect;
#pragma warning restore CS0067

#pragma warning disable CS0067 // Part of IClientAPI; a bot has no viewer to raise it.
        public event Action<IClientAPI> OnLogout;
#pragma warning restore CS0067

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

        public void SendScriptTeleportRequest(string objName, string simName, LibreMetaverse.Vector3 pos, LibreMetaverse.Vector3 lookAt)
        {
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

        public void SendMapItemReply(mapItemReply[] replies, uint mapitemtype, uint flags)
        {
        }

        public void SendAvatarGroupsReply(LibreMetaverse.UUID avatarID, GroupMembershipData[] data)
        {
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

        public void SendAgentDropGroup(LibreMetaverse.UUID groupID)
        {
        }

        public virtual void RefreshGroupMembership()
        {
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
            return false;
        }

        public void SendChangeUserRights(LibreMetaverse.UUID agent, LibreMetaverse.UUID agentRelated, int relatedRights)
        {
        }

        public void SendTextBoxRequest(string message, int chatChannel, string objectname, LibreMetaverse.UUID ownerID, string firstName, string lastName, LibreMetaverse.UUID objectId)
        {
        }

        public virtual void FreezeMe(uint flags, LibreMetaverse.UUID whoKey, string whoName)
        {
        }

        public void SendAbortXfer(ulong id, int result)
        {
        }

        public void RunAttachmentOperation(Action action)
        {
            action();
        }

        public void SendAgentCachedTexture(List<CachedAgentArgs> args)
        {
        }

        public void SendTelehubInfo(LibreMetaverse.Vector3 TelehubPos, LibreMetaverse.Quaternion TelehubRot, List<LibreMetaverse.Vector3> SpawnPoint, LibreMetaverse.UUID ObjectID, string nameT)
        {
        }

        #endregion


        public void HandleWithInventoryWriteThread(Action toHandle)
        {

        }


        public System.Threading.Tasks.Task PauseUpdatesAndFlush()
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


        public virtual List<AgentGroupData> GetAllGroupPowers()
        {
            return new List<AgentGroupData>();
        }

        public virtual void SetGroupPowers(IEnumerable<AgentGroupData> groupPowers)
        {

        }

        public int GetThrottleTotal()
        {
            return 0;
        }


        public virtual void SetActiveGroupInfo(AgentGroupData activeGroup)
        {
        }
    }
}
