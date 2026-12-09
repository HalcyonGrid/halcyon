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

using log4net;
using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

namespace Halcyon.Region.Framework.AvatarTransit.SendStates
{
    /// <summary>How the wait after the viewer was told to cross ended, when the avatar was not taken back: the crossing is done, or the region entered could not be made to say (<see cref="SendAvatarState.AwaitRelease"/>).</summary>
    internal enum HandoffEnd
    {
        /// <summary>The release came, or the region entered said the avatar is a root there.</summary>
        Released,
        /// <summary>The region entered gave no answer, or kept saying <c>provisional</c>: this region gave up. It is not the avatar's root and does not keep a ghost of it (<see cref="SendAvatarState.CompleteHandoff"/>).</summary>
        GaveUp,
    }

    internal class SendAvatarState : TransitStateBase
    {
        private static readonly ILog _log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);
        private InTransitAvatar _avatar;
        private uint _epoch;
        private ulong _chain;
        private bool _epochTaken;
        private uint _flagsSent;

        /// <summary>
        /// False from the moment the viewer has been told to cross (the commit point, ADR 0045 point 6) for a region that took the crossing's epoch: from then on this region never makes the avatar a root on its own.
        /// The one way back is the region entered answering that it has no such crossing (<see cref="AwaitRelease"/>).
        /// </summary>
        private bool _restoreAllowed = true;

        public SendAvatarState(InTransitAvatar _avatar, TransitStateBase progenitor)
        {
            this._avatar = _avatar;
            this.Progenitor = progenitor;
        }

