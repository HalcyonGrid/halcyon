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
using System.Threading.Tasks;
using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Framework.Communications.Messages;

namespace Halcyon.Region.Framework.Interfaces
{
    public enum ChildAgentUpdate2Response
    {
        MethodNotAvailalble,
        Error,
        Ok,
        AccessDenied
    }

    public delegate bool ChildAgentUpdateReceived(AgentData data);

    public interface IInterregionCommsOut
    {
        #region Agents

        bool SendCreateChildAgent(ulong regionHandle, AgentCircuitData aCircuit, bool authorize, out string reason);

        /// <summary>
        /// Full child agent update.
        /// </summary>
        /// <param name="regionHandle"></param>
        /// <param name="data"></param>
        /// <returns></returns>
        bool SendChildAgentUpdate(ulong regionHandle, AgentData data);

        /// <summary>
        /// Full child agent update with serialized attachments for a crossing or TP
        /// </summary>
        /// <param name="regionHandle"></param>
        /// <param name="data"></param>
        /// <returns></returns>
        ChildAgentUpdate2Response SendChildAgentUpdate2(SimpleRegionInfo regionInfo, AgentData data);


        /// <summary>
        /// The viewer's controls, forwarded to the region an avatar has just crossed into (ADR 0045 point 3, handoff brief 63c-2). Returns the HTTP status of the answer and the one word of its body, or 0 for none.
        /// A region of the previous minor has no such endpoint: it answers 400 (it reads the body as an agent update), a 404 is a proxy: neither is "epoch unknown".
        /// </summary>
        System.Threading.Tasks.Task<(int Status, string Word)> SendForwardedControls(SimpleRegionInfo regionInfo, UUID agentId, Halcyon.Framework.Communications.Messages.ControlsForwardMessage message);

        /// <summary>
        /// The events that reached a script after its object crossed, forwarded to the region the object entered (handoff brief 109 Part 2). Returns the HTTP status and the one word of the answer, or 0 for none.
        /// Only sent to a region that acknowledged the crossing (<see cref="Halcyon.Framework.Communications.Messages.ScriptForwarding.AcknowledgementHeader"/>); a region of the previous minor has no such route.
        /// </summary>
        System.Threading.Tasks.Task<(int Status, string Word)> SendForwardedScriptEvents(SimpleRegionInfo regionInfo, UUID objectId, Halcyon.Framework.Communications.Messages.ScriptEventsForwardMessage message);

        /// <summary>
        /// A cancel or a query of a crossing to the region an avatar crossed into (ADR 0045 points 6 and 7, handoff brief 63c-3): the crossing of <paramref name="epoch"/> of <paramref name="chain"/>, which this region
        /// (<paramref name="senderHandle"/>) sent. Only for a region that took the crossing's epoch. Returns the HTTP status and the one word of the answer, or 0 for none.
        /// </summary>
        System.Threading.Tasks.Task<(int Status, string Word)> SendCrossingMessage(CrossingMessageKind kind, SimpleRegionInfo regionInfo, UUID agentId, ulong senderHandle, ulong chain, uint epoch);

        /// <summary>
        /// The rider query (ADR 0048 point 4): asks the region <paramref name="regionInfo"/> where the rider of this session is, or whether it holds it. <paramref name="hops"/> counts the regions the question has passed through.
        /// Returns the HTTP status and the body of the answer (<see cref="Halcyon.Region.Framework.Scenes.RiderAnswer.Read"/> reads it), or 0 for none. Only for a region that took a held rider entry.
        /// </summary>
        System.Threading.Tasks.Task<(int Status, string Body)> SendRiderQuery(SimpleRegionInfo regionInfo, UUID agentId, UUID sessionId, int hops);

        /// <summary>
        /// An avatar on foot whose viewer is late, held, crosses on alone (ADR 0048 point 12): its entry is sent to the region it has reached the border of, which makes it a held avatar there or says no. Never throws; a
        /// region of the previous minor, or one that cannot be reached, is a reply that is not <see cref="Halcyon.Framework.Communications.Messages.HeldAvatarReply.Taken"/>.
        /// </summary>
        System.Threading.Tasks.Task<Halcyon.Framework.Communications.Messages.HeldAvatarReply> SendHeldAvatar(SimpleRegionInfo regionInfo, Halcyon.Framework.Communications.Messages.HeldRiderEntry entry);

        /// <summary>
        /// Short child agent update, mostly for position.
        /// </summary>
        /// <param name="regionHandle"></param>
        /// <param name="data"></param>
        /// <returns></returns>
        bool SendChildAgentUpdate(ulong regionHandle, AgentPosition data);

        /// <summary>
        /// Message from receiving region to departing region, telling it got contacted by the client.
        /// When sent over REST, it invokes the opaque uri.
        /// </summary>
        /// <param name="regionHandle"></param>
        /// <param name="id"></param>
        /// <param name="uri"></param>
        /// <returns></returns>
        bool SendReleaseAgent(ulong regionHandle, UUID id, string uri);

        /// <summary>
        /// Close agent.
        /// </summary>
        /// <param name="regionHandle"></param>
        /// <param name="id"></param>
        /// <returns></returns>
        bool SendCloseAgent(ulong regionHandle, UUID id);

        /// <summary>
        /// Close agent.
        /// </summary>
        /// <param name="regionHandle"></param>
        /// <param name="id"></param>
        /// <returns></returns>
        Task<bool> SendCloseAgentAsync(SimpleRegionInfo regionInfo, UUID id);

        /// <summary>
        /// Creates a remote presence on the destination region
        /// </summary>
        /// <param name="regionInfo"></param>
        /// <param name="aCircuit"></param>
        /// <returns></returns>
        Task<Tuple<bool, string>> SendCreateRemoteChildAgentAsync(SimpleRegionInfo regionInfo, AgentCircuitData aCircuit);

        #endregion Agents

        #region Objects

        /// <summary>
        /// Create an object in the destination region. This message is used primarily for prim crossing.
        /// </summary>
        /// <param name="regionHandle"></param>
        /// <param name="sog"></param>
        /// <param name="isLocalCall"></param>
        /// <param name="heldRiders">Optional (ADR 0048 point 3): the vehicle's held riders, sent with the object; the ones the region entered took are in <see cref="HeldRiderCarriage.Taken"/> on return.</param>
        /// <returns></returns>
        bool SendCreateObject(ulong regionHandle, SceneObjectGroup sog, List<UUID> avatars, bool isLocalCall, Vector3 posInOtherRegion, bool isAttachment, HeldRiderCarriage heldRiders = null);

        #endregion Objects

        #region Regions

        bool SendUpdateEstateInfo(UUID regionID);

        #endregion Regions
    }

    // This may not be needed, but having it here for now.
    public interface IInterregionCommsIn
    {
        event ChildAgentUpdateReceived OnChildAgentUpdate;
    }

}
