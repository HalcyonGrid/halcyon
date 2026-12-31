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

using Halcyon.Region.Framework.Interfaces;
using Halcyon.Scripting.Interfaces;
using Halcyon.Region.Framework.Scenes;
using log4net;
using System.Reflection;

using Halcyon.Phlox.Glue;
using Halcyon.Phlox.Types;
using Halcyon.Framework;
using LibreMetaverse;
using Halcyon.Configuration;
using System.Threading;
using Halcyon.Region.Framework;
using Halcyon.Region.CoreModules.Capabilities;

namespace Halcyon.Scripting
{
    public delegate void WorkArrivedDelegate();

    public class EngineInterface : INonSharedRegionModule, IScriptEngine, IScriptModule
    {
        public const System.Threading.ThreadPriority SUBTASK_PRIORITY = System.Threading.ThreadPriority.Lowest;

        /// <summary>
        /// Amount of time to wait for state data from the script engine before we give up
        /// </summary>
        private const int STATE_REQUEST_TIMEOUT = 10 * 1000;

        private static readonly ILog _log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        Scene _scene;
        ScriptLoader _scriptLoader;
        ExecutionScheduler _exeScheduler;

        /// <summary>For tests: the scheduler of the engine.</summary>
        internal ExecutionScheduler Scheduler { get { return _exeScheduler; } }
        internal MasterScheduler _masterScheduler;
        SupportedEventList _eventList = new SupportedEventList();
        EventRouter _eventRouter;
        StateManager _stateManager;
        RegionScriptTime _scriptTime;

        private IConfigSource _configSource;
        public IConfig _scriptConfigSource;
        
        private bool _enabled;

        public string Name
        {
            get 
            {
                return "Phlox";
            }
        }

        public Type ReplaceableInterface
        {
            get { return null; }
        }

        public void Initialize(Halcyon.Configuration.IConfigSource source)
        {
            _configSource = source;

            Preload();
        }

        private static void PreloadMethods(Type type)
        {
            foreach (var method in type.GetMethods(BindingFlags.DeclaredOnly |
                                BindingFlags.NonPublic |
                                BindingFlags.Public | BindingFlags.Instance |
                                BindingFlags.Static))
            {
                if (method.IsAbstract)
                    continue;
                if (method.ContainsGenericParameters || method.IsGenericMethod || method.IsGenericMethodDefinition)
                    continue;
                if ((method.Attributes & MethodAttributes.PinvokeImpl) > 0)
                    continue;

                try
                {
                    System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(method.MethodHandle);
                }
                catch
                {
                }
            }
        }

        private static void Preload()
        {
            foreach (var type in Assembly.GetExecutingAssembly().GetTypes())
            {
                PreloadMethods(type);
            }

            foreach (var type in Assembly.GetAssembly(typeof(Halcyon.Phlox.VM.Interpreter)).GetTypes())
            {
                PreloadMethods(type);
            }
        }

        public void Close()
        {
            
        }

        private void WorkArrived()
        {
            _masterScheduler.WorkArrived();
        }

        /// <summary>
        /// A reason the simulator must not start: <c>[Phlox] AllowGodFunctions</c> is on while the permissions module
        /// bypasses every permission check (no <c>[Startup] serverside_object_permissions = true</c>), or null.
        /// </summary>
        public static string GodFunctionsConfigurationProblem(Halcyon.Configuration.IConfigSource source, bool permissionsBypassed)
        {
            if (!permissionsBypassed || source == null || !(source.Configs["Phlox"]?.GetBoolean("AllowGodFunctions", false) ?? false))
                return null;

            return "[Phlox] AllowGodFunctions is on, but this region does not enforce permissions ([Startup] "
                + "serverside_object_permissions is not true), so the god functions (llSetObjectPermMask, llSetInventoryPermMask, "
                + "llGodLikeRezObject) would run in a region with no permission model to be exempt from. Set "
                + "serverside_object_permissions = true, or turn AllowGodFunctions off.";
        }

        public void AddRegion(Scene scene)
        {
            if (ConfigSource.Configs[ScriptEngineName] == null)
                ConfigSource.AddConfig(ScriptEngineName);

            _scriptConfigSource = ConfigSource.Configs[ScriptEngineName];

            _enabled = _scriptConfigSource.GetBoolean("Enabled", true);
            
            if (!_enabled) return;

            IWorldComm comms = scene.RequestModuleInterface<IWorldComm>();
            if (comms == null)
            {
                _log.Error("[Phlox]: Script engine can not start, no worldcomm module found");
                return;
            }

            comms.SetWorkArrivedDelegate(this.WorkArrived);

            _scene = scene;
            
            _exeScheduler = new ExecutionScheduler(this.WorkArrived, this, comms);
            _scriptTime = new RegionScriptTime(scene.RegionInfo.RegionID, scene.RegionInfo.RegionName);
            _exeScheduler.ScriptTime = _scriptTime;
            _stateManager = new StateManager(_exeScheduler);
            _exeScheduler.StateManager = _stateManager;

            _scriptLoader = new ScriptLoader(scene.CommsManager.AssetCache, _exeScheduler, this.WorkArrived, this);
            _scriptLoader.StateManager = _stateManager;

            _masterScheduler = new MasterScheduler(_exeScheduler, _scriptLoader, _stateManager);
            _eventRouter = new EventRouter(this);

            _scene.EventManager.OnRezScript += new EventManager.NewRezScript(EventManager_OnRezScript);
            _scene.EventManager.OnRemoveScript += new EventManager.RemoveScript(EventManager_OnRemoveScript);
            _scene.EventManager.OnReloadScript += new EventManager.ReloadScript(EventManager_OnReloadScript);
            _scene.EventManager.OnScriptReset += new EventManager.ScriptResetDelegate(EventManager_OnScriptReset);
            _scene.EventManager.OnGetScriptRunning += new EventManager.GetScriptRunning(EventManager_OnGetScriptRunning);
            _scene.EventManager.OnStartScript += new EventManager.StartScript(EventManager_OnStartScript);
            _scene.EventManager.OnStopScript += new EventManager.StopScript(EventManager_OnStopScript);
            _scene.EventManager.OnCompileScript += new EventManager.CompileScript(EventManager_OnCompileScript);
            _scene.EventManager.OnGroupCrossedToNewParcel += new EventManager.GroupCrossedToNewParcelDelegate(EventManager_OnGroupCrossedToNewParcel);
            _scene.EventManager.OnSOGOwnerGroupChanged += new EventManager.SOGOwnerGroupChangedDelegate(EventManager_OnSOGOwnerGroupChanged);
            _scene.EventManager.OnCrossedAvatarReady += OnCrossedAvatarReady;
            _scene.EventManager.OnPrepareScriptPrograms += EventManager_OnPrepareScriptPrograms;
            _scene.EventManager.OnGroupBeginInTransit += EventManager_OnGroupBeginInTransit;
            _scene.EventManager.OnGroupEndInTransit += EventManager_OnGroupEndInTransit;

            // Last, so that nothing above can throw after the region is observed and leave its entry in the metrics (nothing unregisters a region whose engine did not start).
            ScriptingMetrics.Register(_scriptTime);

            _masterScheduler.Start();

            _scene.StackModuleInterface<IScriptModule>(this);

            Halcyon.Phlox.Util.Preloader.Preload();
        }