        public override async Task StateEntry()
        {
            await _avatar.TriggerOnTransitStageChanged(TransitStage.SendEstablishChildPresence, _avatar.RideOnPrims);

            SimpleRegionInfo destination = _avatar.TransitArgs.DestinationRegion;

            //do we have a presence on the destination?
            if (!_avatar.ScenePresence.RemotePresences.HasPresenceOnRegion(destination.RegionHandle))
            {
                //no, we need to establish a new presence
                Tuple<EstablishPresenceResult, string> result = 
                    await _avatar.ScenePresence.RemotePresences.EstablishPresenceOnRegionLocked(destination, false, true);

                if (result.Item1 != EstablishPresenceResult.Success)
                {
                    //something broke 
                    _avatar.ScenePresence.ControllingClient.SendAlertMessage(
                        "Unable to complete transfer to new region: " + result.Item2);

                    throw new SendAvatarException(
                        String.Format("Could not establish presence on remote region: {0}", result.Item2), CrossingReason.Presence);
                }

                PushRollback(async () => await _avatar.ScenePresence.RemotePresences.DropRemotePresenceLocked(destination, true));
            }

            AvatarRemotePresence remotePresence = null;
            _avatar.ScenePresence.RemotePresences.TryGetRemotePresenceLocked(destination.RegionHandle, 
                (AvatarRemotePresence pres) => 
                    {
                        remotePresence = pres;
                    }
            );

            if (remotePresence == null)
            {
                //something is horked
                throw new SendAvatarException(
                    String.Format("Presence could not be established on new region for {0}", _avatar.ScenePresence.Name), CrossingReason.Presence);
            }

            _avatar.Timer?.EndPhase(CrossingPhase.ChildPresence);

            //we have a presence now, we can send the child agent update
            await _avatar.TriggerOnTransitStageChanged(TransitStage.SendAvatarHandoff, _avatar.RideOnPrims);
            _avatar.HandoffBegun = true;

            //the ChildAgentUpdate below will always stop attachment scripts to transmit their state
            //if anything from this point on fails, we need to start the scripts running again
            PushRollback(() =>
                {
                    List<SceneObjectGroup> attachments = _avatar.ScenePresence.GetAttachments();
                    foreach (var att in attachments)
                    {
                        att.EndTransit(false);
                    }
                }
            );

            // Invoke the agent2 entry point
            ChildAgentUpdate2Response rc = this.SendChildAgentUpdate2();
            switch (rc)
            {
                case ChildAgentUpdate2Response.Ok:
                    break;  // continue normally
                case ChildAgentUpdate2Response.AccessDenied:
                    // The gate of the region entered refused a rider that the copy allowed: no ride-along towards it for ten seconds, or until the copy has a new version (ADR 0050 point 7)
                    if (_avatar.TransitArgs.RideAlongGroup != null)
                        _avatar.ScenePresence.RememberRefusal(destination.RegionHandle);
                    throw new SendAvatarException(
                        String.Format("Region entry denied for {0}", _avatar.ScenePresence.Name), CrossingReason.Denied);
                case ChildAgentUpdate2Response.MethodNotAvailalble:
                    throw new SendAvatarException(
                        String.Format("Region change not available for {0}", _avatar.ScenePresence.Name), CrossingReason.Unavailable);
                case ChildAgentUpdate2Response.Error:
                default:
                    throw new SendAvatarException(
                        String.Format("Region change failed for {0}", _avatar.ScenePresence.Name), CrossingReason.UpdateFailed);
            }

            _avatar.Timer?.EndPhase(CrossingPhase.ChildUpdate);

            // Until the viewer is told to cross this region may still take the avatar back, and the region entered, which asks (the rider query), is told the avatar is still here: the one thing a provisional avatar at
            // a border needs to know before it goes on alone (ADR 0048 point 12). Not for a ride, whose region entered holds the avatar from the acceptance and never needs the answer.
            if (_epochTaken && _avatar.TransitArgs.Type == TransitType.OutboundCrossing && _avatar.TransitArgs.RideOnGroup == null)
            {
                _avatar.ScenePresence.NoteCrossingUncommitted(true);
                RollbackActions.Push(() => _avatar.ScenePresence.NoteCrossingUncommitted(false));
            }

            //this avatar is now considered a child agent
            _avatar.ScenePresence.MakeChildAgent(_avatar.TransitArgs.DestinationRegion.RegionHandle);

            // The region entered took the crossing's epoch, so it takes the viewer's controls for a few seconds (ADR 0045 point 3, handoff brief 63c-2). One that did not say so is of the previous minor, or took no new
            // epoch: nothing is forwarded, and this crossing goes as it always did (ADR 0047 point 7).
            if (_epochTaken && _avatar.TransitArgs.Type == TransitType.OutboundCrossing)
                _avatar.ScenePresence.OpenControlsForwarding(_avatar.TransitArgs.DestinationRegion, _epoch, _flagsSent,
                    ControlsForwardingRules.WindowFor(_avatar.IsRide));   // a rider's window lasts as long as the region entered may hold it (ADR 0048 point 4)
            else
                _avatar.ScenePresence.NoteNoControlsForwarding();   // a teleport, or a region of 10.0.x that acknowledged no epoch: no window, nothing forwarded, and the controller state this region kept is dropped (ADR scripting/0009 points 7.8 to 7.10)

            //if there is a failure, we will need to restore the user as a root agent
            Vector3 restorePos = _avatar.ScenePresence.AbsolutePosition;
            Util.ForceValidRegionXY(ref restorePos);

            ArmRollback(restorePos);

            //the user is ready to be transfered
            IEventQueue eq = _avatar.ScenePresence.Scene.RequestModuleInterface<IEventQueue>();

            bool eventWasQueued = false;
            switch (_avatar.TransitArgs.Type)
            {
                case TransitType.OutboundCrossing:
                    eventWasQueued = eq.CrossRegion(_avatar.TransitArgs.DestinationRegion.RegionHandle,
                        _avatar.TransitArgs.LocationInDestination,
                        _avatar.ScenePresence.Velocity,
                        _avatar.TransitArgs.DestinationRegion.ExternalEndPoint,
                        remotePresence.PresenceInfo.FullCapsSeedURL,
                        _avatar.ScenePresence.UUID,
                        _avatar.ScenePresence.ControllingClient.SessionId);
                    break;

                case TransitType.OutboundTeleport:
                    eventWasQueued = eq.TeleportFinishEvent(_avatar.TransitArgs.DestinationRegion.RegionHandle,
                        13,
                        _avatar.TransitArgs.DestinationRegion.ExternalEndPoint,
                        4,
                        (uint)_avatar.TransitArgs.TeleportFlags,
                        remotePresence.PresenceInfo.FullCapsSeedURL,
                        _avatar.ScenePresence.UUID);
                    break;

                default:
                    throw new SendAvatarException(String.Format("Invalid transit type {0} for sending avatar {1}",
                        _avatar.TransitArgs.Type));
            }

            if (!eventWasQueued)
            {
                throw new SendAvatarException(String.Format("Unable to enqueue transfer event for {0}",
                        _avatar.ScenePresence.Name), CrossingReason.Queue);
            }

            Commit();

            await CompleteHandoff();
        }

