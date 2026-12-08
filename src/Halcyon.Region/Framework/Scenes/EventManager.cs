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
using System.Collections.Generic;
using System.Reflection;
using log4net;
using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Framework.Client;
using Halcyon.Region.Framework.Interfaces;
using Caps=Halcyon.Framework.Communications.Capabilities.Caps;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// A class for triggering remote scene events.
    /// </summary>
    public class EventManager
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);
        
        public delegate void OnFrameDelegate();

        public event OnFrameDelegate OnFrame;

        public delegate void ClientMovement(ScenePresence client);

        public event ClientMovement OnClientMovement;

        public delegate void OnTerrainTickDelegate();

        public event OnTerrainTickDelegate OnTerrainTick;

        public delegate void OnClientConnectCoreDelegate(IClientCore client);

        public event OnClientConnectCoreDelegate OnClientConnect;

        public delegate void OnNewClientDelegate(IClientAPI client);

        /// <summary>
        /// Depreciated in favour of OnClientConnect.
        /// Will be marked Obsolete after IClientCore has 100% of IClientAPI interfaces.
        /// </summary>
        public event OnNewClientDelegate OnNewClient;

        public delegate void OnNewPresenceDelegate(ScenePresence presence);

        public event OnNewPresenceDelegate OnNewPresence;

        public delegate void OnRemovePresenceDelegate(UUID agentId);

        public event OnRemovePresenceDelegate OnRemovePresence;

        public delegate void OnParcelPrimCountUpdateDelegate();

        public event OnParcelPrimCountUpdateDelegate OnParcelPrimCountUpdate;

        public delegate void OnParcelPrimCountAddDelegate(SceneObjectGroup obj);

        public event OnParcelPrimCountAddDelegate OnParcelPrimCountAdd;

        public delegate void OnPluginConsoleDelegate(string[] args);

        public event OnPluginConsoleDelegate OnPluginConsole;

        public delegate void OnShutdownDelegate();

        public event OnShutdownDelegate OnShutdown;

        /// <summary>
        /// A change that shows on the map tile was made (<see cref="Scene.MarkMapTileTainted(WorldMapTaintReason)"/>). The second argument is the prim code of the prim that changed, or -1 when the change is not
        /// one prim's. Raised on the thread that made the change, which may be the frame thread: a handler does O(1) work and never waits (handoff brief 123 item M1).
        /// </summary>
        public event Action<WorldMapTaintReason, int> OnMapTileTainted;

        /// <summary>The region is up: loaded, registered with the grid and serving (the end of region creation, at start-up and when the admin API brings a region online).</summary>
        public event Action OnRegionOnline;

        /// <summary>
        /// A persist of changed objects finished and stored them. The argument is a <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/> value: every prim change tainted before it is in the database
        /// (a persist that is not forced leaves alone the objects changed in the last minute, so the time is that much before the persist began).
        /// </summary>
        public event Action<long> OnObjectsStored;

        public delegate void ObjectGrabDelegate(uint localID, uint originalID, Vector3 offsetPos, IClientAPI remoteClient, SurfaceTouchEventArgs surfaceArgs);
        public delegate void ObjectDeGrabDelegate(uint localID, uint originalID, IClientAPI remoteClient, SurfaceTouchEventArgs surfaceArg);
        public delegate void ScriptResetDelegate(uint localID, UUID itemID);

        public delegate void OnSetRootAgentSceneDelegate(UUID agentID, Scene scene);

        /// <summary>
        /// Triggered after parcel properties have been updated.
        /// </summary>
        /// <remarks>
        /// Triggered by <see cref="TriggerOnParcelPropertiesUpdateRequest"/> in
        /// <see cref="Halcyon.Region.CoreModules.World.Land.LandManagementModule.ClientOnParcelPropertiesUpdateRequest"/>,
        /// <see cref="Halcyon.Region.CoreModules.World.Land.LandManagementModule.ProcessPropertiesUpdate"/>
        /// </remarks>
        public event ParcelPropertiesUpdateRequest OnParcelPropertiesUpdateRequest;

        public event OnSetRootAgentSceneDelegate OnSetRootAgentScene;

        /// <summary>
        /// The region still holds the avatar as its root after a crossing out of it was cancelled or rolled back: whatever said the avatar was in the region entered (that region reported it when it held a rider) is
        /// told again that the avatar is here, even by a listener that thinks it already said so (ADR 0048, the review of A8 stage 1).
        /// </summary>
        public event OnSetRootAgentSceneDelegate OnRestateRootAgentScene;

        /// <summary>
        /// The region no longer holds the avatar as its root, and nothing announces it: a held rider whose hold was undone by a cancel. Listeners that recorded the avatar as here when it was reported
        /// (<see cref="OnSetRootAgentScene"/>) forget it, so that a later arrival is reported again. Nothing is sent to anyone.
        /// </summary>
        public event OnSetRootAgentSceneDelegate OnForgetRootAgentScene;

        public event ObjectGrabDelegate OnObjectGrab;
        public event ObjectDeGrabDelegate OnObjectDeGrab;

        public delegate void ObjectGrabUpdateDelegate(uint localID, uint originalID, Vector3 offsetPos, IClientAPI remoteClient, SurfaceTouchEventArgs surfaceArgs);
        public event ObjectGrabUpdateDelegate OnObjectGrabUpdate;

        public event ScriptResetDelegate OnScriptReset;

        public delegate void NewRezScript(uint localID, TaskInventoryItem item, string script, int? startParam, ScriptStartFlags startFlags, string engine, int stateSource, ICompilationListener compilationListener);

        public event NewRezScript OnRezScript;

        public delegate void ScriptPostUnloadDelegate(SceneObjectPart part, UUID itemID, bool allowedDrop, bool fireEvents, ReplaceItemArgs replaceArgs);

        public delegate void RemoveScript(uint localID, UUID itemID, SceneObjectPart part, ScriptPostUnloadDelegate callback, bool allowedDrop, bool fireEvents, ReplaceItemArgs replaceArgs);

        public event RemoveScript OnRemoveScript;

        public delegate void ReloadScript(uint localID, UUID itemID, string script, int? startParam, ScriptStartFlags startFlags, string engine,
            int stateSource, ICompilationListener compilationListener);

        public event ReloadScript OnReloadScript;

        public delegate void StartScript(uint localID, UUID itemID);

        public event StartScript OnStartScript;

        public delegate void StopScript(uint localID, UUID itemID);

        public event StopScript OnStopScript;

        public delegate bool SceneGroupMoved(UUID groupID, Vector3 delta);

        public event SceneGroupMoved OnSceneGroupMove;

        public delegate void SceneGroupGrabed(UUID groupID, Vector3 offset, UUID userID);

        public event SceneGroupGrabed OnSceneGroupGrab;

        public delegate bool SceneGroupSpinStarted(UUID groupID);

        public event SceneGroupSpinStarted OnSceneGroupSpinStart;

        public delegate bool SceneGroupSpun(UUID groupID, Quaternion rotation);

        public event SceneGroupSpun OnSceneGroupSpin;

        public delegate void LandObjectAdded(ILandObject newParcel);

        public event LandObjectAdded OnLandObjectAdded;

        public delegate void LandObjectRemoved(UUID globalID);

        public event LandObjectRemoved OnLandObjectRemoved;

        public delegate void AvatarEnteringNewParcel(ScenePresence avatar, int localLandID, UUID regionID);

        public event AvatarEnteringNewParcel OnAvatarEnteringNewParcel;

        public delegate void SignificantClientMovement(IClientAPI remote_client);

        public event SignificantClientMovement OnSignificantClientMovement;

        public delegate void IncomingInstantMessage(GridInstantMessage message);

        public event IncomingInstantMessage OnIncomingInstantMessage;

        public event IncomingInstantMessage OnUnhandledInstantMessage;

        public delegate void ClientClosed(UUID clientID, Scene scene);

        public event ClientClosed OnClientClosed;

        public delegate void ScriptChangedEvent(uint localID, uint change);

        public event ScriptChangedEvent OnScriptChangedEvent;

        public delegate void ScriptControlEvent(uint localID, UUID item, UUID avatarID, uint held, uint changed);

        public event ScriptControlEvent OnScriptControlEvent;

        public delegate void ScriptAtTargetEvent(uint localID, int handle, Vector3 targetpos, Vector3 atpos);

        public event ScriptAtTargetEvent OnScriptAtTargetEvent;

        public delegate void ScriptNotAtTargetEvent(uint localID);

        public event ScriptNotAtTargetEvent OnScriptNotAtTargetEvent;

        public delegate void ScriptAtRotTargetEvent(uint localID, int handle, Quaternion targetRot, Quaternion atRot);

        public event ScriptAtRotTargetEvent OnScriptAtRotTargetEvent;

        public delegate void ScriptNotAtRotTargetEvent(uint localID);

        public event ScriptNotAtRotTargetEvent OnScriptNotAtRotTargetEvent;

        public delegate void ScriptColliding(uint localID, ColliderArgs colliders);

        public event ScriptColliding OnScriptColliderStart;
        public event ScriptColliding OnScriptColliding;
        public event ScriptColliding OnScriptCollidingEnd;

        public delegate void ScriptLandColliding(uint localID, Vector3 pos);

        public event ScriptLandColliding OnScriptLandCollidingStart;
        public event ScriptLandColliding OnScriptLandColliding;
        public event ScriptLandColliding OnScriptLandCollidingEnd;

        public delegate void BotPathUpdateEvent(UUID itemID, UUID botID, int flag, List<object> parameters);

        public event BotPathUpdateEvent OnBotPathUpdateEvent;

        public delegate void OnMakeChildAgentDelegate(ScenePresence presence);
        public event OnMakeChildAgentDelegate OnMakeChildAgent;

        public delegate void OnMakeRootAgentDelegate(ScenePresence presence);
        public event OnMakeRootAgentDelegate OnMakeRootAgent;

        public delegate void OnCompletedMovementToNewRegion(ScenePresence presence);
        public event OnCompletedMovementToNewRegion OnCompleteMovementToRegion;

        public delegate void AvatarKillData(uint KillerLocalID, ScenePresence avatar);

        public event AvatarKillData OnAvatarKilled;

        public delegate void EstateToolsSunUpdate(ulong regionHandle, bool FixedTime, bool EstateSun, float LindenHour);
        public delegate void GetScriptRunning(IClientAPI controllingClient, UUID objectID, UUID itemID);

        public event EstateToolsSunUpdate OnEstateToolsSunUpdate;

        /// <summary>
        /// Triggered when an object is added to the scene.
        /// </summary>
        public event Action<SceneObjectGroup> OnObjectAddedToScene;

        public delegate void ObjectBeingRemovedFromScene(SceneObjectGroup obj);
        public event ObjectBeingRemovedFromScene OnObjectBeingRemovedFromScene;

        public delegate void RenderMaterialAdded(SceneObjectPart part, UUID MaterialID, RenderMaterial material);
        public event RenderMaterialAdded OnRenderMaterialAddedToPrim;

        public delegate void RenderMaterialRemoved(SceneObjectPart part, UUID matID);
        public event RenderMaterialRemoved OnRenderMaterialRemovedFromPrim;

        public delegate void NoticeNoLandDataFromStorage();
        public event NoticeNoLandDataFromStorage OnNoticeNoLandDataFromStorage;

        public delegate void IncomingLandDataFromStorage(List<LandData> data);
        public event IncomingLandDataFromStorage OnIncomingLandDataFromStorage;

        public delegate void SetAllowForcefulBan(bool allow);
        public event SetAllowForcefulBan OnSetAllowForcefulBan;

        public delegate void ParcelPrimCountTainted();
        public event ParcelPrimCountTainted OnParcelPrimCountTainted;
        public event GetScriptRunning OnGetScriptRunning;

        /// <summary>
        /// RegisterCapsEvent is called by Scene after the Caps object
        /// has been instantiated and before it is return to the
        /// client and provides region modules to add their caps.
        /// </summary>
        public delegate void RegisterCapsEvent(UUID agentID, Caps caps);
        public event RegisterCapsEvent OnRegisterCaps;
        
        /// <summary>
        /// DeregisterCapsEvent is called by Scene when the caps
        /// handler for an agent are removed.
        /// </summary>
        public delegate void DeregisterCapsEvent(UUID agentID, Caps caps);
        public event DeregisterCapsEvent OnDeregisterCaps;
        
        /// <summary>
        /// ChatFromWorldEvent is called via Scene when a chat message
        /// from world comes in.
        /// </summary>
        public delegate void ChatFromWorldEvent(Object sender, OSChatMessage chat);
        public event ChatFromWorldEvent OnChatFromWorld;
        
        /// <summary>
        /// ChatFromClientEvent is triggered via ChatModule (or
        /// substitutes thereof) when a chat message
        /// from the client  comes in.
        /// </summary>
        public delegate void ChatFromClientEvent(Object sender, OSChatMessage chat);
        public event ChatFromClientEvent OnChatFromClient;

        public delegate void ChatToClientEvent(string message, UUID fromID, UUID toID, UUID regionID, 
            uint timestamp, ChatToClientType type);
        public event ChatToClientEvent OnChatToClient;
        
        /// <summary>
        /// ChatBroadcastEvent is called via Scene when a broadcast chat message
        /// from world comes in
        /// </summary>
        public delegate void ChatBroadcastEvent(Object sender, OSChatMessage chat);
        public event ChatBroadcastEvent OnChatBroadcast;

        public delegate float SunLindenHour();
        public event SunLindenHour OnGetCurrentTimeAsLindenSunHour;

        /// <summary>
        /// Called when oar file has finished loading, although
        /// the scripts may not have started yet
        /// Message is non empty string if there were problems loading the oar file
        /// </summary>
        public delegate void OarFileLoaded(Guid guid, string message);
        public event OarFileLoaded OnOarFileLoaded;
        
        /// <summary>
        /// Called when an oar file has finished saving
        /// Message is non empty string if there were problems saving the oar file
        /// If a guid was supplied on the original call to identify, the request, this is returned.  Otherwise 
        /// Guid.Empty is returned.
        /// </summary>
        public delegate void OarFileSaved(Guid guid, string message);
        public event OarFileSaved OnOarFileSaved;        

        /// <summary>
        /// Called when a script is being compiled for syntax checking
        /// </summary>
        /// <param name="scriptSource"></param>
        /// <param name="compListener"></param>
        public delegate void CompileScript(string scriptSource, ICompilationListener compListener);
        public event CompileScript OnCompileScript;

        public delegate void AttachObject(UUID avatarId, uint localId);
        public event AttachObject OnAttachObject;

        public delegate void DetachObject(uint localId);
        public event DetachObject OnDetachObject;

        /// <summary>
        /// Called when a scene object part is cloned within the region.
        /// </summary>
        /// <param name="copy"></param>
        /// <param name="original"></param>
        /// <param name="userExposed">True if the duplicate will immediately be in the scene, false otherwise</param>
        /// <remarks>
        /// Triggered in <see cref="Halcyon.Region.Framework.Scenes.SceneObjectPart.Copy"/>
        /// </remarks>
        public event SceneObjectPartCopyDelegate OnSceneObjectPartCopy;
        public delegate void SceneObjectPartCopyDelegate(SceneObjectPart copy, SceneObjectPart original, bool userExposed);

        public delegate void GroupCrossedToNewParcelDelegate(SceneObjectGroup group, ILandObject oldParcel, ILandObject newParcel);
        public event GroupCrossedToNewParcelDelegate OnGroupCrossedToNewParcel;

        public delegate void SOGOwnerGroupChangedDelegate(SceneObjectGroup sog, UUID oldGroup, UUID newGroup);
        public event SOGOwnerGroupChangedDelegate OnSOGOwnerGroupChanged;

        public delegate void IncomingAvatarsOnGroupDelegate(SceneObjectGroup sog, int numAvatars);
        public event IncomingAvatarsOnGroupDelegate OnIncomingAvatarsOnGroup;

        public delegate void OnCrossedAvatarReadyDelegate(SceneObjectPart sop, UUID agentId);
        public event OnCrossedAvatarReadyDelegate OnCrossedAvatarReady;

        public delegate void HeldAvatarMessageToStoreDelegate(GridInstantMessage im);

        /// <summary>
        /// An instant message a held avatar did not keep for its viewer (its queue was full, or its session ended before the viewer took it over): the offline message module stores it as it stores a message
        /// for an agent who is not logged in, and tells the sender nothing (ADR 0048 point 2).
        /// </summary>
        public event HeldAvatarMessageToStoreDelegate OnHeldAvatarMessageToStore;

        public void TriggerOnHeldAvatarMessageToStore(GridInstantMessage im)
        {
            HeldAvatarMessageToStoreDelegate handler = OnHeldAvatarMessageToStore;
            if (handler != null)
                handler(im);
        }

        public delegate void AvatarLeavingRegion(ScenePresence presence, SimpleRegionInfo newRegion);
        public event AvatarLeavingRegion OnAvatarLeavingRegion;

        public delegate void OnGroupBeginInTransitDelegate(SceneObjectGroup sog);
        public event OnGroupBeginInTransitDelegate OnGroupBeginInTransit;

        public delegate void OnGroupEndInTransitDelegate(SceneObjectGroup sog, bool transitSuccess);
        public event OnGroupEndInTransitDelegate OnGroupEndInTransit;

        public delegate void PrepareScriptProgramsDelegate(SceneObjectGroup sog);

        /// <summary>
        /// A crossed object has been received and its scripts are about to be started: the script engine may begin fetching and compiling their programs now, so that the work overlaps the object being
        /// put into the region instead of following it (handoff brief 109, docs/crossings.md). Raised by <see cref="Scene.IncomingCreateObject"/> before the object is added; it changes nothing the object does.
        /// </summary>
        public event PrepareScriptProgramsDelegate OnPrepareScriptPrograms;

        public delegate bool OnAuthorizeUserDelegate(UUID agentID, string firstName, string lastName, string clientVersion, ref string reason);
        public event OnAuthorizeUserDelegate OnAuthorizeUser;

        public delegate bool OnBeforeSendInstantMessageDelegate(GridInstantMessage message);
        public event OnBeforeSendInstantMessageDelegate OnBeforeSendInstantMessage;

        public delegate bool OnBeforeProvisionVoiceAccountDelegate(UUID avatarId, string avatarName);
        public event OnBeforeProvisionVoiceAccountDelegate OnBeforeProvisionVoiceAccount;

        public class MoneyTransferArgs : EventArgs
        {
            public UUID sender;
            public UUID receiver;

            // Always false. The SL protocol sucks.
            public bool authenticated = false;

            public int amount;
            public int transactiontype;
            public string description;

            public MoneyTransferArgs(UUID asender, UUID areceiver, int aamount, int atransactiontype, string adescription)
            {
                sender = asender;
                receiver = areceiver;
                amount = aamount;
                transactiontype = atransactiontype;
                description = adescription;
            }
        }

        public class ClassifiedPaymentArgs : EventArgs
        {
            public UUID mBuyerID;
            public UUID mClassifiedID;
            public string mDescription;

            // transaction is updatedPrice-origPrice where >0
            public int mOrigPrice;
            public int mUpdatedPrice;

            public bool mIsPreCheck; // if true, don't actually do it, just check against balance
            public bool mIsAuthorized; // out param, true if funds available

            public ClassifiedPaymentArgs(UUID buyerID, UUID classifiedID, int origPrice, int updatedPrice, string description, bool isPreCheck)
            {
                mBuyerID = buyerID;
                mClassifiedID = classifiedID;
                mOrigPrice = origPrice;
                mUpdatedPrice = updatedPrice;
                mDescription = description;
                mIsPreCheck = isPreCheck;
                mIsAuthorized = false;
            }
        }

        public class LandBuyArgs : EventArgs
        {
            // Land buy request parameters from the viewer
            public UUID agentId = UUID.Zero;
            public UUID groupId = UUID.Zero;
            public bool final = false;
            public bool buyForGroup = false;
            public bool removeContribution = false;
            public int requestLocalID = 0;
            public int requestArea = 0;
            public int requestPrice = 0;
            public bool authenticated = false;

            // Internal processing context
            public ILandObject parcel = null;
            public UUID originalParcelOwner = UUID.Zero;   // saved owner of parcel before land sale
            public bool originalIsGroup = false;
            public int originalParcelPrice = 0;                 // saved price of parcel before land sale
            public bool landValidated = false;
            public bool economyValidated = false;
            public int transactionID = 0;
            // What the economy charged the buyer: -1 until it has charged him (0 is a parcel sold at no price). The land module transfers the parcel only when this is not negative.
            public int amountDebited = -1;

            public LandBuyArgs(UUID pagentId, UUID pgroupId, bool pfinal, bool pbuyForGroup,
                bool premoveContribution, int prequestLocalID, int prequestArea, int prequestPrice,
                bool pauthenticated)
            {
                agentId = pagentId;
                groupId = pgroupId;
                final = pfinal;
                buyForGroup = pbuyForGroup;
                removeContribution = premoveContribution;
                requestLocalID = prequestLocalID;
                requestArea = prequestArea;
                requestPrice = prequestPrice;
                authenticated = pauthenticated;
            }
        }

        public delegate void MoneyTransferEvent(Object sender, MoneyTransferArgs e);
        public delegate void ClassifiedPaymentEvent(Object osender, ClassifiedPaymentArgs e);

        public delegate void LandBuy(Object sender, LandBuyArgs e);

        public event MoneyTransferEvent OnMoneyTransfer;
        public event ClassifiedPaymentEvent OnClassifiedPayment;
        public event LandBuy OnLandBuy;
        /// <summary>Raised after <see cref="OnLandBuy"/> when the economy charged the buyer: the land changes hands (handoff brief 117).</summary>
        public event LandBuy OnLandBuyPaid;
        public event LandBuy OnValidateLandBuy;

        /* Designated Event Deletage Instances */

        private ScriptChangedEvent handlerScriptChangedEvent = null; //OnScriptChangedEvent;
        private ScriptAtTargetEvent handlerScriptAtTargetEvent = null;
        private ScriptNotAtTargetEvent handlerScriptNotAtTargetEvent = null;
        private ClientMovement handlerClientMovement = null; //OnClientMovement;
        private OnPluginConsoleDelegate handlerPluginConsole = null; //OnPluginConsole;
        private OnFrameDelegate handlerFrame = null; //OnFrame;
        private OnNewClientDelegate handlerNewClient = null; //OnNewClient;
        private OnClientConnectCoreDelegate handlerClientConnect = null; //OnClientConnect
        private OnNewPresenceDelegate handlerNewPresence = null; //OnNewPresence;
        private OnRemovePresenceDelegate handlerRemovePresence = null; //OnRemovePresence;
        private OnParcelPrimCountUpdateDelegate handlerParcelPrimCountUpdate = null; //OnParcelPrimCountUpdate;
        private MoneyTransferEvent handlerMoneyTransfer = null; //OnMoneyTransfer;
        private ClassifiedPaymentEvent handlerClassifiedPayment = null; //OnClassifiedPayment;
        private OnParcelPrimCountAddDelegate handlerParcelPrimCountAdd = null; //OnParcelPrimCountAdd;
        private OnShutdownDelegate handlerShutdown = null; //OnShutdown;
        private ObjectGrabDelegate handlerObjectGrab = null; //OnObjectGrab;
        private ObjectDeGrabDelegate handlerObjectDeGrab = null; //OnObjectDeGrab;
        private ScriptResetDelegate handlerScriptReset = null; // OnScriptReset
        private NewRezScript handlerRezScript = null; //OnRezScript;
        private RemoveScript handlerRemoveScript = null; //OnRemoveScript;
        private StartScript handlerStartScript = null; //OnStartScript;
        private StopScript handlerStopScript = null; //OnStopScript;
        private SceneGroupMoved handlerSceneGroupMove = null; //OnSceneGroupMove;
        private SceneGroupGrabed handlerSceneGroupGrab = null; //OnSceneGroupGrab;
        private SceneGroupSpinStarted handlerSceneGroupSpinStarted = null; //OnSceneGroupSpinStart;
        private SceneGroupSpun handlerSceneGroupSpin = null; //OnSceneGroupSpin;
        private LandObjectAdded handlerLandObjectAdded = null; //OnLandObjectAdded;
        private LandObjectRemoved handlerLandObjectRemoved = null; //OnLandObjectRemoved;
        private AvatarEnteringNewParcel handlerAvatarEnteringNewParcel = null; //OnAvatarEnteringNewParcel;
        private IncomingInstantMessage handlerIncomingInstantMessage = null; //OnIncomingInstantMessage;
        private IncomingInstantMessage handlerUnhandledInstantMessage = null; //OnUnhandledInstantMessage;
        private ClientClosed handlerClientClosed = null; //OnClientClosed;
        private OnMakeChildAgentDelegate handlerMakeChildAgent = null; //OnMakeChildAgent;
        private OnMakeRootAgentDelegate handlerMakeRootAgent = null; //OnMakeRootAgent;
        private OnTerrainTickDelegate handlerTerrainTick = null; // OnTerainTick;
        private RegisterCapsEvent handlerRegisterCaps = null; // OnRegisterCaps;
        private DeregisterCapsEvent handlerDeregisterCaps = null; // OnDeregisterCaps;
        private ChatFromWorldEvent handlerChatFromWorld = null; // OnChatFromWorld;
        private ChatFromClientEvent handlerChatFromClient = null; // OnChatFromClient;
        private ChatToClientEvent handlerChatToClient = null; // OnChatToClient;
        private ChatBroadcastEvent handlerChatBroadcast = null; // OnChatBroadcast;
        private ScriptControlEvent handlerScriptControlEvent = null;
        private SignificantClientMovement handlerSignificantClientMovement = null;

        private LandBuy handlerLandBuy = null;
        private LandBuy handlerValidateLandBuy = null;
        private AvatarKillData handlerAvatarKill = null;

        private NoticeNoLandDataFromStorage handlerNoticeNoLandDataFromStorage = null;
        private IncomingLandDataFromStorage handlerIncomingLandDataFromStorage = null;
        private SetAllowForcefulBan handlerSetAllowForcefulBan = null;
        private ParcelPrimCountTainted handlerParcelPrimCountTainted = null;
        private ObjectBeingRemovedFromScene handlerObjectBeingRemovedFromScene = null;

        private EstateToolsSunUpdate handlerEstateToolsSunUpdate = null;

        private ScriptColliding handlerCollidingStart = null;
        private ScriptColliding handlerColliding = null;
        private ScriptColliding handlerCollidingEnd = null;
        private GetScriptRunning handlerGetScriptRunning = null;

        private SunLindenHour handlerCurrentTimeAsLindenSunHour = null;
        private OnSetRootAgentSceneDelegate handlerSetRootAgentScene = null;

        private OarFileLoaded handlerOarFileLoaded = null;
        private OarFileSaved handlerOarFileSaved = null;
        

        public void TriggerGetScriptRunning(IClientAPI controllingClient, UUID objectID, UUID itemID)
        {
            handlerGetScriptRunning = OnGetScriptRunning;
            if (handlerGetScriptRunning != null)
                handlerGetScriptRunning(controllingClient, objectID, itemID);
        }

        public void TriggerOnScriptChangedEvent(uint localID, uint change)
        {
            handlerScriptChangedEvent = OnScriptChangedEvent;
            if (handlerScriptChangedEvent != null)
                handlerScriptChangedEvent(localID, change);
        }

        public void TriggerOnClientMovement(ScenePresence avatar)
        {
            handlerClientMovement = OnClientMovement;
            if (handlerClientMovement != null)
                handlerClientMovement(avatar);
        }

        public void TriggerOnPluginConsole(string[] args)
        {
            handlerPluginConsole = OnPluginConsole;
            if (handlerPluginConsole != null)
                handlerPluginConsole(args);
        }

        public void TriggerOnFrame()
        {
            handlerFrame = OnFrame;
            if (handlerFrame != null)
            {
                handlerFrame();
            }
        }

        public void TriggerOnNewClient(IClientAPI client)
        {
            handlerNewClient = OnNewClient;
            if (handlerNewClient != null)
                handlerNewClient(client);

            if (client is IClientCore)
            {
                handlerClientConnect = OnClientConnect;
                if (handlerClientConnect != null)
                    handlerClientConnect((IClientCore)client);
            }
        }

        public void TriggerOnNewPresence(ScenePresence presence)
        {
            handlerNewPresence = OnNewPresence;
            if (handlerNewPresence != null)
                handlerNewPresence(presence);
        }

        public void TriggerOnRemovePresence(UUID agentId)
        {
            handlerRemovePresence = OnRemovePresence;
            if (handlerRemovePresence != null)
            {
                handlerRemovePresence(agentId);
            }
        }

        public void TriggerParcelPrimCountUpdate()
        {
            handlerParcelPrimCountUpdate = OnParcelPrimCountUpdate;
            if (handlerParcelPrimCountUpdate != null)
            {
                handlerParcelPrimCountUpdate();
            }
        }

        public void TriggerMoneyTransfer(Object sender, MoneyTransferArgs e)
        {
            handlerMoneyTransfer = OnMoneyTransfer;
            if (handlerMoneyTransfer != null)
            {
                handlerMoneyTransfer(sender, e);
            }
        }

        public void TriggerClassifiedPayment(Object sender, ClassifiedPaymentArgs e)
        {
            handlerClassifiedPayment = OnClassifiedPayment;
            if (handlerClassifiedPayment != null)
            {
                handlerClassifiedPayment(sender, e);
            }
        }

        public void TriggerTerrainTick()
        {
            handlerTerrainTick = OnTerrainTick;
            if (handlerTerrainTick != null)
            {
                handlerTerrainTick();
            }
        }

        public void TriggerParcelPrimCountAdd(SceneObjectGroup obj)
        {
            handlerParcelPrimCountAdd = OnParcelPrimCountAdd;
            if (handlerParcelPrimCountAdd != null)
            {
                handlerParcelPrimCountAdd(obj);
            }
        }

        public void TriggerObjectAddedToScene(SceneObjectGroup obj)
        {
            Action<SceneObjectGroup> handler = OnObjectAddedToScene;

            if (handler != null)
            {
                foreach (Action<SceneObjectGroup> d in handler.GetInvocationList())
                {
                    try
                    {
                        d(obj);
                    }
                    catch (Exception e)
                    {
                        m_log.ErrorFormat(
                            "[EVENT MANAGER]: Delegate for TriggerObjectAddedToScene failed - continuing.  {0} {1}",
                            e.Message, e.StackTrace);
                    }
                }
            }
        }

        public void TriggerObjectBeingRemovedFromScene(SceneObjectGroup obj)
        {
            handlerObjectBeingRemovedFromScene = OnObjectBeingRemovedFromScene;
            if (handlerObjectBeingRemovedFromScene != null)
            {
                handlerObjectBeingRemovedFromScene(obj);
            }
        }

        public void TriggerRenderMaterialAddedToPrim(SceneObjectPart part, UUID matID, RenderMaterial material)
        {
            RenderMaterialAdded handler = OnRenderMaterialAddedToPrim;
            
            if (handler != null)
            {
                foreach (RenderMaterialAdded d in handler.GetInvocationList())
                {
                    try
                    {
                        d(part, matID, material);
                    }
                    catch (Exception e)
                    {
                        m_log.ErrorFormat(
                            "[EVENT MANAGER]: Delegate for TriggerRenderMaterialAddedToPrim failed - continuing.  {0} {1}",
                            e.Message, e.StackTrace);
                    }
                }
            }
        }

        public void TriggerRenderMaterialRemovedFromPrim(SceneObjectPart part, UUID MaterialID)
        {
            RenderMaterialRemoved handler = OnRenderMaterialRemovedFromPrim;

            if (handler != null)
            {
                foreach (RenderMaterialRemoved d in handler.GetInvocationList())
                {
                    try
                    {
                        d(part, MaterialID);
                    }
                    catch (Exception e)
                    {
                        m_log.ErrorFormat(
                            "[EVENT MANAGER]: Delegate for TriggerRenderMaterialRemovedFromPrim failed - continuing.  {0} {1}",
                            e.Message, e.StackTrace);
                    }
                }
            }
        }

        /// <summary>
        /// A scene asks its process to restart (an estate manager's "restart region" countdown that has run out, <see cref="Scene.RestartNow"/>): the process answers with
        /// its one restart, which ends it and every region in it (ADR 0037 decision 5). Raised through <see cref="TriggerRestartProcessRequested"/>.
        /// </summary>
        public event Action OnRestartProcessRequested;

        /// <summary>Tells every subscriber the scene wants the process restarted; one that throws does not stop the others hearing it.</summary>
        public void TriggerRestartProcessRequested()
        {
            Action handler = OnRestartProcessRequested;
            if (handler == null)
                return;
            foreach (Action subscriber in handler.GetInvocationList())
            {
                try
                {
                    subscriber();
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[EVENT MANAGER]: Delegate for TriggerRestartProcessRequested failed - continuing.  {0} {1}", e.GetType().Name, e.StackTrace);
                }
            }
        }

        public void TriggerMapTileTainted(WorldMapTaintReason reason, int pcode)
        {
            Action<WorldMapTaintReason, int> handler = OnMapTileTainted;
            if (handler != null)
                handler(reason, pcode);
        }

        public void TriggerRegionOnline()
        {
            Action handler = OnRegionOnline;
            if (handler != null)
                handler();
        }

        public void TriggerObjectsStored(long startedAt)
        {
            Action<long> handler = OnObjectsStored;
            if (handler != null)
                handler(startedAt);
        }

        public void TriggerShutdown()
        {
            handlerShutdown = OnShutdown;
            if (handlerShutdown != null)
                handlerShutdown();
        }

        public void TriggerObjectGrab(uint localID, uint originalID, Vector3 offsetPos, IClientAPI remoteClient, SurfaceTouchEventArgs surfaceArgs)
        {
            handlerObjectGrab = OnObjectGrab;
            if (handlerObjectGrab != null)
            {
                handlerObjectGrab(localID, originalID, offsetPos, remoteClient, surfaceArgs);
            }
        }

        public void TriggerObjectDeGrab(uint localID, uint originalID, IClientAPI remoteClient, SurfaceTouchEventArgs surfaceArg)
        {
            handlerObjectDeGrab = OnObjectDeGrab;
            if (handlerObjectDeGrab != null)
            {
                handlerObjectDeGrab(localID, originalID, remoteClient, surfaceArg);
            }
        }

        public void TriggerObjectGrabUpdate(uint localID, uint originalID, Vector3 offsetPos, IClientAPI remoteClient, SurfaceTouchEventArgs surfaceArgs)
        {
            ObjectGrabUpdateDelegate handler = OnObjectGrabUpdate;
            if (handler != null)
            {
                handler(localID, originalID, offsetPos, remoteClient, surfaceArgs);
            }
        }

        public void TriggerScriptReset(uint localID, UUID itemID)
        {
            handlerScriptReset = OnScriptReset;
            if (handlerScriptReset != null)
            {
                handlerScriptReset(localID, itemID);
            }
        }

        public void TriggerRezScript(uint localID, TaskInventoryItem item, string script, int? startParam, ScriptStartFlags startFlags, 
            string engine, int stateSource, ICompilationListener compilationListener)
        {
            handlerRezScript = OnRezScript;
            if (handlerRezScript != null)
            {
                handlerRezScript(localID, item, script, startParam,
                        startFlags, engine, stateSource, compilationListener);
            }
        }

        public void TriggerStartScript(uint localID, UUID itemID)
        {
            handlerStartScript = OnStartScript;
            if (handlerStartScript != null)
            {
                handlerStartScript(localID, itemID);
            }
        }

        public void TriggerStopScript(uint localID, UUID itemID)
        {
            handlerStopScript = OnStopScript;
            if (handlerStopScript != null)
            {
                handlerStopScript(localID, itemID);
            }
        }

        // This method can either remove a script or replace it with a new one.
        // If replaceArgs is null, it's a Remove and remaining parameters ignored.
        // If replaceArgs is not null, it's a Remove + Add(replaceArgs, allowedDrop, fireEvents).
        public void TriggerRemoveScript(uint localID, UUID itemID, SceneObjectPart part, ScriptPostUnloadDelegate callback, ReplaceItemArgs replaceArgs, bool allowDrop, bool fireEvents)
        {
            handlerRemoveScript = OnRemoveScript;
            if (handlerRemoveScript != null)
            {
                handlerRemoveScript(localID, itemID, part, callback, allowDrop, fireEvents, replaceArgs);
            }
        }

        public void TriggerReloadScript(uint localID, UUID itemID, string script, int? startParam, ScriptStartFlags startFlags, string engine,
            int stateSource, ICompilationListener compilationListener)
        {
            ReloadScript handlerReloadScript = OnReloadScript;
            if (handlerReloadScript != null)
            {
                handlerReloadScript(localID, itemID, script, startParam, startFlags, engine,
                    stateSource, compilationListener);
            }
        }


        public void TriggerOnSceneObjectPartCopy(SceneObjectPart copy, SceneObjectPart original, bool userExposed)
        {
            SceneObjectPartCopyDelegate handlerSceneObjectPartCopy = OnSceneObjectPartCopy;
            if (handlerSceneObjectPartCopy != null)
            {
                handlerSceneObjectPartCopy(copy, original, userExposed);
            }
        }


        public void TriggerOnParcelPropertiesUpdateRequest(LandUpdateArgs args,
                        int local_id, IClientAPI remote_client)
        {
            ParcelPropertiesUpdateRequest handler = OnParcelPropertiesUpdateRequest;
            if (handler != null)
            {
                foreach (ParcelPropertiesUpdateRequest d in handler.GetInvocationList())
                {
                    try
                    {
                        d(args, local_id, remote_client);
                    }
                    catch (Exception e)
                    {
                        m_log.ErrorFormat(
                            "[EVENT MANAGER]: Delegate for TriggerOnSceneObjectPartCopy failed - continuing.  {0} {1}",
                            e.Message, e.StackTrace);
                    }
                }
            }
        }

        public bool TriggerGroupMove(UUID groupID, Vector3 delta)
        {
            handlerSceneGroupMove = OnSceneGroupMove;

            if (handlerSceneGroupMove != null)
            {
                return handlerSceneGroupMove(groupID, delta);
            }
            return true;
        }

        public bool TriggerGroupSpinStart(UUID groupID)
        {
            handlerSceneGroupSpinStarted = OnSceneGroupSpinStart;

            if (handlerSceneGroupSpinStarted != null)
            {
                return handlerSceneGroupSpinStarted(groupID);
            }
            return true;
        }

        public bool TriggerGroupSpin(UUID groupID, Quaternion rotation)
        {
            handlerSceneGroupSpin = OnSceneGroupSpin;

            if (handlerSceneGroupSpin != null)
            {
                return handlerSceneGroupSpin(groupID, rotation);
            }
            return true;
        }

        public void TriggerGroupGrab(UUID groupID, Vector3 offset, UUID userID)
        {
            handlerSceneGroupGrab = OnSceneGroupGrab;
            if (handlerSceneGroupGrab != null)
            {
                handlerSceneGroupGrab(groupID, offset, userID);
            }
        }

        public void TriggerLandObjectAdded(ILandObject newParcel)
        {
            handlerLandObjectAdded = OnLandObjectAdded;

            if (handlerLandObjectAdded != null)
            {
                handlerLandObjectAdded(newParcel);
            }
        }

        public void TriggerLandObjectRemoved(UUID globalID)
        {
            handlerLandObjectRemoved = OnLandObjectRemoved;
            if (handlerLandObjectRemoved != null)
            {
                handlerLandObjectRemoved(globalID);
            }
        }

        public void TriggerLandObjectUpdated(uint localParcelID, ILandObject newParcel)
        {
            //triggerLandObjectRemoved(localParcelID);

            TriggerLandObjectAdded(newParcel);
        }

        public void TriggerAvatarEnteringNewParcel(ScenePresence avatar, int localLandID, UUID regionID)
        {
            handlerAvatarEnteringNewParcel = OnAvatarEnteringNewParcel;

            if (handlerAvatarEnteringNewParcel != null)
            {
                handlerAvatarEnteringNewParcel(avatar, localLandID, regionID);
            }
        }

        public void TriggerIncomingInstantMessage(GridInstantMessage message)
        {
            handlerIncomingInstantMessage = OnIncomingInstantMessage;
            if (handlerIncomingInstantMessage != null)
            {
                handlerIncomingInstantMessage(message);
            }
        }

        public void TriggerUnhandledInstantMessage(GridInstantMessage message)
        {
            handlerUnhandledInstantMessage = OnUnhandledInstantMessage;
            if (handlerUnhandledInstantMessage != null)
            {
                handlerUnhandledInstantMessage(message);
            }
        }

        public void TriggerClientClosed(UUID ClientID, Scene scene)
        {
            handlerClientClosed = OnClientClosed;
            if (handlerClientClosed != null)
            {
                handlerClientClosed(ClientID, scene);
            }
        }

        public void TriggerOnMakeChildAgent(ScenePresence presence)
        {
            handlerMakeChildAgent = OnMakeChildAgent;
            if (handlerMakeChildAgent != null)
            {
                handlerMakeChildAgent(presence);
            }
        }

        public void TriggerOnMakeRootAgent(ScenePresence presence)
        {
            handlerMakeRootAgent = OnMakeRootAgent;
            if (handlerMakeRootAgent != null)
            {
                handlerMakeRootAgent(presence);
            }
        }

        public void TriggerOnRegisterCaps(UUID agentID, Caps caps)
        {
            handlerRegisterCaps = OnRegisterCaps;
            if (handlerRegisterCaps != null)
            {
                handlerRegisterCaps(agentID, caps);
            }
        }

        public void TriggerOnDeregisterCaps(UUID agentID, Caps caps)
        {
            handlerDeregisterCaps = OnDeregisterCaps;
            if (handlerDeregisterCaps != null)
            {
                handlerDeregisterCaps(agentID, caps);
            }
        }

        public void TriggerLandBuy(Object sender, LandBuyArgs e)
        {
            handlerLandBuy = OnLandBuy;
            if (handlerLandBuy != null)
            {
                handlerLandBuy(sender, e);
            }
        }

        public void TriggerLandBuyPaid(Object sender, LandBuyArgs e)
        {
            LandBuy handler = OnLandBuyPaid;
            if (handler != null)
            {
                handler(sender, e);
            }
        }

        public void TriggerValidateLandBuy(Object sender, LandBuyArgs e)
        {
            handlerValidateLandBuy = OnValidateLandBuy;
            if (handlerValidateLandBuy != null)
            {
                handlerValidateLandBuy(sender, e);
            }
        }

        public void TriggerAtTargetEvent(uint localID, int handle, Vector3 targetpos, Vector3 currentpos)
        {
            handlerScriptAtTargetEvent = OnScriptAtTargetEvent;
            if (handlerScriptAtTargetEvent != null)
            {
                handlerScriptAtTargetEvent(localID, handle, targetpos, currentpos);
            }
        }

        public void TriggerNotAtTargetEvent(uint localID)
        {
            handlerScriptNotAtTargetEvent = OnScriptNotAtTargetEvent;
            if (handlerScriptNotAtTargetEvent != null)
            {
                handlerScriptNotAtTargetEvent(localID);
            }
        }

        internal void TriggerAtRotTargetEvent(uint localId, int handle, Quaternion targetRot, Quaternion currentRot)
        {
            ScriptAtRotTargetEvent handlerScriptAtRotTargetEvent = OnScriptAtRotTargetEvent;
            if (handlerScriptAtRotTargetEvent != null)
            {
                handlerScriptAtRotTargetEvent(localId, handle, targetRot, currentRot);
            }
        }

        internal void TriggerNotAtRotTargetEvent(uint localId)
        {
            ScriptNotAtRotTargetEvent handlerScriptNotAtRotTargetEvent = OnScriptNotAtRotTargetEvent;
            if (handlerScriptNotAtRotTargetEvent != null)
            {
                handlerScriptNotAtRotTargetEvent(localId);
            }
        }

        public void TriggerAvatarKill(uint KillerObjectLocalID, ScenePresence DeadAvatar)
        {
            handlerAvatarKill = OnAvatarKilled;
            if (handlerAvatarKill != null)
            {
                handlerAvatarKill(KillerObjectLocalID, DeadAvatar);
            }
        }

        public void TriggerSignificantClientMovement(IClientAPI client)
        {
            handlerSignificantClientMovement = OnSignificantClientMovement;
            if (handlerSignificantClientMovement != null)
            {
                handlerSignificantClientMovement(client);
            }
        }

        public void TriggerOnChatFromWorld(Object sender, OSChatMessage chat)
        {
            handlerChatFromWorld = OnChatFromWorld;
            if (handlerChatFromWorld != null)
            {
                handlerChatFromWorld(sender, chat);
            }
        }

        public void TriggerOnChatFromClient(Object sender, OSChatMessage chat)
        {
            handlerChatFromClient = OnChatFromClient;
            if (handlerChatFromClient != null)
            {
                handlerChatFromClient(sender, chat);
            }
        }

        public void TriggerOnChatToClient(string message, UUID fromID, UUID toID,
            UUID regionID, uint timestamp, ChatToClientType type)
        {
            handlerChatToClient = OnChatToClient;
            if (handlerChatToClient != null)
                handlerChatToClient(message, fromID, toID, regionID, timestamp, type);
        }

        public void TriggerOnChatBroadcast(Object sender, OSChatMessage chat)
        {
            handlerChatBroadcast = OnChatBroadcast;
            if (handlerChatBroadcast != null)
            {
                handlerChatBroadcast(sender, chat);
            }
        }

        internal void TriggerControlEvent(uint p, UUID scriptUUID, UUID avatarID, uint held, uint _changed)
        {
            handlerScriptControlEvent = OnScriptControlEvent;
            if (handlerScriptControlEvent != null)
            {
                handlerScriptControlEvent(p, scriptUUID,  avatarID, held, _changed);
            }
        }

        public void TriggerNoticeNoLandDataFromStorage()
        {
            handlerNoticeNoLandDataFromStorage = OnNoticeNoLandDataFromStorage;
            if (handlerNoticeNoLandDataFromStorage != null)
            {
                handlerNoticeNoLandDataFromStorage();

            }
        }

        public void TriggerIncomingLandDataFromStorage(List<LandData> landData)
        {
            handlerIncomingLandDataFromStorage = OnIncomingLandDataFromStorage;
            if (handlerIncomingLandDataFromStorage != null)
            {
                handlerIncomingLandDataFromStorage(landData);

            }
        }

        public void TriggerSetAllowForcefulBan(bool allow)
        {
            handlerSetAllowForcefulBan = OnSetAllowForcefulBan;
            if (handlerSetAllowForcefulBan != null)
            {
                handlerSetAllowForcefulBan(allow);

            }
        }

        public void TriggerParcelPrimCountTainted()
        {
            handlerParcelPrimCountTainted = OnParcelPrimCountTainted;
            if (handlerParcelPrimCountTainted != null)
            {
                handlerParcelPrimCountTainted();
            }
        }

        /// <summary>
        /// Updates the system as to how the position of the sun should be handled.
        /// </summary>
        /// <param name="regionHandle"></param>
        /// <param name="FixedTime">True if the Sun Position is fixed</param>
        /// <param name="useEstateTime">True if the Estate Settings should be used instead of region</param>
        /// <param name="FixedSunHour">The hour 0.0 <= FixedSunHour <= 24.0 at which the sun is fixed at. Sun Hour 0 is sun-rise, when Day/Night ratio is 1:1</param>
        public void TriggerEstateToolsSunUpdate(ulong regionHandle, bool FixedTime, bool useEstateTime, float FixedSunHour)
        {
            handlerEstateToolsSunUpdate = OnEstateToolsSunUpdate;
            if (handlerEstateToolsSunUpdate != null)
            {
                handlerEstateToolsSunUpdate(regionHandle, FixedTime, useEstateTime, FixedSunHour);
            }
        }

        public float GetCurrentTimeAsSunLindenHour()
        {
            handlerCurrentTimeAsLindenSunHour = OnGetCurrentTimeAsLindenSunHour;
            if (handlerCurrentTimeAsLindenSunHour != null)
            {
                return handlerCurrentTimeAsLindenSunHour();
            }
            return 6;
        }

        public void TriggerOarFileLoaded(Guid requestId, string message)
        {
            handlerOarFileLoaded = OnOarFileLoaded;
            if (handlerOarFileLoaded != null)
                handlerOarFileLoaded(requestId, message);
        }
        
        public void TriggerOarFileSaved(Guid requestId, string message)
        {
            handlerOarFileSaved = OnOarFileSaved;
            if (handlerOarFileSaved != null)
                handlerOarFileSaved(requestId, message);
        }        

        /// <summary>
        /// Whether collision events reach scripts. False while the region's collision events are switched off (the estate's debug tab, the console's <c>debug scene</c>,
        /// <c>PUT /v1/running-regions/{id}/debug</c>): the six triggers below, the one way a collision reaches a script, then do nothing. Not stored. The physics scene and the
        /// collision sounds are not touched.
        /// </summary>
        public volatile bool CollisionEventsEnabled = true;

        public void TriggerScriptCollidingStart(uint localId, ColliderArgs colliders)
        {
            if (!CollisionEventsEnabled)
                return;
            handlerCollidingStart = OnScriptColliderStart;
            if (handlerCollidingStart != null)
                handlerCollidingStart(localId, colliders);
        }

        public void TriggerScriptColliding(uint localId, ColliderArgs colliders)
        {
            if (!CollisionEventsEnabled)
                return;
            handlerColliding = OnScriptColliding;
            if (handlerColliding != null)
                handlerColliding(localId, colliders);
        }

        public void TriggerScriptCollidingEnd(uint localId, ColliderArgs colliders)
        {
            if (!CollisionEventsEnabled)
                return;
            handlerCollidingEnd = OnScriptCollidingEnd;
            if (handlerCollidingEnd != null)
                handlerCollidingEnd(localId, colliders);
        }

        public void TriggerRestateRootAgentScene(UUID agentID, Scene scene)
        {
            OnRestateRootAgentScene?.Invoke(agentID, scene);
        }

        public void TriggerForgetRootAgentScene(UUID agentID, Scene scene)
        {
            OnForgetRootAgentScene?.Invoke(agentID, scene);
        }

        public void TriggerSetRootAgentScene(UUID agentID, Scene scene)
        {
            handlerSetRootAgentScene = OnSetRootAgentScene;
            if (handlerSetRootAgentScene != null)
                handlerSetRootAgentScene(agentID, scene);
        }

        public void TriggerOnCompletedMovementToNewRegion(ScenePresence presence)
        {
            OnCompletedMovementToNewRegion handlerCompletedMovementToRegion
                = OnCompleteMovementToRegion;

            if (handlerCompletedMovementToRegion != null)
            {
                handlerCompletedMovementToRegion(presence);
            }
        }

        public void TriggerCompileScript(string scriptSource, ICompilationListener compListener)
        {
            CompileScript compileScriptHandler = OnCompileScript;

            if (compileScriptHandler != null)
            {
                compileScriptHandler(scriptSource, compListener);
            }
        }

        public void TriggerOnAttachObject(UUID avatarId, uint localId)
        {
            AttachObject attachObjectHandler = OnAttachObject;

            if (attachObjectHandler != null)
            {
                attachObjectHandler(avatarId, localId);
            }
        }

        public void TriggerOnDetachObject(uint localId)
        {
            DetachObject detachObjectHandler = OnDetachObject;

            if (detachObjectHandler != null)
            {
                detachObjectHandler(localId);
            }
        }

        public void TriggerGroupCrossedToNewParcel(SceneObjectGroup group, ILandObject oldParcel, ILandObject newParcel)
        {
            GroupCrossedToNewParcelDelegate handler = OnGroupCrossedToNewParcel;
            if (handler != null)
            {
                handler(group, oldParcel, newParcel);
            }
        }

        public void TriggerOnSOGOwnerGroupChanged(SceneObjectGroup group, UUID oldGroup, UUID newGroup)
        {
            SOGOwnerGroupChangedDelegate handler = OnSOGOwnerGroupChanged;
            if (handler != null)
            {
                handler(group, oldGroup, newGroup);
            }
        }

        public void TriggerIncomingAvatarsOnGroup(SceneObjectGroup group, int numAvatars)
        {
            IncomingAvatarsOnGroupDelegate handler = OnIncomingAvatarsOnGroup;
            if (handler != null)
            {
                handler(group, numAvatars);
            }
        }

        public void TriggerScriptLandCollidingStart(uint localId, Vector3 pos)
        {
            if (!CollisionEventsEnabled)
                return;
            ScriptLandColliding handlerCollidingStart = OnScriptLandCollidingStart;
            if (handlerCollidingStart != null)
                handlerCollidingStart(localId, pos);
        }

        public void TriggerScriptLandColliding(uint localId, Vector3 pos)
        {
            if (!CollisionEventsEnabled)
                return;
            ScriptLandColliding handlerColliding = OnScriptLandColliding;
            if (handlerColliding != null)
                handlerColliding(localId, pos);
        }

        public void TriggerScriptLandCollidingEnd(uint localId, Vector3 pos)
        {
            if (!CollisionEventsEnabled)
                return;
            ScriptLandColliding handlerCollidingEnd = OnScriptLandCollidingEnd;
            if (handlerCollidingEnd != null)
                handlerCollidingEnd(localId, pos);
        }

        public void TriggerBotPathUpdateEvent(UUID itemID, UUID botID, int flag, List<object> parameters)
        {
            BotPathUpdateEvent handlerUpdateEvent = OnBotPathUpdateEvent;
            if (handlerUpdateEvent != null)
                handlerUpdateEvent(itemID, botID, flag, parameters);
        }

        internal void TriggerAvatarLeavingRegion(ScenePresence agent, SimpleRegionInfo newRegion)
        {
            AvatarLeavingRegion handlerAvatarLeavingRegion = OnAvatarLeavingRegion;
            if (handlerAvatarLeavingRegion != null)
                handlerAvatarLeavingRegion(agent, newRegion);
        }

        public void TriggerPrepareScriptPrograms(SceneObjectGroup sog)
        {
            PrepareScriptProgramsDelegate handler = OnPrepareScriptPrograms;
            if (handler != null)
                handler(sog);
        }

        public void TriggerOnGroupBeginInTransit(SceneObjectGroup sog)
        {
            OnGroupBeginInTransitDelegate handler = OnGroupBeginInTransit;
            if (handler != null)
                handler(sog);
        }

        public void TriggerOnGroupEndInTransit(SceneObjectGroup sog, bool transitSuccess)
        {
            OnGroupEndInTransitDelegate handler = OnGroupEndInTransit;
            if (handler != null)
                handler(sog, transitSuccess);
        }

        public void TriggerOnCrossedAvatarReady(SceneObjectPart sop, UUID agentId)
        {
            OnCrossedAvatarReadyDelegate handler = OnCrossedAvatarReady;
            if (handler != null)
                handler(sop, agentId);
        }

        public bool TriggerOnAuthorizeUser(UUID agentID, string firstName, string lastName, string clientVersion, ref string reason)
        {
            OnAuthorizeUserDelegate handler = OnAuthorizeUser;
            if (handler == null) return true;

            foreach (OnAuthorizeUserDelegate authUser in handler.GetInvocationList())
            {
                if (!authUser(agentID, firstName, lastName, clientVersion, ref reason))
                {
                    return false;
                }
            }

            return true;
        }

        public bool TriggerOnBeforeSendInstantMessage(GridInstantMessage im)
        {
            OnBeforeSendInstantMessageDelegate handler = OnBeforeSendInstantMessage;
            if (handler == null) return true;

            foreach (OnBeforeSendInstantMessageDelegate sendIM in handler.GetInvocationList())
            {
                if (!sendIM(im))
                {
                    return false;
                }
            }

            return true;
        }

        public bool TriggerOnBeforeProvisionVoiceAccount(UUID avatarId, string avatarName)
        {
            OnBeforeProvisionVoiceAccountDelegate handler = OnBeforeProvisionVoiceAccount;
            if (handler == null) return true;

            foreach (OnBeforeProvisionVoiceAccountDelegate pva in handler.GetInvocationList())
            {
                if (!pva(avatarId, avatarName))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