        void EventManager_OnGroupEndInTransit(SceneObjectGroup sog, bool transitSuccess)
        {
            if (!transitSuccess)
            {
                sog.ForEachPart(delegate(SceneObjectPart part)
                {
                    foreach (TaskInventoryItem script in part.Inventory.GetScripts())
                    {
                        _exeScheduler.ChangeEnabledStatus(script.ItemID, EnableDisableFlag.CrossingWaitEnable);
                    }
                });
            }
        }

        /// <summary>A crossed object has arrived: the loader starts getting the programs of its scripts ready while the object is built into the region.</summary>
        void EventManager_OnPrepareScriptPrograms(SceneObjectGroup sog)
        {
            if (!_scene.ScriptsEnabled || _scene.RegionInfo.RegionSettings.DisableScripts)
                return;     // the scripts will not start, so nothing is made ready for them

            List<UUID> assetIds = new List<UUID>();
            sog.ForEachPart(delegate(SceneObjectPart part)
            {
                foreach (TaskInventoryItem script in part.Inventory.GetScripts())
                    assetIds.Add(script.AssetID);
            });

            _scriptLoader.PostPrepareRequest(assetIds.Distinct());
        }

        void EventManager_OnGroupBeginInTransit(SceneObjectGroup sog)
        {
            if (_log.IsDebugEnabled && !sog.IsAttachment)
            {
                // The object's scripts stop here for the crossing (docs/crossings.md): the group's id and the time only.
                _log.DebugFormat(System.Globalization.CultureInfo.InvariantCulture, "[CROSSING]: {0} object scripts stopped for the crossing at {1}", sog.UUID, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            }

            sog.ForEachPart(delegate(SceneObjectPart part)
            {
                foreach (TaskInventoryItem script in part.Inventory.GetScripts())
                {
                    _exeScheduler.ChangeEnabledStatus(script.ItemID, EnableDisableFlag.CrossingWaitDisable);
                }
            });
        }

        void EventManager_OnSOGOwnerGroupChanged(SceneObjectGroup sog, UUID oldGroup, UUID newGroup)
        {
            ILandObject parcel = _scene.LandChannel.GetLandObject(sog.RootPart.GroupPosition.X, sog.RootPart.GroupPosition.Y);
            bool scriptsCanRun = ScriptsCanRun(parcel, sog.RootPart);

            EnableDisableFlag flag =
                    scriptsCanRun ? EnableDisableFlag.ParcelEnable : EnableDisableFlag.ParcelDisable;

            sog.ForEachPart(delegate(SceneObjectPart part)
            {
                foreach (TaskInventoryItem script in part.Inventory.GetScripts())
                {
                    _exeScheduler.ChangeEnabledStatus(script.ItemID, flag);
                }
            });
        }

        public bool ScriptsCanRun(ILandObject parcel, SceneObjectPart hostPart)
        {
            if (hostPart.ParentGroup.IsAttachment)
                return true;

            if (parcel == null)
                return false;

            bool parcelAllowsOtherScripts = (parcel.landData.Flags & (uint)ParcelFlags.AllowOtherScripts) != 0;
            bool parcelAllowsGroupScripts = (parcel.landData.Flags & (uint)ParcelFlags.AllowGroupScripts) != 0;
            bool parcelMatchesObjectGroup = parcel.landData.GroupID == hostPart.GroupID;
            bool ownerOwnsParcel = parcel.landData.OwnerID == hostPart.OwnerID;

            if (ownerOwnsParcel ||
                parcelAllowsOtherScripts ||
                (parcelAllowsGroupScripts && parcelMatchesObjectGroup))
            {
                return true;
            }

            return false;
        }

        void EventManager_OnGroupCrossedToNewParcel(SceneObjectGroup group, ILandObject oldParcel, ILandObject newParcel)
        {
            if (group.IsAttachment)
            {
                //attachment scripts always run and are unaffected by crossings
                return;
            }

            bool scriptsCouldRun = false;
            bool scriptsCanRun = false;

            bool oldParcelAllowedOtherScripts = oldParcel != null && (oldParcel.landData.Flags & (uint)ParcelFlags.AllowOtherScripts) != 0;
            bool oldParcelAllowedGroupScripts = oldParcel != null && (oldParcel.landData.Flags & (uint)ParcelFlags.AllowGroupScripts) != 0;
            bool oldParcelMatchesObjectGroup = oldParcel != null && oldParcel.landData.GroupID == group.GroupID;
            bool ownerOwnedOldParcel = oldParcel != null && oldParcel.landData.OwnerID == group.OwnerID;

            bool newParcelAllowsOtherScripts = newParcel != null && (newParcel.landData.Flags & (uint)ParcelFlags.AllowOtherScripts) != 0;
            bool newParcelAllowsGroupScripts = newParcel != null && (newParcel.landData.Flags & (uint)ParcelFlags.AllowGroupScripts) != 0;
            bool newParcelMatchesObjectGroup = newParcel != null && newParcel.landData.GroupID == group.GroupID;
            bool ownerOwnsNewParcel = newParcel != null && newParcel.landData.OwnerID == group.OwnerID;

            if (oldParcel == null ||
                ownerOwnedOldParcel ||
                oldParcelAllowedOtherScripts ||
                (oldParcelAllowedGroupScripts && oldParcelMatchesObjectGroup))
            {
                scriptsCouldRun = true;
            }

            if (ownerOwnsNewParcel ||
                newParcelAllowsOtherScripts ||
                (newParcelAllowsGroupScripts && newParcelMatchesObjectGroup))
            {
                scriptsCanRun = true;
            }

            List<TaskInventoryItem> scripts = new List<TaskInventoryItem>();
            if (scriptsCanRun != scriptsCouldRun)
            {
                EnableDisableFlag flag = 
                    scriptsCanRun ? EnableDisableFlag.ParcelEnable : EnableDisableFlag.ParcelDisable;

                if (flag == EnableDisableFlag.ParcelDisable)
                {
                    //do not parcel disable any scripted group that is holding avatar controls
                    if (group.HasAvatarControls)
                    {
                        return;
                    }
                }

                group.ForEachPart(delegate(SceneObjectPart part)
                {
                    foreach (TaskInventoryItem script in part.Inventory.GetScripts())
                    {
                        _exeScheduler.ChangeEnabledStatus(script.ItemID, flag);
                    }
                });
            }
        }

        void EventManager_OnCompileScript(string scriptSource, Halcyon.Region.Framework.Interfaces.ICompilationListener compListener)
        {
            //compile script to get error output only, do not start a run
            CompilerFrontend frontEnd = new CompilerFrontend(new CompilationListenerAdaptor(compListener));
            ScriptingMetrics.TimeCompile(() => frontEnd.Compile(scriptSource));
        }

        void EventManager_OnStopScript(uint localID, LibreMetaverse.UUID itemID)
        {
            _exeScheduler.ChangeEnabledStatus(itemID, EnableDisableFlag.GeneralDisable);
        }

        void EventManager_OnStartScript(uint localID, LibreMetaverse.UUID itemID)
        {
            _exeScheduler.ChangeEnabledStatus(itemID, EnableDisableFlag.GeneralEnable);
        }

        void EventManager_OnGetScriptRunning(Halcyon.Framework.IClientAPI controllingClient, 
            LibreMetaverse.UUID objectID, LibreMetaverse.UUID itemID)
        {
            _exeScheduler.PostScriptInfoRequest(new ScriptInfoRequest(itemID, ScriptInfoRequest.Type.ScriptRunningRequest,
                delegate(ScriptInfoRequest req)
                {
                    IEventQueue eq = World.RequestModuleInterface<IEventQueue>();
                    if (eq != null)
                    {
                        eq.Enqueue(EventQueueHelper.ScriptRunningReplyEvent(objectID, itemID, req.IsRunning, false),
                           controllingClient.AgentId);
                    }
                }
            ));
        }

        void EventManager_OnScriptReset(uint localID, LibreMetaverse.UUID itemID)
        {
            _exeScheduler.ResetScript(itemID);
        }

        void EventManager_OnRemoveScript(uint localID, LibreMetaverse.UUID itemID, SceneObjectPart part, EventManager.ScriptPostUnloadDelegate callback, bool allowedDrop, bool fireEvents, ReplaceItemArgs replaceArgs)
        {
            _scriptLoader.PostLoadUnloadRequest(
                new LoadUnloadRequest
                {
                    RequestType = LoadUnloadRequest.LUType.Unload,
                    LocalId = localID,
                    CrossedInto = part?.ParentGroup?.ScriptCrossing,
                    PostUnloadCallback = callback,
                    CallbackParams = new LoadUnloadRequest.UnloadCallbackParams
                    {
                        Prim = part,
                        ItemId = itemID,
                        AllowedDrop = allowedDrop,
                        FireEvents = fireEvents,
                        ReplaceArgs = replaceArgs,
                    }
                });
        }

        void EventManager_OnRezScript(uint localID, TaskInventoryItem item, string script,
            int? startParam, ScriptStartFlags startFlags, string engine, int stateSource, ICompilationListener listener)
        {
            //try to find the prim associated with the localid
            SceneObjectPart part = _scene.SceneGraph.GetPrimByLocalId(localID);
            if (part == null)
            {
                _log.ErrorFormat("[Phlox]: Unable to load script {0}. Prim {1} no longer exists",
                    item.ItemID, localID);
                return;
            }

            ILandObject parcel = _scene.LandChannel.GetLandObject(part.GroupPosition.X, part.GroupPosition.Y);
            bool startDisabled = !ScriptsCanRun(parcel, part);

            _scriptLoader.PostLoadUnloadRequest(new LoadUnloadRequest
            {
                RequestType = LoadUnloadRequest.LUType.Load,
                OldItemId = item.OldItemID,
                PostOnRez = (startFlags & ScriptStartFlags.PostOnRez) != 0,
                ChangedRegionStart = (startFlags & ScriptStartFlags.ChangedRegionStart) != 0,
                StartParam = startParam,
                StateSource = (Halcyon.Region.Framework.ScriptStateSource)stateSource,
                Listener = listener,
                StartLocalDisabled = startDisabled,
                StartGlobalDisabled = (startFlags & ScriptStartFlags.StartGloballyDisabled) != 0,
                FromCrossing = (startFlags & ScriptStartFlags.FromCrossing) != 0,
                ScriptsStopped = (startFlags & ScriptStartFlags.FromCrossing) != 0 ? part.ParentGroup.ScriptsStoppedByCrossing : null,
                CallbackParams = new LoadUnloadRequest.UnloadCallbackParams
                {
                    Prim = part,
                    ItemId = item.ItemID,
                    ReplaceArgs = null,     // signals that it is not used
                    AllowedDrop = false,    // not used
                    FireEvents = false,     // not used
                }
            });
        }

        void EventManager_OnReloadScript(uint localID, LibreMetaverse.UUID itemID, string script,
            int? startParam, ScriptStartFlags startFlags, string engine, int stateSource, ICompilationListener listener)
        {
            //try to find the prim associated with the localid
            SceneObjectPart part = _scene.SceneGraph.GetPrimByLocalId(localID);
            if (part == null)
            {
                _log.ErrorFormat("[Phlox]: Unable to reload script {0}. Prim {1} no longer exists",
                    itemID, localID);
                return;
            }

            ILandObject parcel = _scene.LandChannel.GetLandObject(part.GroupPosition.X, part.GroupPosition.Y);
            bool startDisabled = !ScriptsCanRun(parcel, part);

            _scriptLoader.PostLoadUnloadRequest(new LoadUnloadRequest
            {
                RequestType = LoadUnloadRequest.LUType.Reload,
                PostOnRez = (startFlags & ScriptStartFlags.PostOnRez) != 0,
                ChangedRegionStart = (startFlags & ScriptStartFlags.ChangedRegionStart) != 0,
                StartParam = startParam,
                StateSource = (Halcyon.Region.Framework.ScriptStateSource)stateSource,
                Listener = listener,
                StartLocalDisabled = startDisabled,
                StartGlobalDisabled = (startFlags & ScriptStartFlags.StartGloballyDisabled) != 0,
                CallbackParams = new LoadUnloadRequest.UnloadCallbackParams
                {
                    Prim = part,
                    ItemId = itemID,
                    ReplaceArgs = null,     // signals that it is not used
                    AllowedDrop = false,    // not used
                    FireEvents = false,     // not used
                }
            });
        }

        public void RemoveRegion(Scene scene)
        {
            if (_masterScheduler == null)
                return; // happens under Phlox if disabled
            _masterScheduler.Stop();
            if (_scriptTime != null)
                ScriptingMetrics.Unregister(_scriptTime);
        }

        public void RegionLoaded(Scene scene)
        {
            
        }


        bool IScriptModule.HasFailed
        {
            get { return _masterScheduler != null && _masterScheduler.IsTerminated; }
        }

        #region IScriptEngine Members

        public IScriptWorkItem QueueEventHandler(object parms)
        {
            throw new NotImplementedException();
        }

        public Halcyon.Region.Framework.Scenes.Scene World
        {
            get { return _scene; }
        }

        public IScriptModule ScriptModule
        {
            get { return this; }
        }

        /// <summary>What <c>llDetectedRezzer</c> answers for the detected object: the rezzer its group recorded, read now, while the event is posted (an object that dies on its first collision is still known). Null for no object, an avatar or no rezzer.</summary>
        private string RezzerOf(UUID detectedKey)
        {
            if (detectedKey == UUID.Zero)
                return null;
            SceneObjectGroup group = _scene.SceneContents.GetGroupByPrim(detectedKey);
            return group == null || group.RezzerId == UUID.Zero ? null : group.RezzerId.ToString();
        }

        Halcyon.Phlox.VM.DetectVariables DetectParamsToDetectVariables(Halcyon.Scripting.Shared.DetectParams parm)
        {
            return new Halcyon.Phlox.VM.DetectVariables
            {
                Grab = parm.OffsetPos,
                Key = parm.Key.ToString(),
                BotID = parm.BotID.ToString(),
                Group = parm.Group.ToString(),
                LinkNumber = parm.LinkNum,
                Name = parm.Name,
                Owner = parm.Owner.ToString(),
                Pos = parm.Position,
                Rot = parm.Rotation,
                Type = parm.Type,
                Vel = parm.Velocity,
                TouchBinormal = parm.TouchBinormal,
                TouchFace = parm.TouchFace,
                TouchNormal = parm.TouchNormal,
                TouchPos = parm.TouchPos,
                TouchST = parm.TouchST,
                TouchUV = parm.TouchUV,
                Rezzer = RezzerOf(parm.Key)
            };

        }

        Halcyon.Phlox.VM.DetectVariables[] DetectParamsArrayToDetectVariablesArray(Halcyon.Scripting.Shared.DetectParams[] parms)
        {
            if (parms == null)
            {
                return new Halcyon.Phlox.VM.DetectVariables[0];
            }

            Halcyon.Phlox.VM.DetectVariables[] retVars = new Halcyon.Phlox.VM.DetectVariables[parms.Length];
            for (int i = 0; i < parms.Length; i++)
            {
                retVars[i] = this.DetectParamsToDetectVariables(parms[i]);
            }

            return retVars;
        }

        public bool PostScriptEvent(LibreMetaverse.UUID itemID, Halcyon.Scripting.Shared.EventParams parms)
        {
            return PostScriptEvent(itemID, parms, false);
        }

        private bool PostScriptEvent(LibreMetaverse.UUID itemID, Halcyon.Scripting.Shared.EventParams parms, bool noDefer)
        {
            FunctionSig eventInfo = _eventList.GetEventByName(parms.EventName);
            Halcyon.Phlox.VM.DetectVariables[] detectVars = this.DetectParamsArrayToDetectVariablesArray(parms.DetectParams);

            Halcyon.Phlox.VM.PostedEvent evt = 
                new Halcyon.Phlox.VM.PostedEvent { 
                    EventType = (SupportedEventList.Events) eventInfo.TableIndex, 
                    Args = parms.Params,
                    DetectVars = detectVars
                };

            evt.Normalize();

            _exeScheduler.PostEvent(itemID, evt, noDefer);

            return true;
        }

        /// <summary>
        /// A reply to a request of a script (llHTTPRequest, the dataserver), addressed by the id of the prim that made it. While the prim is in the region it is posted as it always was (to the prim's scripts). When it is not
        /// (its object has crossed, and the reply came after the object left the scene) it is posted to the script's item, and is not kept for a script that may be loaded here later: it goes on to the region the object
        /// crossed to, or is dropped.
        /// </summary>
        public bool PostReplyEvent(uint localID, LibreMetaverse.UUID itemID, Halcyon.Scripting.Shared.EventParams parms)
        {
            if (World.SceneGraph.GetPrimByLocalId(localID) != null)
            {
                this.PostObjectEvent(localID, parms);
                return true;    // the prim is in this region: the reply is its scripts'
            }

            // The prim has left the scene (its object is crossing): the reply is for every script of the prim, as it is while the prim is here, so each script that is loaded, or that this region forwards for, gets it
            // (the requester too, whose record may be gone), and each is forwarded or dropped by what the region does for it.
            HashSet<LibreMetaverse.UUID> scripts = new HashSet<LibreMetaverse.UUID>(_exeScheduler.ScriptsOfPrim(localID));
            if (itemID != LibreMetaverse.UUID.Zero)
                scripts.Add(itemID);
            foreach (LibreMetaverse.UUID script in scripts)
                this.PostScriptEvent(script, parms, true);

            return false;
        }

        /// <summary>The events a posted event may be, by their index: what an event forwarded from another region is checked against.</summary>
        private static readonly Dictionary<int, FunctionSig> _eventsByIndex = new SupportedEventList().All.ToDictionary(sig => sig.TableIndex);

        /// <summary>The most detected-object records an event of another region may carry (a sensor reports sixteen).</summary>
        private const int MaxForwardedDetectVars = 32;

        /// <summary>
        /// An event that reached a script in the region its object left, sent here (<see cref="IScriptModule.PostForwardedScriptEvent"/>). The bytes are the other region's: they are read and checked as what they
        /// are (the event must be one of the supported events, with the arguments of its signature, of the types of its signature; no program or function value is allowed anywhere in it; it takes the script
        /// to no other state) and posted as the event of the script, which keeps it until the script is loaded if it is not yet. False when the bytes are not such an event: nothing is posted.
        /// </summary>
        public bool PostForwardedScriptEvent(LibreMetaverse.UUID itemID, byte[] serializedEvent)
        {
            Halcyon.Phlox.VM.PostedEvent evt = Halcyon.Phlox.Serialization.SerializedPostedEvent.FromBytes(serializedEvent);
            if (!IsForwardedEventValid(evt))
                return false;

            evt.Normalize();
            _exeScheduler.PostEvent(itemID, evt, noDefer: false, forwarded: true);
            return true;
        }

        internal static bool IsForwardedEventValid(Halcyon.Phlox.VM.PostedEvent evt)
        {
            if (evt == null || evt.TransitionToState != Halcyon.Phlox.VM.PostedEvent.NO_TRANSITION || evt.Args == null)
                return false;

            // A timer, a control and a game_control are not sent between regions as events (ExecutionScheduler.IsCarriedElsewhere): one that comes is refused, as the sender never sends it.
            if (ExecutionScheduler.IsCarriedElsewhere(evt.EventType))
                return false;

            if (!_eventsByIndex.TryGetValue((int)evt.EventType, out FunctionSig sig) || sig.ParamTypes.Length != evt.Args.Length)
                return false;

            // the mode snapshot belongs to a queued game_control event, which crosses in the script's state and never as a forwarded event (above): nothing forwarded carries one
            if (evt.GameControl != null)
                return false;

            if (evt.DetectVars != null && (evt.DetectVars.Length > MaxForwardedDetectVars || evt.DetectVars.Any(d => d == null)))
                return false;

            for (int i = 0; i < evt.Args.Length; i++)
            {
                if (!ForwardedArgumentValid(sig.ParamTypes[i], evt.Args[i]))
                    return false;
            }

            return true;
        }

        private static bool ForwardedArgumentValid(Halcyon.Phlox.Types.VarType type, object value)
        {
            switch (type)
            {
                case Halcyon.Phlox.Types.VarType.Integer: return value is int;
                case Halcyon.Phlox.Types.VarType.Float: return value is float;
                case Halcyon.Phlox.Types.VarType.Vector: return value is LibreMetaverse.Vector3;
                case Halcyon.Phlox.Types.VarType.Rotation: return value is LibreMetaverse.Quaternion;
                case Halcyon.Phlox.Types.VarType.Key:
                case Halcyon.Phlox.Types.VarType.String: return value is string;
                case Halcyon.Phlox.Types.VarType.List:
                    {
                        // a list of the values of a script (no list in a list, which a script cannot make, and no function value, which is a program's)
                        Halcyon.Phlox.Types.LSLList list = value as Halcyon.Phlox.Types.LSLList ?? (value is object[] raw ? new Halcyon.Phlox.Types.LSLList(raw) : null);
                        return list != null && list.Members.All(m => m is int || m is float || m is string || m is LibreMetaverse.Vector3 || m is LibreMetaverse.Quaternion || m is Halcyon.Phlox.Types.LSLKeyValue);
                    }
                default: return false;
            }
        }

        public bool PostObjectEvent(uint localID, Halcyon.Scripting.Shared.EventParams parms)
        {
            SceneObjectPart part = World.SceneGraph.GetPrimByLocalId(localID);
            if (part != null)
            {
                //grab the local ids of all the scripts and send the event to each script
                IList<TaskInventoryItem> scripts = part.Inventory.GetScripts();
                foreach (TaskInventoryItem script in scripts)
                {
                    this.PostScriptEvent(script.ItemID, parms);
                }
            }

            return false;
        }

        public Halcyon.Scripting.Shared.DetectParams GetDetectParams(LibreMetaverse.UUID item, int number)
        {
            throw new NotImplementedException();
        }

        public void SetMinEventDelay(LibreMetaverse.UUID itemID, double delay)
        {
            _exeScheduler.SetMinEventDelay(itemID, delay);
        }

        public int GetStartParameter(LibreMetaverse.UUID itemID)
        {
            throw new NotImplementedException();
        }

        public void SetScriptState(LibreMetaverse.UUID itemID, bool state)
        {
            EnableDisableFlag flag = state ? EnableDisableFlag.GeneralEnable : EnableDisableFlag.GeneralDisable;
            _exeScheduler.ChangeEnabledStatus(itemID, flag);
        }

        /// <summary>
        /// Should only be called by the LSL api as it directly accesses the scripts
        /// </summary>
        /// <param name="itemID"></param>
        /// <returns></returns>
        public bool GetScriptState(LibreMetaverse.UUID itemID)
        {
            Halcyon.Phlox.VM.Interpreter script = _exeScheduler.FindScript(itemID);
            if (script == null)
                return false;
            return script.ScriptState.Enabled;
        }

        public void SetState(LibreMetaverse.UUID itemID, string newState)
        {
            throw new NotImplementedException();
        }

        public void ApiResetScript(LibreMetaverse.UUID itemID)
        {
            _exeScheduler.ResetNow(itemID);
        }

        public void ResetScript(LibreMetaverse.UUID itemID)
        {
            _exeScheduler.ResetScript(itemID);
        }

        public Halcyon.Configuration.IConfig Config
        {
            get { return _scriptConfigSource; }
        }

        public Halcyon.Configuration.IConfigSource ConfigSource
        {
            get { return _configSource; }
        }

        public string ScriptEngineName
        {
            get { return "Phlox";  }
        }

        public IScriptApi GetApi(LibreMetaverse.UUID itemID, string name)
        {
            throw new NotImplementedException();
        }

        public void UpdateTouchData(uint localId, Halcyon.Scripting.Shared.DetectParams[] det)
        {
            SceneObjectPart part = World.SceneGraph.GetPrimByLocalId(localId);
            if (part != null)
            {
                //grab the local ids of all the scripts and send the event to each script
                IList<TaskInventoryItem> scripts = part.Inventory.GetScripts();
                foreach (TaskInventoryItem script in scripts)
                {
                    Halcyon.Phlox.VM.DetectVariables[] detectVars = this.DetectParamsArrayToDetectVariablesArray(det);
                    _exeScheduler.UpdateTouchData(script.ItemID, detectVars);
                }
            }
        }

        #endregion

        #region IScriptModule Members


        public string GetAssemblyName(LibreMetaverse.UUID itemID)
        {
            throw new NotImplementedException();
        }

        public string GetXMLState(LibreMetaverse.UUID itemID, StopScriptReason stopScriptReason)
        {
            if (!_masterScheduler.IsRunning)
            {
                _log.ErrorFormat("[Phlox]: Unable to retrieve state data for {0} master scheduler has died", itemID);
                return String.Empty;
            }

            StateDataRequest req = new StateDataRequest(itemID, true);
            req.DisableScriptReason = stopScriptReason;

            _exeScheduler.RequestStateData(req);
            bool success = req.WaitForData(STATE_REQUEST_TIMEOUT);

            if (req.SerializedStateData != null)
            {
                return Convert.ToBase64String(req.SerializedStateData);
            }
            else
            {
                _log.ErrorFormat("[Phlox]: Unable to retrieve state data for {0}, timeout: {1}", itemID,
                    !success);

                return String.Empty;
            }
        }

        public byte[] GetBinaryStateSnapshot(LibreMetaverse.UUID itemID, StopScriptReason stopScriptReason)
        {
            if (!_masterScheduler.IsRunning)
            {
                _log.ErrorFormat("[Phlox]: Unable to retrieve state data for {0} master scheduler has died", itemID);
                return null;
            }

            StateDataRequest req = new StateDataRequest(itemID, true);
            req.DisableScriptReason = stopScriptReason;

            _exeScheduler.RequestStateData(req);
            bool success = req.WaitForData(STATE_REQUEST_TIMEOUT);

            if (req.SerializedStateData != null)
            {
                return req.SerializedStateData;
            }
            else
            {
                _log.ErrorFormat("[Phlox]: Unable to retrieve state data for {0}, timeout: {1}", itemID,
                    !success);

                return null;
            }
        }

        public void ResumeAfterDerezStop(IEnumerable<UUID> itemIds)
        {
            foreach (UUID itemId in itemIds)
                _exeScheduler.ChangeEnabledStatus(itemId, EnableDisableFlag.DerezEnable);
        }

        /// <summary>How long a caller on an HTTP thread waits for the scheduler to say which scripts are running.</summary>
        private const int RUNNING_REQUEST_TIMEOUT = 2000;

        /// <summary>
        /// How long a Shift-copy of a scripted object waits for the scheduler to say which of the original's scripts are stopped. The caller is the viewer's packet thread, which
        /// blocks for the wait, so it is shorter than the HTTP caller's: a scheduler too busy to answer in this time leaves the copy's scripts running, as a copy always did.
        /// </summary>
        private const int ENABLED_REQUEST_TIMEOUT = 500;

        public IDictionary<UUID, bool> GetScriptsRunning(IEnumerable<UUID> itemIds)
        {
            return GetScriptStates(itemIds, RUNNING_REQUEST_TIMEOUT, (generallyEnabled, localDisable) => generallyEnabled && localDisable == Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag.None);
        }

        public IDictionary<UUID, bool> GetScriptsEnabled(IEnumerable<UUID> itemIds)
        {
            return GetScriptStates(itemIds, ENABLED_REQUEST_TIMEOUT, (generallyEnabled, localDisable) => generallyEnabled);
        }

        private IDictionary<UUID, bool> GetScriptStates(IEnumerable<UUID> itemIds, int timeoutMs, Func<bool, Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag, bool> answer)
        {
            Dictionary<UUID, bool> running = new Dictionary<UUID, bool>();
            List<UUID> ids = itemIds.Distinct().ToList();
            if (ids.Count == 0)
                return running;

            if (!_masterScheduler.IsRunning)
                return null;

            using (ManualResetEventSlim answered = new ManualResetEventSlim(false))
            {
                ScriptInfoRequest req = new ScriptInfoRequest(ScriptInfoRequest.Type.ScriptEnabledDetailsRequest, ids,
                    delegate(ScriptInfoRequest r) { answered.Set(); });
                _exeScheduler.PostScriptInfoRequest(req);

                if (!answered.Wait(timeoutMs))
                    return null;

                // Written before the callback fired; read after the wait returned.
                foreach (Tuple<UUID, bool, Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag> state in req.DetailedEnabledInfo)
                    running[state.Item1] = answer(state.Item2, state.Item3);
            }
            return running;
        }

        public ScriptRuntimeInformation GetScriptInformation(UUID itemId)
        {
            if (!_masterScheduler.IsRunning)
            {
                _log.ErrorFormat("[Phlox]: Unable to retrieve state data for {0} master scheduler has died", itemId);
                return null;
            }

            StateDataRequest req = new StateDataRequest(itemId, false);
            req.DisableScriptReason = StopScriptReason.None;

            _exeScheduler.RequestStateData(req);
            bool success = req.WaitForData(STATE_REQUEST_TIMEOUT);

            if (!success) return null;

            Halcyon.Phlox.Serialization.SerializedRuntimeState state = (Halcyon.Phlox.Serialization.SerializedRuntimeState)req.RawStateData;

            ScriptRuntimeInformation info = new ScriptRuntimeInformation
            {
                CurrentEvent = state.RunningEvent == null ? "none" : state.RunningEvent.EventType.ToString(),
                CurrentState = state.RunState.ToString() + " | GlobalEnable: " + state.Enabled + " | " + req.CurrentLocalEnableState.ToString(),
                MemoryUsed = state.MemInfo.MemoryUsed,
                TotalRuntime = state.TotalRuntime,
                NextWakeup = state.NextWakeup,
                StackFrameFunctionName = state.TopFrame == null ? "none" : state.TopFrame.FunctionInfo.Name,
                TimerInterval = state.TimerInterval,
                TimerLastScheduledOn = state.TimerLastScheduledOn
            };

            return info;
        }

        public bool PostScriptEvent(LibreMetaverse.UUID itemID, string name, object[] args)
        {
            return this.PostScriptEvent(itemID, new Halcyon.Scripting.Shared.EventParams(name, args, null));
        }

        /// <summary>The <c>game_control</c> event of a post (ADR scripting/0009 points 4 and 11): the avatar, the button levels and the six axes, with the mode's snapshot riding along for the three mode functions.</summary>
        internal static Halcyon.Phlox.VM.PostedEvent GameControlEvent(Halcyon.Region.Framework.Interfaces.GameControlPost post)
        {
            return new Halcyon.Phlox.VM.PostedEvent
            {
                EventType = Halcyon.Phlox.Types.SupportedEventList.Events.GAME_CONTROL,
                Args = new object[] { post.Avatar.ToString(), post.ButtonLevels, new Halcyon.Phlox.Types.LSLList(post.Axes.Select(a => (object)a).ToArray()) },
                DetectVars = new Halcyon.Phlox.VM.DetectVariables[0],
                GameControl = new Halcyon.Phlox.VM.GameControlSnapshot { Mode = post.Mode, ModeButtons = post.ModeButtons, ModeAxes = post.ModeAxes ?? new short[0] },
            };
        }

        /// <summary>Posts a <c>game_control</c> event to one script. It is not kept for a script that is not loaded.</summary>
        public bool PostGameControl(LibreMetaverse.UUID itemID, Halcyon.Region.Framework.Interfaces.GameControlPost post)
        {
            if (post == null)
                return false;
            _exeScheduler.PostEvent(itemID, GameControlEvent(post), noDefer: true);
            return true;
        }

        public bool PostObjectEvent(uint localId, string name, object[] args)
        {
            return this.PostObjectEvent(localId, new Halcyon.Scripting.Shared.EventParams(name, args, null));
        }

        /// <summary>The detected record of a damage event: what <c>llDetected*</c> answers about its source, and the damage numbers <c>llDetectedDamage</c> reads when the event has no batch (an event carried to another region).</summary>
        internal static Halcyon.Phlox.VM.DetectVariables DamageDetectVariables(Halcyon.Region.Framework.Interfaces.DamageDetail detail)
        {
            return new Halcyon.Phlox.VM.DetectVariables
            {
                Key = detail.Key.ToString(),
                BotID = LibreMetaverse.UUID.Zero.ToString(),
                Group = detail.Group.ToString(),
                LinkNumber = detail.LinkNumber,
                Name = detail.Name ?? string.Empty,
                Owner = detail.Owner.ToString(),
                Pos = detail.Position,
                Rot = detail.Rotation,
                Type = detail.DetectedType,
                Vel = detail.Velocity,
                Rezzer = detail.Rezzer == LibreMetaverse.UUID.Zero ? null : detail.Rezzer.ToString(),
                DamageAmount = detail.Amount,
                DamageType = detail.DamageType,
                DamageOriginal = detail.Original,
            };
        }

        /// <summary>
        /// Posts an <c>on_damage</c> or <c>final_damage</c> event to every script of a prim (ADR scripting/0010 point 7) and answers how many scripts it went to: the region waits for that many reports (<see cref="DamagePost.Ended"/>)
        /// before it settles the batch. Each script's event has its own record of the damage and, for <c>on_damage</c>, the batch; it is never kept for a script that is not loaded.
        /// </summary>
        public int PostDamageEvent(uint localId, Halcyon.Region.Framework.Interfaces.DamagePost post)
        {
            SceneObjectPart part = World.SceneGraph.GetPrimByLocalId(localId);
            if (part == null || post == null || post.Details == null)
                return 0;

            if (!_eventList.HasEventByName(post.EventName))
                return 0;

            FunctionSig eventInfo = _eventList.GetEventByName(post.EventName);

            int posted = 0;
            foreach (TaskInventoryItem script in part.Inventory.GetScripts())
            {
                Halcyon.Phlox.VM.PostedEvent evt = new Halcyon.Phlox.VM.PostedEvent
                {
                    EventType = (SupportedEventList.Events)eventInfo.TableIndex,
                    Args = new object[] { post.Details.Length },
                    DetectVars = post.Details.Select(DamageDetectVariables).ToArray(),
                    Context = post.Batch,
                    Ended = post.Ended,
                };
                _exeScheduler.PostEvent(script.ItemID, evt, noDefer: true);
                posted++;
            }

            return posted;
        }

        #endregion

        /// <summary>
        /// Can only be called from inside the script run thread as it directly accesses script data
        /// </summary>
        /// <param name="itemID"></param>
        /// <returns></returns>
        public float GetTotalRuntime(UUID itemID)
        {
            Halcyon.Phlox.VM.Interpreter script = _exeScheduler.FindScript(itemID);
            if (script != null)
            {
                return script.ScriptState.TotalRuntime;
            }

            return 0.0f;
        }
        public int GetFreeMemory(UUID itemID)
        {
            Halcyon.Phlox.VM.Interpreter script = _exeScheduler.FindScript(itemID);
            if (script != null)
            {
                return script.ScriptState.MemInfo.MemoryFree;
            }

            return 0;
        }
        public int GetUsedMemory(UUID itemID)
        {
            Halcyon.Phlox.VM.Interpreter script = _exeScheduler.FindScript(itemID);
            if (script != null)
            {
                return script.ScriptState.MemInfo.MemoryUsed;
            }

            return 0;
        }
        public int GetMaxMemory()
        {
            // Same for all scripts.
            return Halcyon.Phlox.VM.MemoryInfo.MAX_MEMORY;
        }

        public float GetAverageScriptTime(UUID itemID)
        {
            Halcyon.Phlox.VM.Interpreter script = _exeScheduler.FindScript(itemID);
            if (script != null)
            {
                return script.GetAverageScriptTime();
            }

            return 0.0f;
        }    

        /// <summary>
        /// Can only be called from inside the script run thread as it directly accesses script data
        /// Returns the amount of free space in the event queue (0 - 1.0)
        /// </summary>
        /// <param name="itemID"></param>
        /// <returns></returns>
        public float GetEventQueueFreeSpacePercentage(UUID itemID)
        {
            Halcyon.Phlox.VM.Interpreter script = _exeScheduler.FindScript(itemID);
            if (script == null)
                return 1.0f;

            if (script.ScriptState.EventQueue.Count >= Halcyon.Phlox.VM.RuntimeState.MAX_EVENT_QUEUE_SIZE)
                return 0.0f; // No space
            else
                return 1.0f - (float)script.ScriptState.EventQueue.Count / Halcyon.Phlox.VM.RuntimeState.MAX_EVENT_QUEUE_SIZE;
        }

        /// <summary>
        /// Sets a timer. Can only be called from inside the script run thread as it directly accesses script data
        /// </summary>
        /// <param name="itemID"></param>
        /// <returns></returns>
        public void SetTimerEvent(uint localID, UUID itemID, float sec)
        {
            _exeScheduler.SetTimer(itemID, sec);
        }

        public void SysReturn(UUID itemId, object retValue, int delay)
        {
            _exeScheduler.PostSyscallReturn(itemId, retValue, delay);
        }

        public void ChangeScriptEnabledLandStatus(SceneObjectGroup group, bool enabled)
        {
            group.ForEachPart(delegate(SceneObjectPart part)
            {
                foreach (TaskInventoryItem item in part.Inventory.GetScripts())
                {
                    if (enabled)
                    {
                        _exeScheduler.ChangeEnabledStatus(item.ItemID, EnableDisableFlag.ParcelEnable);
                    }
                    else
                    {   
                        _exeScheduler.ChangeEnabledStatus(item.ItemID, EnableDisableFlag.ParcelDisable);
                    }
                }
            });
        }

        /// <summary>
        /// Continues scripted controls of a seated avatar after crossing
        /// </summary>
        /// <param name="satOnPart"></param>
        /// <param name="client"></param>
        public void OnCrossedAvatarReady(SceneObjectPart satPart, UUID agentId)
        {
            if (satPart == null) return;

            SceneObjectGroup satOnGroup = satPart.ParentGroup;

            List<TaskInventoryItem> allScripts = new List<TaskInventoryItem>();
            if (satOnGroup != null)
            {
                satOnGroup.ForEachPart(delegate(SceneObjectPart part)
                {
                    allScripts.AddRange(part.Inventory.GetScripts());
                });
            }

            foreach (TaskInventoryItem item in allScripts)
            {
                _exeScheduler.QueueCrossedAvatarReady(item.ItemID, agentId);
            }
        }

        public void DisableScriptTraces()
        {
            _exeScheduler.QueueCommand(new PendingCommand { CommandType = PendingCommand.PCType.StopAllTraces });
        }

        /// <summary>
        /// Returns serialized compiled script instances given a set of script asset ids
        /// </summary>
        /// <param name="assetIds"></param>
        /// <returns></returns>
        public Dictionary<UUID, byte[]> GetBytecodeForAssets(IEnumerable<UUID> assetIds)
        {
            if (!_masterScheduler.IsRunning)
            {
                _log.Error("[Phlox]: Unable to retrieve bytecode data for scripts, master scheduler has died");
                return new Dictionary<UUID,byte[]>();
            }


            const int DATA_WAIT_TIMEOUT = 3000;

            RetrieveBytecodeRequest rbRequest = new RetrieveBytecodeRequest { ScriptIds = assetIds };
            _scriptLoader.PostRetrieveByteCodeRequest(rbRequest);

            rbRequest.WaitForData(DATA_WAIT_TIMEOUT);

            return rbRequest.Bytecodes;
        }
    }
}