        /// <summary>
        /// What follows the viewer being told to cross: the wait for the region entered to say the avatar arrived, then what ends this region's part of the crossing (the attachments, the seat, the kill to the
        /// viewers here, the event that the avatar left).
        /// </summary>
        internal async Task CompleteHandoff()
        {
            //wait for confirmation of avatar on the other side
            HandoffEnd end = await AwaitRelease();
            _avatar.Timer?.EndPhase(CrossingPhase.Handoff);

            // The avatar that went on from the region entered and came back here while this region could not be told: it stands in this region, and logging it out would be the harm the give-up is there to prevent.
            // The presence was made a child before the viewer was told to cross, so a root here now came back, also by a way the epoch cannot show (a region of the previous minor ends the chain).
            bool returned = AvatarReturned() || !_avatar.ScenePresence.IsChildAgent;
            if (end == HandoffEnd.GaveUp && returned)
                end = HandoffEnd.Released;

            if (end == HandoffEnd.GaveUp)
                GiveUp();   // counted before the tail: the crossing is not "completed"

            // Every end where this region does not stay the avatar's root leaves what a crossing leaves: the attachments, the seat, the kill to the viewers here (ADR 0045 point 6, review of 63c-3).
            if (returned)
                RunReturnedTail();
            else
                RunSuccessTail();

            if (end == HandoffEnd.GaveUp)
                CloseViewersCircuit();

            _avatar.Timer?.EndPhase(CrossingPhase.Finish);
        }

        /// <summary>
        /// The region entered could not be made to say what became of the avatar (no answer, or <c>provisional</c> for longer than it can be): the crossing is counted rolled back as <c>unreachable</c>, and an operator can
        /// find the line in the log (ids only).
        /// </summary>
        private void GiveUp()
        {
            _avatar.Timer?.Fail(CrossingReason.Unreachable, true);
            _log.ErrorFormat("[CROSSING]: gave up on the crossing of {0} to region {1} (chain {2}, epoch {3}): the region entered did not say whether the avatar arrived. The avatar is removed here and the viewer's circuit here is closed: the resident must log in again",
                _avatar.ScenePresence.UUID, _avatar.TransitArgs.DestinationRegion.RegionHandle, _chain, _epoch);
        }

        /// <summary>
        /// Ends the viewer's session through this region's circuit with a clear message, so that a resident whose viewer is still attached here (it never reached the region entered) logs in again and does not stand frozen
        /// in a region that no longer simulates the avatar. Done in the background: the message needs a moment to leave before the circuit closes.
        /// </summary>
        private void CloseViewersCircuit()
        {
            ScenePresence presence = _avatar.ScenePresence;
            Scene scene = presence.Scene;
            Util.FireAndForget(o =>
            {
                try
                {
                    presence.ControllingClient.KickEvenIfChild(GaveUpMessage);
                    scene.IncomingCloseAgent(presence.UUID);
                }
                catch (Exception e)
                {
                    _log.WarnFormat("[CROSSING]: closing the circuit of {0} after a crossing was given up failed ({1})", presence.UUID, e.GetType().Name);
                }
            });
        }

