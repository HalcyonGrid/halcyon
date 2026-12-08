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
using System.Threading.Tasks;
using log4net;
using Halcyon.Configuration;
using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Scripting.WorldComm;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.Region.CoreModules.Avatar.Chat
{
    public class ChatModule : IRegionModule, IChatModule
    {
        private static readonly ILog m_log =
            LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private const int DEBUG_CHANNEL = 2147483647;

        private bool m_enabled = true;
        private int m_saydistance = 30;
        private int m_shoutdistance = 100;
        private int m_whisperdistance = 10;
        private List<Scene> m_scenes = new List<Scene>();

        // Chat relayed to the neighbouring regions in other processes (handoff brief 110): [Chat] relay_across_borders, on by default. Off, nothing is sent and the endpoint is not there (a
        // neighbour that asks is answered 404, which it takes as "no relay here"), and the listens of the other regions of this process hear nothing of this region either: chat is as it was.
        private bool m_relayAcrossBorders = true;
        private ChatRelay m_relay;
        private ChatRelayEndpoint m_relayEndpoint;
        private readonly HashSet<object> m_relayServers = new HashSet<object>();

        internal object m_syncInit = new object();

        #region IRegionModule Members
        public virtual void Initialize(Scene scene, IConfigSource config)
        {
            // wrap this in a try block so that defaults will work if
            // the config file doesn't specify otherwise.
            try
            {
                m_enabled = config.Configs["Chat"].GetBoolean("enabled", m_enabled);
                if (!m_enabled) return;

                m_whisperdistance = config.Configs["Chat"].GetInt("whisper_distance", m_whisperdistance);
                m_saydistance = config.Configs["Chat"].GetInt("say_distance", m_saydistance);
                m_shoutdistance = config.Configs["Chat"].GetInt("shout_distance", m_shoutdistance);
                m_relayAcrossBorders = config.Configs["Chat"].GetBoolean("relay_across_borders", m_relayAcrossBorders);
            }
            catch (Exception)
            {
            }

            lock (m_syncInit)
            {
                PruneClosedScenes();
                if (!m_scenes.Contains(scene))
                {
                    m_scenes.Add(scene);
                    scene.EventManager.OnNewClient += OnNewClient;
                    scene.EventManager.OnChatFromWorld += OnChatFromWorld;
                    scene.EventManager.OnChatBroadcast += OnChatBroadcast;
                    scene.RegisterModuleInterface<IChatModule>(this);
                    StartRelay(scene, config);
                }
            }

            m_log.InfoFormat("[CHAT]: Initialized for {0} w:{1} s:{2} S:{3}", scene.RegionInfo.RegionName,
                             m_whisperdistance, m_saydistance, m_shoutdistance);
        }
        
        public virtual void PostInitialize()
        {
        }

        public virtual void Close()
        {
            m_relay?.Dispose();
        }

        public virtual string Name
        {
            get { return "ChatModule"; }
        }

        public virtual bool IsSharedModule
        {
            get { return true; }
        }

        #endregion


        public virtual void OnNewClient(IClientAPI client)
        {
            client.OnChatFromClient += OnChatFromClient;
        }

        private async Task<bool> PrefilterChat(Object sender, OSChatMessage c)
        {
            if (c.Type != ChatTypeEnum.Say)
                return false;

            string[] separators = {" ", "\t"};
            string[] args = c.Message.Split(separators, StringSplitOptions.RemoveEmptyEntries);
            if (args.Length < 1)
                return false;

            if (args[0].Length < 3)
                return false;
            if (args[0].Substring(0, 2) != "/!")
                return false;

            if (sender is IClientAPI)
            {
                await HandleChatCommand((IClientAPI)sender, c, args);
                return true;
            }

            return false;
        }

        public virtual void OnChatFromClient(object sender, OSChatMessage c)
        {
            OnChatFromClientInternal(sender, c).FireAndForget(); // FireAndForget prevents exceptions from crashing the system and logs them vs an async void method that does the former and not the latter.
        }

        public virtual async Task OnChatFromClientInternal(object sender, OSChatMessage c)
        {
            if (await PrefilterChat(sender, c))
                return;

            // The obsolete chat type 3 is a say, here and everywhere (owner decision on the review of handoff brief 110): it had no distance of its own, so a line of it reached every avatar of the region
            // and of the co-hosted ones, and no listen heard it. It is made a say before anyone sees it, so the avatars, the listens and the relay all treat it as one.
            if ((int)c.Type == 3)
                c.Type = ChatTypeEnum.Say;

            // redistribute to interested subscribers
            Scene scene = (Scene)c.Scene;
            scene.EventManager.TriggerOnChatFromClient(sender, c);

            // to the neighbouring regions, on any channel but the debug channel: a listen there hears it as one here does
            RelayAvatarChat(scene, c);

            // early return if not on public or debug channel
            if (c.Channel != 0 && c.Channel != DEBUG_CHANNEL) return;

            // sanity check:
            if (c.SenderUUID == UUID.Zero)
            {
                m_log.ErrorFormat("[CHAT] OnChatFromClient from {0} has empty Sender field!", sender);
                return;
            }

            DeliverChatToAvatars(ChatSourceType.Agent, c);
        }

        public virtual void OnChatFromWorld(Object sender, OSChatMessage c)
        {
            if ((int)c.Type == 3)
                c.Type = ChatTypeEnum.Say;   // see OnChatFromClientInternal

            // to the neighbouring regions, on any channel but the debug channel: a listen there hears it as one here does
            RelayObjectChat(c);

            // early return if not on public or debug channel
            if (c.Channel != 0 && c.Channel != DEBUG_CHANNEL) return;

            DeliverChatToAvatars(ChatSourceType.Object, c);
        }

        protected virtual void DeliverChatToAvatars(ChatSourceType sourceType, OSChatMessage c)
        {
            string fromName = c.From;
            UUID fromID = UUID.Zero;
            UUID ownerID = c.GeneratingAvatarID;
            UUID destID = c.DestinationUUID;
            string message = c.Message;
            IScene scene = c.Scene;
            Vector3 fromPos = c.Position;
            Vector3 regionPos = new Vector3(scene.RegionInfo.RegionLocX * Constants.RegionSize,
                                            scene.RegionInfo.RegionLocY * Constants.RegionSize, 0);

            if (c.Channel == DEBUG_CHANNEL) c.Type = ChatTypeEnum.DebugChannel;

            switch (sourceType) 
            {
                case ChatSourceType.Agent:
                    if (!(scene is Scene))
                    {
                        m_log.WarnFormat("[CHAT]: scene {0} is not a Scene object, cannot obtain scene presence for {1}",
                            scene.RegionInfo.RegionName, c.SenderUUID);
                        return;
                    }
                    ScenePresence avatar;
                    if((scene as Scene).TryGetAvatar(c.SenderUUID, out avatar))
                    {
                        fromPos = avatar.AbsolutePosition;
                        fromName = avatar.Name;
                        fromID = c.SenderUUID;
                        ownerID = c.SenderUUID;
                    }
                    else
                    {
                        m_log.WarnFormat("[CHAT]: cannot obtain scene presence for {0}",
                            c.SenderUUID);
                        return;
                    }

                    break;

                case ChatSourceType.Object:
                    fromID = c.SenderUUID;
                break;
            }

            // TODO: iterate over message
            if (message.Length >= 1000) // libomv limit
                message = message.Substring(0, 1000);

            // m_log.DebugFormat("[CHAT]: DCTA: fromID {0} fromName {1}, cType {2}, sType {3}", fromID, fromName, c.Type, sourceType);

            // An avatar's chat does not pass between a parcel with "Avatars on other parcels can see and chat with avatars on this parcel" off and any other parcel (handoff brief 123 item P1). Objects' chat is
            // not affected (see AvatarChatIsKeptApart).
            // The speaker's parcel is looked up once for the line, and an avatar out of range is not looked up at all.
            bool avatarSpeaker = sourceType == ChatSourceType.Agent && scene is Scene;
            ILandObject speakerParcel = avatarSpeaker ? ParcelAt((Scene)scene, fromPos) : null;

            foreach (Scene s in m_scenes)
            {
                s.ForEachScenePresence(delegate(ScenePresence presence)
                    {
                                           
                        if (!presence.IsChildAgent)
                            if ((destID == UUID.Zero) || (destID == presence.UUID))
                            {
                                if (avatarSpeaker && ChatReaches(presence, fromPos, regionPos, c.Type) && AvatarChatIsKeptApart(speakerParcel, presence.Scene, presence.AbsolutePosition))
                                    return;
                                TrySendChatMessage(presence, fromPos, regionPos, fromID, fromName, ownerID,
                                    c.Type, message, sourceType);
                            }
                    });
            }
        }

        static private Vector3 CenterOfRegion = new Vector3(128, 128, 30);
        
        public virtual void OnChatBroadcast(Object sender, OSChatMessage c)
        {
            // unless the chat to be broadcast is of type Region, we
            // drop it if its channel is neither 0 nor DEBUG_CHANNEL
            if (c.Channel != 0 && c.Channel != DEBUG_CHANNEL && c.Type != ChatTypeEnum.Region) return;

            ChatTypeEnum cType = c.Type;
            if (c.Channel == DEBUG_CHANNEL)
                cType = ChatTypeEnum.DebugChannel;

            if (cType == ChatTypeEnum.Region)
                cType = ChatTypeEnum.Say;

            if (c.Message.Length > 1100)
                c.Message = c.Message.Substring(0, 1000);

            // broadcast chat works by redistributing every incoming chat
            // message to each avatar in the scene.
            string fromName = c.From;
            
            UUID fromID = UUID.Zero;
            UUID ownerID = c.GeneratingAvatarID;
            ChatSourceType sourceType = ChatSourceType.Object;
            ScenePresence avatar;
            if ((c.Scene as Scene).TryGetAvatar(c.SenderUUID, out avatar))
            {
                fromID = c.SenderUUID;
                fromName = avatar.Name;
                ownerID = c.SenderUUID;
                sourceType = ChatSourceType.Agent;
            } 
            else if (c.SenderUUID != UUID.Zero)
            {
                fromID = c.SenderUUID; 
            }

            // m_log.DebugFormat("[CHAT] Broadcast: fromID {0} fromName {1}, cType {2}, sType {3}", fromID, fromName, cType, sourceType);

            ((Scene)c.Scene).ForEachScenePresence(
                delegate(ScenePresence presence)
                {
                    // ignore chat from child agents
                    if (presence.IsChildAgent) return;
                    
                    IClientAPI client = presence.ControllingClient;
                    
                    // don't forward SayOwner chat from objects to
                    // non-owner agents
                    if ((c.Type == ChatTypeEnum.Owner) &&
                        (ownerID != client.AgentId))
                        return;

                    presence.Scene.EventManager.TriggerOnChatToClient(c.Message, fromID,
                        client.AgentId, presence.Scene.RegionInfo.RegionID, (uint)Util.UnixTimeSinceEpoch(), 
                        ChatToClientType.InworldChat);

                    client.SendChatMessage(c.Message, (byte)cType, CenterOfRegion, fromName, fromID, ownerID,
                                           (byte)sourceType, (byte)ChatAudibleLevel.Fully);
                });
        }


        public bool ShouldChatCrossRegions(ChatTypeEnum type)
        {
            switch (type)
            {
                case ChatTypeEnum.Whisper:      return true;
                case ChatTypeEnum.Say:          return true;
                case ChatTypeEnum.Shout:        return true;
                case (ChatTypeEnum)3:           return true;    // 3 is an obsolete version of Say
                case ChatTypeEnum.StartTyping:  return false;
                case ChatTypeEnum.StopTyping:   return false;
                case ChatTypeEnum.DebugChannel: return false;
                case ChatTypeEnum.Region:       return false;
                case ChatTypeEnum.Owner:        return false;
                case ChatTypeEnum.Direct:       return false;   // llRegionSayTo
                case ChatTypeEnum.Broadcast:    return true;
            }
            return false;   // by default, new types will stay within the region
        }

        /// <summary>Whether a line of a type, spoken at a position, reaches an avatar by distance: the region it is in (a type that stays in its region does not cross) and the distance of its kind.</summary>
        private bool ChatReaches(ScenePresence presence, Vector3 fromPos, Vector3 regionPos, ChatTypeEnum type)
        {
            if ((int)type == 3)
                type = ChatTypeEnum.Say;   // a caller that did not go through the hooks above: still a say

            if ((presence.Scene.RegionInfo.RegionLocX != ((uint)regionPos.X) / Constants.RegionSize) ||
                (presence.Scene.RegionInfo.RegionLocY != ((uint)regionPos.Y) / Constants.RegionSize))
            {   // Different region?
                if (!ShouldChatCrossRegions(type))
                    return false;
            }

            Vector3 fromRegionPos = fromPos + regionPos;
            Vector3 toRegionPos = presence.AbsolutePosition +
                new Vector3(presence.Scene.RegionInfo.RegionLocX * Constants.RegionSize,
                            presence.Scene.RegionInfo.RegionLocY * Constants.RegionSize, 0);

            // fix the exception that happens if 
            double fdist = Util.GetDistanceTo(toRegionPos, fromRegionPos);
            if (fdist > (double)Int32.MaxValue)
                return false;
            if (fdist < -(double)Int32.MaxValue)
                return false;
            int dis = Math.Abs((int) fdist);    // throws an exception on the cast if out of range
            if (type == ChatTypeEnum.Whisper && dis > m_whisperdistance ||
                type == ChatTypeEnum.Say && dis > m_saydistance ||
                type == ChatTypeEnum.Shout && dis > m_shoutdistance)
            {
                return false;
            }

            return true;
        }

        protected virtual void TrySendChatMessage(ScenePresence presence, Vector3 fromPos, Vector3 regionPos,
                                                  UUID fromAgentID, string fromName, UUID ownerID, ChatTypeEnum type,
                                                  string message, ChatSourceType src)
        {
            if ((int)type == 3)
                type = ChatTypeEnum.Say;   // a caller that did not go through the hooks above: still a say

            if (!ChatReaches(presence, fromPos, regionPos, type))
                return;

            presence.Scene.EventManager.TriggerOnChatToClient(message, fromAgentID,
                presence.UUID, presence.Scene.RegionInfo.RegionID, (uint)Util.UnixTimeSinceEpoch(), 
                ChatToClientType.InworldChat);
            // TODO: should change so the message is sent through the avatar rather than direct to the ClientView
            presence.ControllingClient.SendChatMessage(message, (byte) type, fromPos, fromName, fromAgentID,
                                                       ownerID, (byte)src, (byte)ChatAudibleLevel.Fully);
        }
        
        #region The parcel option "Avatars on other parcels can see and chat with avatars on this parcel" (handoff brief 123 item P1)

        /// <summary>The parcel a point of a region is on, or null when there is none (a region with no land yet, a point off the region).</summary>
        private static ILandObject ParcelAt(Scene scene, Vector3 position)
        {
            ILandChannel land = scene?.LandChannel;
            if (land == null)
                return null;

            try
            {
                return land.GetLandObject(position.X, position.Y) ?? land.GetNearestLandObjectInRegion(position.X, position.Y);
            }
            catch (Exception)
            {
                return null;   // a position that is not a number or not a place: no parcel, so no rule
            }
        }

        private static bool IsClosedParcel(ILandObject parcel)
        {
            return parcel != null && !parcel.landData.SeeAVs;
        }

        /// <summary>
        /// Whether the chat of an avatar speaking on a parcel is kept from an avatar at a position of another (or the same) region by the parcel option "Avatars on other parcels can see and chat with
        /// avatars on this parcel". Second Life's Knowledge Base: with it off, avatars outside the parcel cannot see the avatars on it and the reverse, and nearby text chat is blocked in both directions (group
        /// chat, voice and sounds are not). So: the two avatars are on different parcels, and either parcel has the option off. An avatar is on the parcel its position is in, so one standing on the line
        /// between two parcels is on the one that cell belongs to; avatars on the same parcel always hear each other. This is for avatar chat: an object's chat and a script's listen are not affected
        /// (the Knowledge Base says other objects are not; whether an object's chat crosses is not measured: check 110b, parts C and D). The speaker's parcel is the caller's, found once for the line.
        /// </summary>
        internal static bool AvatarChatIsKeptApart(ILandObject speakerParcel, Scene listenerScene, Vector3 listenerPosition)
        {
            ILandObject listenerParcel = ParcelAt(listenerScene, listenerPosition);

            if (speakerParcel != null && listenerParcel != null && speakerParcel.landData.GlobalID == listenerParcel.landData.GlobalID)
                return false;

            return IsClosedParcel(speakerParcel) || IsClosedParcel(listenerParcel);
        }

        #endregion

        #region Chat relayed to and from the neighbouring regions (handoff brief 110)

        /// <summary>
        /// Whether chat is relayed across borders (<c>[Chat] relay_across_borders</c>): to the listens of the other regions of this process always, and to regions in other processes when there is a grid key
        /// to send and take it with (<see cref="Relay"/> is null without one).
        /// </summary>
        public bool RelayAcrossBorders
        {
            get { return m_relayAcrossBorders; }
        }

        /// <summary>The endpoint a neighbour's chat arrives at, for the tests that call it as the HTTP server does.</summary>
        internal ChatRelayEndpoint RelayEndpoint
        {
            get { return m_relayEndpoint; }
        }

        internal ChatRelay Relay
        {
            get { return m_relay; }
        }

        /// <summary>
        /// Sets the relay up for a scene's process: the sender with its queues, and the endpoint on the scene's HTTP server, behind the grid key and the body bound before anything is read (the
        /// first scene of each server; a process has one). Nothing is set up when the operator turned the relay off, or when no grid key is configured (a request could not be authenticated).
        /// </summary>
        private void StartRelay(Scene scene, IConfigSource config)
        {
            if (!m_relayAcrossBorders)
                return;

            string key = null;
            try
            {
                key = config.Configs["Network"].GetString("grid_send_key");
            }
            catch (Exception)
            {
            }
            if (string.IsNullOrEmpty(key))
            {
                m_log.Info("[CHAT]: Chat is not relayed to neighbouring regions: no [Network] grid_send_key is set");
                return;
            }

            if (m_relay == null)
            {
                m_relay = new ChatRelay(key);
                m_relayEndpoint = new ChatRelayEndpoint(key, SceneOfHandle, DeliverRelayed);
            }

            // A neighbour that comes up again (started, or restarted on another build) may have the endpoint now: its silence ends.
            if (scene.SurroundingRegions != null)
            {
                ulong self = scene.RegionInfo.RegionHandle;
                scene.SurroundingRegions.OnNeighborStateChange += (neighbour, change) =>
                {
                    if (change == NeighborStateChangeType.NeighborUp)
                        m_relay?.NeighbourIsUp(self, neighbour.RegionHandle);
                };
            }

            IHttpServer server = scene.CommsManager?.HttpServer;
            if (server is BaseHttpServer http && m_relayServers.Add(http))
            {
                http.AddHTTPHandler(ChatRelayEndpoint.Path, m_relayEndpoint.Handle, new HttpHandlerGuard
                {
                    Authorize = headers => Util.CheckHttpAuthorization(key, headers),
                    MaxRequestBytes = Halcyon.Region.CoreModules.ServiceConnectors.Interregion.InterregionBounds.ChatBytes,
                });
            }
        }

        /// <summary>
        /// The region of this process with a handle, or null. A region that was closed is not one: the simulator closes a region (to move it to another process, or to start it again) without telling
        /// this shared module, so a closed scene is skipped here and left out of the list, as the next scene of the same handle (a region that came back) must be found first.
        /// </summary>
        private Scene SceneOfHandle(ulong handle)
        {
            lock (m_syncInit)
            {
                Scene found = null;
                bool closed = false;
                foreach (Scene scene in m_scenes)
                {
                    if (scene.ShuttingDown)
                        closed = true;
                    else if (found == null && scene.RegionInfo.RegionHandle == handle)
                        found = scene;
                }
                if (closed)
                    PruneClosedScenes();
                return found;
            }
        }

        /// <summary>Drops the scenes that were closed from the list. The list is replaced, not changed, so a loop over it elsewhere in the module goes on over the list it began with.</summary>
        private void PruneClosedScenes()
        {
            lock (m_syncInit)
            {
                if (m_scenes.Exists(s => s.ShuttingDown))
                    m_scenes = m_scenes.FindAll(s => !s.ShuttingDown);
            }
        }

        private void RelayAvatarChat(Scene scene, OSChatMessage c)
        {
            if (!m_relayAcrossBorders || !ChatRelayRules.CarriesType((int)c.Type) || c.Channel == DEBUG_CHANNEL || string.IsNullOrEmpty(c.Message))
                return;

            ScenePresence avatar;
            if (!scene.TryGetAvatar(c.SenderUUID, out avatar))
                return;

            // The speaker is on a parcel that keeps its avatars' chat to itself: every parcel of a neighbouring region is another parcel, so no avatar there may hear it. It is not sent at all, rather than sent
            // with a mark for the receiver to obey: a neighbour of 10.0.x does not know the mark. (A listen there is an object's: it would hear it, but the same line would reach that region's avatars.)
            if (IsClosedParcel(ParcelAt(scene, avatar.AbsolutePosition)))
                return;

            RelayChat(scene, c.Type, c.Channel, ChatSourceType.Agent, avatar.Name, avatar.UUID, avatar.UUID, UUID.Zero, avatar.AbsolutePosition, c.Message);
        }

        private void RelayObjectChat(OSChatMessage c)
        {
            Scene scene = c.Scene as Scene;
            if (!m_relayAcrossBorders || scene == null || !ChatRelayRules.CarriesType((int)c.Type) || c.Channel == DEBUG_CHANNEL || string.IsNullOrEmpty(c.Message))
                return;

            RelayChat(scene, c.Type, c.Channel, ChatSourceType.Object, c.From ?? string.Empty, c.SenderUUID, c.GeneratingAvatarID, c.DestinationUUID, c.Position, c.Message);
        }

        /// <summary>The distance chat of a type travels; the obsolete type 3 is a say.</summary>
        private int RangeOf(ChatTypeEnum type)
        {
            switch (type)
            {
                case ChatTypeEnum.Whisper: return m_whisperdistance;
                case ChatTypeEnum.Shout: return m_shoutdistance;
                default: return m_saydistance;
            }
        }

        /// <summary>
        /// A line spoken in <paramref name="scene"/> goes to each of the eight neighbouring regions whose square is within the type's distance of the speaker. A neighbour in this process hears it through the
        /// loop that already serves its avatars (channel 0), and here through its listens, directly; a neighbour in another process is sent it, on its queue. It is never relayed onward: what arrives is
        /// delivered and goes no further.
        /// </summary>
        private void RelayChat(Scene scene, ChatTypeEnum type, int channel, ChatSourceType source, string name, UUID id, UUID owner, UUID destination, Vector3 position, string text)
        {
            if (float.IsNaN(position.X) || float.IsNaN(position.Y) || float.IsNaN(position.Z) || float.IsInfinity(position.X) || float.IsInfinity(position.Y) || float.IsInfinity(position.Z))
                return;

            uint locX = scene.RegionInfo.RegionLocX, locY = scene.RegionInfo.RegionLocY;
            double x = locX * (double)Constants.RegionSize + position.X;
            double y = locY * (double)Constants.RegionSize + position.Y;
            List<(int Dx, int Dy)> reached = ChatRelayRules.NeighboursInRange(x, y, locX, locY, RangeOf(type));
            if (reached.Count == 0)
                return;

            ChatRelayMessage message = new ChatRelayMessage
            {
                SenderRegion = scene.RegionInfo.RegionHandle, TargetRegion = 0, Type = (int)type, Channel = channel, Source = (int)source,
                Name = TextLimits.TruncateUtf8(name ?? string.Empty, ChatRelayRules.NameBytes), Id = id.ToString(), Owner = owner.ToString(),
                Destination = destination == UUID.Zero ? null : destination.ToString(),
                X = x, Y = y, Z = position.Z, Text = TextLimits.TruncateUtf8(text, ChatRelayRules.TextBytes),
            };

            List<ulong> remote = new List<ulong>(3);
            foreach ((int dx, int dy) in reached)
            {
                ulong handle = Util.RegionHandleFromLocation((uint)(locX + dx), (uint)(locY + dy));
                Scene local = SceneOfHandle(handle);
                if (local != null)
                {
                    DeliverToListens(local, message);
                    continue;
                }

                // Only a neighbour the region knows is up is sent anything, and nothing is sent at all without a grid key (there is then no sender).
                if (m_relay != null && scene.SurroundingRegions != null && scene.SurroundingRegions.GetKnownNeighborByHandle(handle) != null)
                    remote.Add(handle);
            }

            if (remote.Count == 0)
                return;

            // One speaker may put only so many lines a second on the queues, however many neighbours they reach: a script that shouts in a loop fills its own bucket and no more of the lane.
            bool isAvatar = source == ChatSourceType.Agent;
            if (!m_relay.AdmitSpeaker(id, isAvatar))
            {
                scene.StatsReporter?.Measurements.ChatWasDropped();
                return;
            }

            // A body the receiver would refuse (a text of control characters is six bytes a character in JSON) is cut until it fits, measured with the longest handle there is: heard here, heard next door.
            message.TargetRegion = ulong.MaxValue;
            for (int attempt = 0; message.ToBytes().Length > Halcyon.Region.CoreModules.ServiceConnectors.Interregion.InterregionBounds.ChatBytes; attempt++)
            {
                int bytes = System.Text.Encoding.UTF8.GetByteCount(message.Text);
                message.Text = attempt < 16 ? TextLimits.TruncateUtf8(message.Text, bytes * 3 / 4) : string.Empty;
                if (message.Text.Length == 0)
                {
                    scene.StatsReporter?.Measurements.ChatWasDropped();
                    return;
                }
            }

            foreach (ulong handle in remote)
            {
                message.TargetRegion = handle;
                m_relay.Send(scene, handle, message.ToBytes(), isAvatar);
            }
        }

        /// <summary>
        /// A message from a neighbouring region arrived (the endpoint has made every check): it is delivered as if spoken at its position, by this region's own distances, to the avatars here
        /// (channel 0) and to the listens here (every channel). The position is converted into this region's frame, which the viewers and the listens measure from.
        /// </summary>
        private void DeliverRelayed(Scene target, ChatRelayMessage message)
        {
            ChatTypeEnum type = message.Type == 3 ? ChatTypeEnum.Say : (ChatTypeEnum)message.Type;   // a sender that still writes the obsolete type: a say
            Vector3 origin = new Vector3(target.RegionInfo.RegionLocX * (float)Constants.RegionSize, target.RegionInfo.RegionLocY * (float)Constants.RegionSize, 0f);
            Vector3 position = new Vector3((float)(message.X - origin.X), (float)(message.Y - origin.Y), (float)message.Z);
            UUID id = message.IdKey, owner = message.OwnerKey, destination = message.DestinationKey;
            ChatSourceType source = (ChatSourceType)message.Source;

            if (message.Channel == 0)
            {
                target.ForEachScenePresence(delegate(ScenePresence presence)
                {
                    if (!presence.IsChildAgent && (destination == UUID.Zero || destination == presence.UUID))
                    {
                        // An avatar's line from a neighbouring region comes from another parcel than any here: an avatar on a closed parcel here does not hear it. An object's line is heard.
                        if (source == ChatSourceType.Agent && ChatReaches(presence, position, origin, type) && IsClosedParcel(ParcelAt(target, presence.AbsolutePosition)))
                            return;
                        TrySendChatMessage(presence, position, origin, id, message.Name, owner, type, message.Text, source);
                    }
                });
            }

            DeliverToListens(target, type, message.Channel, message.Name, id, message.Text, position, destination);
        }

        /// <summary>The listens of a region in this process hear a line spoken in a neighbouring region of it (its avatars are served by the loop that serves them all).</summary>
        private void DeliverToListens(Scene target, ChatRelayMessage message)
        {
            Vector3 origin = new Vector3(target.RegionInfo.RegionLocX * (float)Constants.RegionSize, target.RegionInfo.RegionLocY * (float)Constants.RegionSize, 0f);
            Vector3 position = new Vector3((float)(message.X - origin.X), (float)(message.Y - origin.Y), (float)message.Z);
            ChatTypeEnum type = message.Type == 3 ? ChatTypeEnum.Say : (ChatTypeEnum)message.Type;
            DeliverToListens(target, type, message.Channel, message.Name, message.IdKey, message.Text, position, message.DestinationKey);
        }

        private static void DeliverToListens(Scene target, ChatTypeEnum type, int channel, string name, UUID id, string text, Vector3 position, UUID destination)
        {
            // The region's listens (llListen): the same filters as for chat spoken here (channel, name, id, text), measured from the position in this region's frame.
            WorldCommModule listens = target.RequestModuleInterface<IWorldComm>() as WorldCommModule;
            listens?.DeliverMessage(type, channel, name, id, text, position, destination);
        }

        #endregion

        private List<SceneObjectGroup> FindMatchingObjects(string name, UUID agentId)
        {
            List<SceneObjectGroup> results = new List<SceneObjectGroup>();

            string target = String.Empty;
            UUID targetID;
            if (!UUID.TryParse(name, out targetID))
            {
                targetID = UUID.Zero;
                target = name.Trim().ToLowerInvariant();
                if (String.IsNullOrEmpty(target))
                    return results;
            }

            int count = 0;
            foreach (Scene scene in m_scenes)
            {
                bool includeAttachments = (agentId == UUID.Zero) ? false : scene.Permissions.IsGod(agentId);
                foreach (EntityBase ent in scene.Entities)
                {
                    if (ent is SceneObjectGroup)
                    {
                        SceneObjectGroup group = (SceneObjectGroup)ent;
                        if ((group.IsAttachment) && (!includeAttachments))
                                continue;
                        if (targetID != UUID.Zero)
                        {   // search by user
                            if (group.OwnerID == targetID)
                            {
                                results.Add(group);
                                count++;
                            }
                        }
                        else
                        {
                            // search by object name
                            if (group.Name.ToLowerInvariant().Contains(target))
                            {
                                results.Add(group);
                                count++;
                            }
                        }
                        // Don't let this list build up to huge counts if someone searches for "e"...
                        if (count >= 100)
                            return results;
                    }
                }
            }

            return results;
        }

        private void SendClientChat(IClientAPI client, string format, params Object[] args)
        {
            Vector3 Pos = new Vector3(128.0f, 128.0f, 128.0f);  // close enough, we're sending to the viewer no matter what
            string msg = String.Format(format, args);
            ((Scene)client.Scene).EventManager.TriggerOnChatToClient(msg, UUID.Zero,
                client.AgentId, client.Scene.RegionInfo.RegionID, (uint)Util.UnixTimeSinceEpoch(),
                ChatToClientType.InworldChat);
            client.SendChatMessage(msg, (byte)ChatTypeEnum.Say, Pos, client.Name, UUID.Zero, UUID.Zero, 
                (byte)ChatSourceType.System, (byte)ChatAudibleLevel.Fully);
        }

        private void SendSystemChat(IClientAPI client, string format, params Object[] args)
        {
            Vector3 GodPos = new Vector3(128.0f, 128.0f, 128.0f);
            string msg = String.Format(format, args);
            ((Scene)client.Scene).EventManager.TriggerOnChatToClient(msg, UUID.Zero,
                client.AgentId, client.Scene.RegionInfo.RegionID, (uint)Util.UnixTimeSinceEpoch(),
                ChatToClientType.InworldChat);
            client.SendChatMessage(msg, (byte)ChatTypeEnum.Say, GodPos, "System", UUID.Zero, UUID.Zero, 
                (byte)ChatSourceType.System, (byte)ChatAudibleLevel.Fully);
        }

        private void DumpPart(IClientAPI client, Scene scene, SceneObjectPart part)
        {
            if (part == part.ParentGroup.RootPart)
            {
                SendSystemChat(client, "Object {0} [{1}] '{2}' at {3}{4}", part.LocalId.ToString(), part.UUID.ToString(), part.Name, Util.LocationShortCode(scene.RegionInfo.RegionName, part.AbsolutePosition), part.ParentGroup.IsAttachment ? " (attached)" : "");
            }
            else
            {
                SceneObjectPart root = part.ParentGroup.RootPart;
                SendSystemChat(client, "Child prim {0} [{1}] '{2}' at {3}", part.LocalId.ToString(), part.UUID.ToString(), part.Name, Util.LocationShortCode(scene.RegionInfo.RegionName, part.AbsolutePosition));
                SendSystemChat(client, "Root prim {0} [{1}] '{2}' at {3}{4}", root.LocalId.ToString(), root.UUID.ToString(), root.Name, Util.LocationShortCode(scene.RegionInfo.RegionName, part.AbsolutePosition), part.ParentGroup.IsAttachment ? " (attached)" : "");
            }
        }

        private void FindObjects(IClientAPI client, string[] args)
        {
            if (args.Length <= 1)
            {
                SendSystemChat(client, "Error: expected either a UUID or a local ID for an object or user.");
                return;
            }

            string arg = args[1];
            UUID uuid = UUID.Zero;
            uint localID = 0;

            if (!UUID.TryParse(arg, out uuid))
                uuid = UUID.Zero;

            if (uuid != UUID.Zero)  // see if it's a prim
            {
                foreach (Scene scene in m_scenes)
                {
                    SceneObjectPart part = scene.GetSceneObjectPart(uuid);
                    if (part != null)
                    {
                        // Allow the user to dump any part (including an attachment) if they specify the UUID.
                        DumpPart(client, scene, part);
                        return;
                    }
                }
            }

            if ((uuid==UUID.Zero) && uint.TryParse(arg, out localID))
            {
                foreach (Scene scene in m_scenes)
                {
                    SceneObjectPart part = scene.GetSceneObjectPart(localID);
                    if (part != null)
                    {
                        // Allow the user to dump any part (including an attachment) if they are the owner of the attachment.
                        if (part.IsAttachment && part.OwnerID != client.AgentId && !scene.Permissions.IsGod(client.AgentId))
                            SendSystemChat(client, "That ID specifies an attachment.");
                        else
                            DumpPart(client, scene, part);
                        return;
                    }
                }
                SendSystemChat(client, "Error: Could not find an part with local ID: " + localID.ToString());
                return;
            }

            List<SceneObjectGroup> results;
            if (uuid != UUID.Zero)  // find by user
            {
                results = FindMatchingObjects(uuid.ToString(), client.AgentId);
            }
            else
            {
                string objName = string.Join(" ", args, 1, args.Length - 1);
                results = FindMatchingObjects(objName, client.AgentId);
            }

            if (results.Count < 1)
            {
                SendSystemChat(client, "No matching objects found.");
            }
            else
            {
                SendSystemChat(client, "{0} matching objects found:", results.Count);
                foreach (SceneObjectGroup group in results)
                {
                    DumpPart(client, group.Scene, group.RootPart);
                }
            }
        }

        private void NukeObject(IClientAPI client, string[] args)
        {
            if (args.Length > 1)
            {
                string arg = args[1];
                UUID uuid = UUID.Zero;
                uint localID = 0;

                if (UUID.TryParse(arg, out uuid))
                {
                    foreach (Scene scene in m_scenes)
                    {
                        SceneObjectPart part = scene.GetSceneObjectPart(uuid);
                        if (part != null)
                        {
                            if (part.IsAttachment)
                                SendSystemChat(client, "That ID specifies an attachment.");
                            else
                            {
                                SceneObjectPart rootPart = part.ParentGroup.RootPart;
                                scene.DeRezObject(client, rootPart.LocalId, rootPart.GroupID, DeRezAction.Return, UUID.Zero);
                            }
                            return;
                        }
                    }
                    SendSystemChat(client, "Error: Could not find an part with UUID: {0}", uuid.ToString());
                    return;
                }
                if (uint.TryParse(arg, out localID))
                {
                    foreach (Scene scene in m_scenes)
                    {
                        SceneObjectPart part = scene.GetSceneObjectPart(localID);
                        if (part != null)
                        {
                            if (part.IsAttachment)
                                SendSystemChat(client, "That ID specifies an attachment.");
                            else
                            {
                                SceneObjectPart rootPart = part.ParentGroup.RootPart;
                                scene.DeRezObject(client, rootPart.LocalId, rootPart.GroupID, DeRezAction.Return, UUID.Zero);
                            }
                            return;
                        }
                    }
                    SendSystemChat(client, "Error: Could not find an part with local ID: " + localID.ToString());
                    return;
                }
                // fall thru since the error at the end fits here too.
            }

            SendSystemChat(client, "Error: expected either a UUID or a local ID for an object.");
        }

        private void ShowOffsimObjects(IClientAPI client)
        {
            uint count = 0;
            foreach (Scene scene in m_scenes)
            {
                foreach (EntityBase ent in scene.Entities)
                {
                    if (ent is SceneObjectGroup)
                    {
                        SceneObjectGroup group = (SceneObjectGroup)ent;
                        if (group.IsAttachment)
                            continue;

                        Vector3 pos = group.AbsolutePosition;
                        if ((pos.X < 0) || (pos.Y < 0) || (pos.X >= Constants.RegionSize) || (pos.Y >= Constants.RegionSize))
                        {
                            count++;
                            DumpPart(client, scene, group.RootPart);
                        }
                    }
                }
            }

            SendSystemChat(client, "{0} off-sim objects found:", count);
        }

        private void DebugCrossings(IClientAPI client)
        {
            bool newValue = !client.DebugCrossings;
            client.DebugCrossings = newValue;
            SendSystemChat(client, "Crossing debug messages are now: {0}", newValue ? "enabled" : "disabled");
        }

        private void ShowUpdates(IClientAPI client, string[] args)
        {
            string[] inArgs = { String.Empty, args[2] };
            foreach (Scene scene in m_scenes)
            {
                string output = scene.GetTopUpdatesOutput(inArgs);
                SendSystemChat(client, "{0}", output);
            }
            
        }

        private void ShowNeighborsRange(IClientAPI client, bool updated)
        {
            foreach (Scene scene in m_scenes)
            {
                SendSystemChat(client, "Neighbors range from {0} is {1}{2}.",
                    scene.RegionInfo.RegionName, updated?"now ":"", client.NeighborsRange);
            }
        }

        private bool NeighborsRange(IClientAPI client, string arg)
        {
            foreach (Scene scene in m_scenes)
            {
                try
                {
                    uint range = Convert.ToUInt32(arg);
                    if ((range == 1) || (range == 2))
                    {
                        client.NeighborsRange = range;
                        return true;
                    }
                }
                catch (Exception) {
                    SendClientChat(client, "Expected a neighbors range of 1 or 2.");
                }
            }
            return false;   // if we get here, it wasn't updated.
        }

        private async Task HandleChatCommand(IClientAPI client, OSChatMessage c, string[] args)
        {
            SendClientChat(client, "{0}", string.Join(" ",args));
            switch (args[0].ToLowerInvariant())
            {
                case "/!find":
                    FindObjects(client, args);
                    break;

                case "/!nuke":
                    NukeObject(client, args);
                    break;

                case "/!show":
                    if (args.Length > 1)
                    {
                        if ((args.Length > 2) && (args[1] == "updates"))
                        {
                            ShowUpdates(client, args);
                        }
                        else
                        if ((args[1] == "offsim") || (args[1] == "off-sim"))
                        {
                            ShowOffsimObjects(client);
                        }
                    }
                    break;

                case "/!debug":
                    if (args.Length > 1)
                    {
                        if ((args[1] == "crossings") || (args[1] == "cross"))
                        {
                            DebugCrossings(client);
                            return;
                        }
                    }
                    SendSystemChat(client, "Region chat command was not recognized. Did you intend? /!debug crossings");
                    break;

                case "/!neighbor":  // lets allow some variations on the spelling etc. for 'muricans :p
                case "/!neighbors":
                case "/!neighbour":
                case "/!neighbours":
                    if ((args.Length > 1) && ((args[1] == "range") || (args[1] == "show")))
                    {
                        if (args.Length > 2)
                        {
                            if (NeighborsRange(client, args[2]))    // if changed
                            {
                                if ((client.Scene as Scene).TryGetAvatar(c.SenderUUID, out ScenePresence avatar))
                                {
                                    await avatar.UpdateForDrawDistanceChange();   // update the visible neighbors
                                }
                                ShowNeighborsRange(client, true);
                            }
                            break;
                        }
                    }
                    // else show the current value
                    ShowNeighborsRange(client, false);
                    break;

                default:
                    SendSystemChat(client, "Region chat command was not recognized.");
                    break;
            }
        }
    }
}
