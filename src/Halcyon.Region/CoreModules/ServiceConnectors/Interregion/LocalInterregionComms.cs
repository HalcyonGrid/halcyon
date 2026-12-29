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
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.Framework;
using log4net;
using Halcyon.Configuration;
using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.Region.CoreModules.ServiceConnectors.Interregion
{
    public class LocalInterregionComms : IRegionModule, IInterregionCommsOut, IInterregionCommsIn
    {
        private bool m_enabled = false;

        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);
        private List<Scene> m_sceneList = new List<Scene>();

        #region Events
#pragma warning disable CS0067 // Part of IInterregionComms; the local connector delivers updates directly and never raises it.
        public event ChildAgentUpdateReceived OnChildAgentUpdate;
#pragma warning restore CS0067

        #endregion /* Events */

        #region IRegionModule

        public void Initialize(Scene scene, IConfigSource config)
        {
            if (m_sceneList.Count == 0)
            {
                IConfig startupConfig = config.Configs["Communications"];

                if ((startupConfig != null) && (startupConfig.GetString("InterregionComms", "RESTComms") == "LocalComms"))
                {
                    m_log.Debug("[LOCAL COMMS]: Enabling InterregionComms LocalComms module");
                    m_enabled = true;
                }
            }

            if (!m_enabled)
                return;

            Init(scene);
        }

        public void PostInitialize()
        {
        }

        public void Close()
        {
        }

        public string Name
        {
            get { return "LocalInterregionCommsModule"; }
        }

        public bool IsSharedModule
        {
            get { return true; }
        }
        /// <summary>
        /// Can be called from other modules.
        /// </summary>
        /// <param name="scene"></param>
        public void Init(Scene scene)
        {
            if (!m_sceneList.Contains(scene))
            {
                lock (m_sceneList)
                {
                    m_sceneList.Add(scene);
                    if (m_enabled)
                        scene.RegisterModuleInterface<IInterregionCommsOut>(this);
                    scene.RegisterModuleInterface<IInterregionCommsIn>(this);
                }

            }
        }

        #endregion /* IRegionModule */

        #region IInterregionComms

        /**
         * Agent-related communications 
         */

        public bool SendCreateChildAgent(ulong regionHandle, AgentCircuitData aCircuit, bool authorize, out string reason)
        {
            foreach (Scene s in m_sceneList)
            {
                if (s.RegionInfo.RegionHandle == regionHandle)
                {
                    // If this is intended as a root agent entry into the region, check whether it's authorized (e.g. not banned).
                    if (authorize && !s.AuthorizeUserInRegion(aCircuit.AgentID, aCircuit.FirstName, aCircuit.LastName, aCircuit.ClientVersion, out reason))
                        return false;

                    //                    m_log.DebugFormat("[LOCAL COMMS]: Found region {0} to send SendCreateChildAgent", regionHandle);
                    return s.NewUserConnection(aCircuit, out reason);
                }
            }

            //            m_log.DebugFormat("[LOCAL COMMS]: Did not find region {0} for SendCreateChildAgent", regionHandle);
            reason = "Did not find region.";
            return false;
        }

        public bool SendChildAgentUpdate(ulong regionHandle, AgentData cAgentData)
        {
            foreach (Scene s in m_sceneList)
            {
                if (s.RegionInfo.RegionHandle == regionHandle)
                {
                    //m_log.DebugFormat(
                    //    "[LOCAL COMMS]: Found region {0} {1} to send ChildAgentUpdate", 
                    //    s.RegionInfo.RegionName, regionHandle);
                    
                    s.IncomingChildAgentDataUpdate(cAgentData);
                    return true;
                }
            }
            
//            m_log.DebugFormat("[LOCAL COMMS]: Did not find region {0} for ChildAgentUpdate", regionHandle);
            return false;
        }

        public bool SendChildAgentUpdate(ulong regionHandle, AgentPosition cAgentData)
        {
            foreach (Scene s in m_sceneList)
            {
                if (s.RegionInfo.RegionHandle == regionHandle)
                {
                    //m_log.Debug("[LOCAL COMMS]: Found region to send ChildAgentUpdate");
                    s.IncomingChildAgentDataUpdate(cAgentData);
                    return true;
                }
            }
            //m_log.Debug("[LOCAL COMMS]: region not found for ChildAgentUpdate");
            return false;
        }

        public bool SendReleaseAgent(ulong regionHandle, UUID id, string uri)
        {
            //uint x, y;
            //Utils.LongToUInts(regionHandle, out x, out y);
            //x = x / Constants.RegionSize;
            //y = y / Constants.RegionSize;
            //m_log.Debug("\n >>> Local SendReleaseAgent " + x + "-" + y);
            foreach (Scene s in m_sceneList)
            {
                if (s.RegionInfo.RegionHandle == regionHandle)
                {
                    //m_log.Debug("[LOCAL COMMS]: Found region to SendReleaseAgent");
                    return s.IncomingReleaseAgent(id);
                }
            }
            //m_log.Debug("[LOCAL COMMS]: region not found in SendReleaseAgent");
            return false;
        }

        public bool SendCloseAgent(ulong regionHandle, UUID id)
        {
            //uint x, y;
            //Utils.LongToUInts(regionHandle, out x, out y);
            //x = x / Constants.RegionSize;
            //y = y / Constants.RegionSize;
            //m_log.Debug("\n >>> Local SendCloseAgent " + x + "-" + y);
            foreach (Scene s in m_sceneList)
            {
                if (s.RegionInfo.RegionHandle == regionHandle)
                {
                    // Another region of this process closing its child agent here: the same rule as the close over the wire, a child agent only (a root, a held rider included, is refused and kept).
                    return s.IncomingCloseAgentFromRemote(id) == Scene.RemoteCloseResult.Closed;
                }
            }
            //m_log.Debug("[LOCAL COMMS]: region not found in SendCloseAgent");
            return false;
        }

        /// <summary>A close that came over the wire for a region of this process (child agents only: <see cref="Scene.IncomingCloseAgentFromRemote"/>).</summary>
        public Scene.RemoteCloseResult CloseAgentFromRemote(ulong regionHandle, UUID id)
        {
            foreach (Scene s in m_sceneList)
            {
                if (s.RegionInfo.RegionHandle == regionHandle)
                    return s.IncomingCloseAgentFromRemote(id);
            }
            return Scene.RemoteCloseResult.NotHere;
        }

        /**
         * Object-related communications
         */

        public bool SendCreateObject(ulong regionHandle, SceneObjectGroup sog, List<UUID> avatars, bool isLocalCall, Vector3 posInOtherRegion,
            bool isAttachment, HeldRiderCarriage heldRiders = null)
        {
            foreach (Scene s in m_sceneList)
            {
                if (s.RegionInfo.RegionHandle == regionHandle)
                {
                    //m_log.Debug("[LOCAL COMMS]: Found region to SendCreateObject");
                    if (isLocalCall)
                    {
                        if (!isAttachment)
                        {
                            sog.OriginalEnteringScenePosition = sog.AbsolutePosition;   // where it stood in the region left, for what arrives to be measured from
                            sog.OffsetForNewRegion(posInOtherRegion);
                        }

                        // We need to make a local copy of the object
                        ISceneObject sogClone = sog.CloneForNewScene();
                        sogClone.SetState(sog.GetStateSnapshot(true), s.RegionInfo.RegionID);
                        if (!s.IncomingCreateObject(sogClone, avatars, heldRiders))
                            return false;

                        // The region is of this process and takes what reaches the scripts in the region left as its own scene would answer the route, so this is a crossing that forwards. The
                        // crossing's identifier is the one thing a window and a sender share: nothing else here is shared by a nonce of a post.
                        if (!isAttachment && sogClone is SceneObjectGroup entered)
                        {
                            long crossingId = LocalCrossingId();
                            sog.ScriptCrossing = s.OpenScriptForwardWindows(entered.UUID, crossingId, RESTInterregionComms.ScriptItemIds(entered))
                                ? new ScriptCrossing(s.RegionInfo, entered.UUID, crossingId)
                                : ScriptCrossing.NotForwarded;
                        }

                        return true;
                    }
                    else
                    {
                        // Use the object as it came through the wire
                        return s.IncomingCreateObject(sog, avatars, heldRiders);
                    }
                }
            }
            return false;
        }

        public bool SendDeleteObject(ulong regionHandle, UUID objectID, long nonceID)
        {
            foreach (Scene s in m_sceneList)
            {
                if (s.RegionInfo.RegionHandle == regionHandle)
                {
                    SceneObjectPart part = s.GetSceneObjectPart(objectID);
                    SceneObjectGroup sog = (part == null) ? null : part.ParentGroup;
                    if (sog != null)
                    {
                        m_log.InfoFormat("[LOCAL COMMS]: Crossing abort - deleting object {0} named '{1}'.", sog.UUID, sog.Name);
                        s.UndoHeldRidersOf(sog);   // the held riders that came with it are the sender's again, or gone, before the object is
                        s.DeleteSceneObject(sog, false, true, false);
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>The scene of this process with this region handle, or null.</summary>
        public Scene GetScene(ulong regionHandle)
        {
            foreach (Scene s in m_sceneList)
            {
                if (s.RegionInfo.RegionHandle == regionHandle)
                    return s;
            }
            return null;
        }

        /// <summary>Whether the region of this handle has an object (a part of one) with this id.</summary>
        public bool HasObject(ulong regionHandle, UUID objectId)
        {
            foreach (Scene s in m_sceneList)
            {
                if (s.RegionInfo.RegionHandle == regionHandle)
                    return s.GetSceneObjectPart(objectId) != null;
            }
            return false;
        }

        public bool SendUpdateEstateInfo(UUID regionID)
        {
            foreach (Scene s in m_sceneList)
            {
                if (s.RegionInfo.RegionID == regionID)
                {
                    // m_log.DebugFormat("[LOCAL COMMS]: Found region {0} to send SendUpdateEstateInfo", regionHandle);
                    EstateSettings es = s.StorageManager.EstateDataStore.LoadEstateSettings(s.RegionInfo.RegionID);
                    if (es == null)
                        return false;

                    // Don't replace the existing estate settings unless we were able to successfully fully load them.
                    s.RegionInfo.EstateSettings = es;
                    s.AccessDataChanged();   // the estate's lists and flags are part of what the neighbours hold a copy of
                    return true;
                }
            }
            return false;
        }

        #endregion /* IInterregionComms */

        #region Misc

        public bool IsLocalRegion(ulong regionhandle)
        {
            foreach (Scene s in m_sceneList)
                if (s.RegionInfo.RegionHandle == regionhandle)
                    return true;
            return false;
        }

        public SimpleRegionInfo GetRegion(ulong regionhandle)
        {
            foreach (Scene s in m_sceneList)
                if (s.RegionInfo.RegionHandle == regionhandle)
                    return s.RegionInfo;

            return null;
        }

        #endregion

        private static long LocalCrossingId()
        {
            long id;
            do
                id = BitConverter.ToInt64(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8), 0);
            while (id == 0);
            return id;
        }

        /// <summary>Script events forwarded to a region of this process: the scene's own answer, as the HTTP route would give it. A region that is not of this process answers 0.</summary>
        public System.Threading.Tasks.Task<(int Status, string Word)> SendForwardedScriptEvents(SimpleRegionInfo regionInfo, UUID objectId, Halcyon.Framework.Communications.Messages.ScriptEventsForwardMessage message)
        {
            Scene scene = GetScene(regionInfo.RegionHandle);
            if (scene == null)
                return System.Threading.Tasks.Task.FromResult((0, (string)null));

            ScriptForwardOutcome outcome = scene.IncomingForwardedScriptEvents(objectId, message);
            return System.Threading.Tasks.Task.FromResult((ScriptForwardOutcomes.StatusOf(outcome), ScriptForwardOutcomes.WordOf(outcome)));
        }

        /// <summary>A forwarded control for a region of this process (ADR 0045 point 3): the scene's own answer, as the HTTP route would give it. A region that is not of this process answers 0.</summary>
        public System.Threading.Tasks.Task<(int Status, string Word)> SendForwardedControls(SimpleRegionInfo regionInfo, UUID agentId, Halcyon.Framework.Communications.Messages.ControlsForwardMessage message)
        {
            Scene scene = GetScene(regionInfo.RegionHandle);
            if (scene == null)
                return System.Threading.Tasks.Task.FromResult((0, (string)null));

            ControlsOutcome outcome = scene.IncomingForwardedControls(agentId, message);
            return System.Threading.Tasks.Task.FromResult((ControlsOutcomes.StatusOf(outcome), ControlsOutcomes.WordOf(outcome)));
        }

        /// <summary>A cancel or a query for a region of this process: the scene's own answer, as the HTTP route would give it. A region that is not of this process answers 0.</summary>
        public System.Threading.Tasks.Task<(int Status, string Word)> SendCrossingMessage(CrossingMessageKind kind, SimpleRegionInfo regionInfo, UUID agentId, ulong senderHandle, ulong chain, uint epoch)
        {
            Scene scene = GetScene(regionInfo.RegionHandle);
            if (scene == null)
                return System.Threading.Tasks.Task.FromResult((0, (string)null));

            CrossingAnswer answer = kind == CrossingMessageKind.Cancel
                ? scene.IncomingCrossingCancel(agentId, senderHandle, chain, epoch)
                : scene.IncomingCrossingQuery(agentId, senderHandle, chain, epoch);
            return System.Threading.Tasks.Task.FromResult((CrossingAuthorityNames.StatusOf(answer), CrossingAuthorityNames.WordOf(answer)));
        }

        /// <summary>The rider query for a region of this process: the scene's own answer, as the HTTP route would give it. A region that is not of this process answers 0.</summary>
        public System.Threading.Tasks.Task<(int Status, string Body)> SendRiderQuery(SimpleRegionInfo regionInfo, UUID agentId, UUID sessionId, int hops)
        {
            Scene scene = GetScene(regionInfo.RegionHandle);
            if (scene == null)
                return System.Threading.Tasks.Task.FromResult((0, (string)null));

            return System.Threading.Tasks.Task.FromResult((200, scene.IncomingRiderQuery(agentId, sessionId, hops).ToBody()));
        }

        /// <summary>An avatar on foot held and sent to a region of this process (ADR 0048 point 12): the scene's own answer, as the HTTP route would give it. A region that is not of this process answers 404.</summary>
        public System.Threading.Tasks.Task<HeldAvatarReply> SendHeldAvatar(SimpleRegionInfo regionInfo, HeldRiderEntry entry)
        {
            Scene scene = GetScene(regionInfo.RegionHandle);
            if (scene == null)
                return System.Threading.Tasks.Task.FromResult(new HeldAvatarReply { Status = 404 });

            bool taken = scene.IncomingHeldAvatar(entry, out string capsPath);
            return System.Threading.Tasks.Task.FromResult(new HeldAvatarReply { Status = 200, Taken = taken, CapsPath = capsPath });
        }

        public ChildAgentUpdate2Response SendChildAgentUpdate2(SimpleRegionInfo regionInfo, AgentData data)
        {
            foreach (Scene s in m_sceneList)
            {
                if (s.RegionInfo.RegionHandle == regionInfo.RegionHandle)
                {
                    return s.IncomingChildAgentDataUpdate2(data);
                }
            }

            return ChildAgentUpdate2Response.Error;
        }


        public System.Threading.Tasks.Task<Tuple<bool, string>> SendCreateRemoteChildAgentAsync(SimpleRegionInfo regionInfo, AgentCircuitData aCircuit)
        {
            throw new NotImplementedException();
        }

        internal bool SendWaitScenePresence(ulong regionHandle, UUID agentId, int maxSpWait)
        {
            foreach (Scene s in m_sceneList)
            {
                if (s.RegionInfo.RegionHandle == regionHandle)
                {
                    if (s.IncomingWaitScenePresence(agentId, maxSpWait))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public System.Threading.Tasks.Task<bool> SendCloseAgentAsync(SimpleRegionInfo regionInfo, UUID id)
        {
            throw new NotImplementedException();
        }
    }
}