        /// <summary>
        /// The tail of a crossing whose avatar has come back to this region by a later crossing (<see cref="AvatarReturned"/>), told so late that the avatar stands here again: only the copies of the attachments this
        /// crossing left in transit are released and deleted. The avatar itself, its seat, its animations and the viewers' view of it belong to the later crossing and are not touched.
        /// </summary>
        private void RunReturnedTail()
        {
            List<SceneObjectGroup> old = _avatar.ScenePresence.GetAttachments().FindAll(att => att.InTransit);
            foreach (var att in old)
            {
                att.EndTransit(true);
            }

            _avatar.ScenePresence.AttachmentsCrossedToNewRegion(old);
            _log.InfoFormat("[CROSSING]: the avatar {0} came back here by a later crossing before the crossing to region {1} was settled: only the old attachment copies were released",
                _avatar.ScenePresence.UUID, _avatar.TransitArgs.DestinationRegion.RegionHandle);
        }

        /// <summary>What the resident reads when a crossing is given up on.</summary>
        internal const string GaveUpMessage = "\nThe region you were crossing into did not answer, so the crossing could not be finished. Please log in again.\n";

        /// <summary>The avatar is not this region's any more: its attachments are gone from the scene, its seat is empty, the viewers here are told to forget it.</summary>
        private void RunSuccessTail()
        {
            //matching endtransit for all attachments
            List<SceneObjectGroup> sentAttachments = _avatar.ScenePresence.GetAttachments();
            foreach (var att in sentAttachments)
            {
                att.EndTransit(true);
            }

            _avatar.ScenePresence.AttachmentsCrossedToNewRegion();
            
            //unsit the SP if appropriate
            if (_avatar.TransitArgs.RideOnPart != null)
            {
                _avatar.TransitArgs.RideOnPart.RemoveSeatedAvatar(_avatar.ScenePresence, false);
            }

            //this avatar is history.
            _avatar.ScenePresence.Reset(_avatar.TransitArgs.DestinationRegion);

            _avatar.ScenePresence.Scene.EventManager.TriggerAvatarLeavingRegion(_avatar.ScenePresence,
                _avatar.TransitArgs.DestinationRegion);
        }

        /// <summary>What the region entered answered to the crossing's update: the epoch and chain sent, and whether it said it took them (only then does it get a cancel or a query).</summary>
        internal void Answered(uint epoch, ulong chain, bool epochTaken, ChildAgentUpdate2Response? response = null)
        {
            _epoch = epoch;
            _chain = chain;
            _epochTaken = epochTaken;

            // An answer that was lost is not a refusal: the region entered may have taken the crossing and be simulating a body for the avatar. Its time-out would remove it in the end; a cancel (only the cancel, which a region
            // of the previous minor answers with a harmless 400 or 404, and never the query) tells it now, and makes it refuse the update if it is still on its way (ADR 0045 point 6).
            if (response == ChildAgentUpdate2Response.Error && !epochTaken && epoch != 0 && _avatar.TransitArgs.Type == TransitType.OutboundCrossing)
                RollbackActions.Push(CancelAtDestination);
        }

        /// <summary>
        /// Pushes an undo of this crossing's own doing (the attachments' scripts started again, the other region's presence dropped). It is skipped, and counted, when the avatar has come back to this region by a later crossing
        /// (<see cref="AvatarReturned"/>): the attachments in transit are the old copies, which must not be started beside the returned avatar's own, and the presence at the other region is not this crossing's to drop.
        /// </summary>
        internal void PushRollback(Action undo)
        {
            RollbackActions.Push(() =>
            {
                if (AvatarReturned())
                    SkippedRollback("an undo of the crossing's own doing");
                else
                    undo();
            });
        }

        /// <summary>
        /// Whether the avatar has come back to this region by a later crossing than the one this state sent: this region took an epoch above the one it sent, from another region (the chain's, or a new chain's). It is then
        /// this region's avatar again, and what this crossing left behind is only the old copies of its attachments. Only a crossing the region entered acknowledged has an epoch to compare.
        /// </summary>
        internal bool AvatarReturned()
        {
            if (!_epochTaken || _epoch == 0 || _avatar.TransitArgs.Type != TransitType.OutboundCrossing)
                return false;
            uint held = _avatar.ScenePresence.Authority.Read(out ulong sender, out ulong chain);
            return held != 0 && sender != _avatar.ScenePresence.Scene.RegionInfo.RegionHandle && (chain != _chain || held > _epoch);
        }

        private void SkippedRollback(string what)
        {
            _avatar.ScenePresence.Scene.StatsReporter?.Measurements.ProvisionalCounted(ProvisionalOutcome.RollbackSkipped);
            _log.InfoFormat("[CROSSING]: rollback of the crossing of {0} to region {1} skipped ({2}): the avatar is already a root here or has come back here by a later crossing",
                _avatar.ScenePresence.UUID, _avatar.TransitArgs.DestinationRegion.RegionHandle, what);
        }

        /// <summary>
        /// What undoes the crossing if it fails before the viewer is told: the avatar made a root again here, and (pushed after, so that it runs first) a cancel to a region that took the crossing's epoch, which is not sent to
        /// one that did not say it took it (ADR 0045 point 6, ADR 0047 point 7).
        /// </summary>
        internal void ArmRollback(Vector3 restorePos)
        {
            RollbackActions.Push(() =>
            {
                if (!_restoreAllowed)
                    return;
                // A presence that is already a root here (the avatar came back, or this rollback runs twice) is never made one again: that swaps its local id, snaps it to the old border position and would
                // restart the first crossing's copies of the attachments beside the returned avatar's own.
                if (!_avatar.ScenePresence.IsChildAgent || AvatarReturned())
                    SkippedRollback("the avatar is a root here");
                else
                    _avatar.ScenePresence.MakeRootAgent(restorePos);
            });

            if (_epochTaken && _avatar.TransitArgs.Type == TransitType.OutboundCrossing)
                RollbackActions.Push(CancelAtDestination);
        }

        /// <summary>
        /// The viewer has been told to cross: for a region that took the crossing's epoch, this region never makes the avatar a root on its own from here (ADR 0045 point 6). The one way back is the region entered
        /// answering that it has no such crossing (<see cref="AwaitRelease"/>).
        /// </summary>
        internal void Commit()
        {
            if (_epochTaken && _avatar.TransitArgs.Type == TransitType.OutboundCrossing)
            {
                _restoreAllowed = false;
                _avatar.ScenePresence?.NoteCrossingUncommitted(false);   // the viewer is told to cross: the rider query is answered "none" from here (ADR 0048 point 12)
                if (_avatar.TransitArgs.RideOnGroup != null)
                    _avatar.ScenePresence?.NoteRideCommitted();   // an acknowledged ride: this region is listed at the user server (ADR 0048 point 5)
            }
        }

        /// <summary>The rollback that cancels the crossing at the region entered, then states the avatar's location here again. The call is bounded (<see cref="Halcyon.Framework.Communications.Clients.RegionClient.CONTROLS_TIMEOUT"/>) and a failure of it is the region entered's time-out to deal with.</summary>
        private void CancelAtDestination()
        {
            if (!_restoreAllowed)
                return;   // the viewer was told to cross: only a region that says it has no such crossing allows a way back

            Scene scene = _avatar.ScenePresence.Scene;
            try
            {
                scene.SendCrossingMessageAsync(CrossingMessageKind.Cancel, _avatar.TransitArgs.DestinationRegion, _avatar.ScenePresence.UUID, _chain, _epoch).GetAwaiter().GetResult();
            }
            catch (Exception e)
            {
                _log.WarnFormat("[CROSSING]: cancel of the crossing of {0} failed: {1}", _avatar.ScenePresence.UUID, e.Message);
            }

            // This region keeps the avatar. The region entered reported the avatar there if it held it as a rider (ADR 0048), and undoing the hold reports nothing; nor does this region if it never made the avatar
            // a child (an answer that was lost): it says the avatar is here again, after the cancel, so that instant messages and a new login's log-off reach this region.
            scene.RestateRootAgentScene(_avatar.ScenePresence.UUID);
        }

        /// <summary>
        /// Waits for the region entered to say the viewer arrived. When that does not come in time and the region entered took the crossing's epoch, asks it what it holds (ADR 0045 point 6) instead of rolling back at once,
        /// and goes on asking until it is told something this region can act on:
        /// <c>root</c> (the release was lost: the crossing is done), <c>unknown</c> (it has no such crossing, and refuses the viewer's late arrival, so it is safe to take the avatar back: the timeout stands),
        /// <c>provisional</c> (the viewer may still arrive: asked again every <see cref="InTransitAvatar.QueryIntervalMilliseconds"/>, which ends in one of the others when the region entered's own time-out is over:
        /// <see cref="ProvisionalRules.Timeout"/>), or no answer (asked again, <see cref="CommitRules.QueryAttempts"/> times in all). A region entered that never says, or says <c>provisional</c> for longer than
        /// <see cref="InTransitAvatar.MaxProvisionalPolls"/> asks, ends in <see cref="HandoffEnd.GaveUp"/>: the avatar is not made a root again here (it may be one there). A crossing that was not acknowledged is today's.
        /// </summary>
        internal async Task<HandoffEnd> AwaitRelease()
        {
            try
            {
                await _avatar.WaitForRelease();
                return HandoffEnd.Released;
            }
            catch (SendAvatarException timeout) when (!_restoreAllowed && timeout.Reason == CrossingReason.Timeout)
            {
                int unanswered = 0;
                int provisional = 0;
                while (true)
                {
                    CrossingAnswer answer = await _avatar.ScenePresence.Scene.SendCrossingMessageAsync(CrossingMessageKind.Query, _avatar.TransitArgs.DestinationRegion, _avatar.ScenePresence.UUID, _chain, _epoch);
                    switch (answer)
                    {
                        case CrossingAnswer.Root:
                        case CrossingAnswer.Superseded:
                            // root: the release was lost. superseded: the same, and the avatar has gone on from there. Either way this region took the avatar to the other and must never take it back.
                            return HandoffEnd.Released;

                        case CrossingAnswer.Unknown:
                            _restoreAllowed = true;
                            throw;

                        case CrossingAnswer.Provisional:
                            unanswered = 0;
                            if (++provisional > _avatar.MaxProvisionalPolls)
                                return HandoffEnd.GaveUp;
                            break;

                        default:
                            if (++unanswered >= CommitRules.QueryAttempts)
                                return HandoffEnd.GaveUp;
                            break;
                    }

                    await Task.Delay(_avatar.QueryIntervalMilliseconds);
                }
            }
        }

        /// <summary>
        /// How long nobody has simulated the avatar: from its physics being suspended to this send. A duration, so the region entered needs no clock of ours (ADR 0045 point 2). The update's creation time, which a region in
        /// the same process takes as the start of its own time from the receipt, is set from the same instant: it was taken when the message object was made, before the attachments were serialized, so a crossing between two
        /// regions of one process counted the serialization in both.
        /// </summary>
        internal static void StampSendTimes(AgentData cAgent, long physicsSuspendedAt)
        {
            cAgent.AgentDataCreatedOn = Util.GetLongTickCount();
            if (physicsSuspendedAt != 0)
                cAgent.SuspendedMilliseconds = (float)System.Diagnostics.Stopwatch.GetElapsedTime(physicsSuspendedAt).TotalMilliseconds;
        }

        private ChildAgentUpdate2Response SendChildAgentUpdate2()
        {
            ScenePresence agent = _avatar.ScenePresence;
            SceneObjectGroup sceneObjectGroup = _avatar.TransitArgs.RideOnGroup;
            SceneObjectPart part = _avatar.TransitArgs.RideOnPart;
            ulong newRegionHandle = _avatar.TransitArgs.DestinationRegion.RegionHandle;
            SimpleRegionInfo neighbourRegion = _avatar.TransitArgs.DestinationRegion;
            Vector3 pos = _avatar.TransitArgs.LocationInDestination;
            AgentLocomotionFlags locomotionFlags = 0;

            if (_avatar.TransitArgs.Type == TransitType.OutboundCrossing)
            {
                locomotionFlags = AgentLocomotionFlags.Crossing;
            }
            else if (_avatar.TransitArgs.Type == TransitType.OutboundTeleport)
            {
                locomotionFlags = AgentLocomotionFlags.Teleport;
            }

            AgentData cAgent = new AgentData();
            agent.CopyToForRootAgent(cAgent);

            // One more than the epoch this region holds for the avatar, recorded at once (a retry, or a crossing back, is higher again). The region entered says in its answer whether it took it.
            cAgent.AuthorityEpoch = agent.Authority.NextForSending(agent.Scene.RegionInfo.RegionHandle, out ulong chain);
            cAgent.AuthorityChain = chain;

            if (part == null)
                cAgent.Position = pos;

            cAgent.LocomotionState = 1;
            cAgent.LocomotionFlags = locomotionFlags;

            List<SceneObjectGroup> attachments = agent.CollectAttachmentsForCrossing();

            //try the new comms first
            var engine = ProviderRegistry.Instance.Get<ISerializationEngine>();

            if (engine == null)
            {
                _log.ErrorFormat("[SCENE COMM]: Cannot send child agent update to {0}, Serialization engine is missing!", 
                    neighbourRegion.RegionHandle);
                return ChildAgentUpdate2Response.Error;
            }

            List<byte[]> serializedAttachments = new List<byte[]>();
            List<long> transitStarted = new List<long>();
            foreach (var att in attachments)
            {
                //mark the SOG in-transit. this along with the serialization below sends a disable to the script engine, but they are not cumulative 
                att.StartTransit();
                transitStarted.Add(att.TransitStartedTimestamp);   // the message says how long ago, as it is written: the receiving region gives the scripts' timers the time back (handoff brief 109)

                //we are stopping the scripts as part of the serialization process here
                //this means that later on, should the remote creation call fail, we need to re-enable them
                //reenabling is done via EndTransit with success==false
                byte[] sogBytes = engine.SceneObjectSerializer.SerializeGroupToBytes(att, SerializationFlags.FromCrossing | SerializationFlags.StopScripts);   // no bytecode: the receiving region compiles the script from its asset (handoff brief 64 stage b, item 5)
                serializedAttachments.Add(sogBytes);
            }

            cAgent.SerializedAttachments = serializedAttachments;
            cAgent.AttachmentTransitStartedTimestamps = transitStarted;
            
            var scene = agent.Scene;

            cAgent.CallbackURI = scene.RegionInfo.InsecurePublicHTTPServerURI +
                "/agent/" + agent.UUID.ToString() + "/" + agent.Scene.RegionInfo.RegionHandle.ToString() + "/release/";

            StampSendTimes(cAgent, locomotionFlags == AgentLocomotionFlags.Crossing ? _avatar.PhysicsSuspendedAt : 0);

            ChildAgentUpdate2Response resp = scene.InterregionComms.SendChildAgentUpdate2(neighbourRegion, cAgent);

            _flagsSent = cAgent.ControlFlags;
            // A region that took the crossing and did not say it took the epoch is of the previous minor: this crossing ends the chain of epochs for the avatar (ADR 0047 point 7).
            Answered(cAgent.AuthorityEpoch, chain, CrossingEpoch.AfterAnswer(agent, cAgent, resp), resp);

            if (resp == ChildAgentUpdate2Response.Error)
            {
                _log.ErrorFormat("[SCENE COMM]: Error sending child agent update to {0}", neighbourRegion.RegionHandle);
            }
            else if (resp == ChildAgentUpdate2Response.MethodNotAvailalble)
            {
                _log.ErrorFormat("[SCENE COMM]: Error sending child agent update to {0}, ChildAgentUpdate2 not available. Falling back to old method", neighbourRegion.RegionHandle);
            }

            return resp;
        }
    }
}
