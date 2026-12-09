// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Reflection;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using log4net;

namespace Halcyon.Region.CoreModules.Avatar.GameControl
{
    /// <summary>
    /// The region's game-controller input (handoff brief 123 item B8, ADR scripting/0009 points 2, 3, 4, 5 and 8). Every 10.1 region advertises the simulator feature <c>GameControlEnabled</c>, so a viewer
    /// that supports it sends its <c>GameControlData</c> to the region it is in. The module listens to each client, keeps the latest state of each avatar, and posts <c>game_control</c> to the scripts that hold
    /// <c>PERMISSION_GAME_CONTROL</c> from that avatar, when something changed (the mode included) and not for a resend. The state takes the movement keys' path at a crossing (ADR scripting/0009 point 7):
    /// a presence routes it (<see cref="ScenePresence.GameControlRoute"/>): a root takes it, an avatar in transit keeps it without posting it, a child whose forwarding window is open keeps it and offers it to the
    /// window, and anything else drops it. The one place a state is taken as if the viewer sent it is <see cref="ApplyAsFromViewer"/>, for the viewer's own message and for one a region forwarded.
    /// </summary>
    public class GameControlModule : INonSharedRegionModule, IGameControlModule
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary><c>PERMISSION_GAME_CONTROL</c>.</summary>
        public const int PermissionGameControl = 0x100000;

        /// <summary>A message not 1 to 127 ahead of the last accepted one is late, until this long has passed with no accepted message: then any number is taken, so a burst of loss cannot lock an avatar out.</summary>
        public const long LateRuleMilliseconds = 1000;

        private sealed class AvatarState
        {
            /// <summary>The last state this region accepted, whether it posted it or only kept it (the Packet rule is checked against it).</summary>
            public GameControlState Latest;

            /// <summary>The last state this region took as the avatar's own and posted: what a change is judged against. Null until the region has taken one (a region that only keeps and forwards never has).</summary>
            public GameControlState Posted;

            public long AcceptedAt;
        }

        /// <summary>A post that waits for its turn: the state as it was read under the module's lock, and who it is for.</summary>
        private sealed class PendingPost
        {
            public GameControlState State;
            public List<KeyValuePair<UUID, UUID>> Holders;
        }

        /// <summary>The posts of one avatar, in the order their states were read. Whoever finds no one delivering takes the turn and delivers what is queued, so a state is never delivered after a newer one (ADR scripting/0009 point 4).</summary>
        private sealed class PostQueue
        {
            public readonly Queue<PendingPost> Items = new Queue<PendingPost>();
        }

        /// <summary>How long a registered script may be missing from the scene (its object is crossing, or a take that is undone) before the registration is dropped: the object comes back without its script being loaded again, so it is not forgotten at the first look.</summary>
        public const long AbsentLimitMilliseconds = 10 * 60 * 1000;

        private readonly object m_lock = new object();
        private readonly Dictionary<UUID, PostQueue> m_postQueues = new Dictionary<UUID, PostQueue>();
        private readonly Dictionary<KeyValuePair<UUID, UUID>, long> m_absentSince = new Dictionary<KeyValuePair<UUID, UUID>, long>();
        private readonly Dictionary<UUID, AvatarState> m_states = new Dictionary<UUID, AvatarState>();
        private readonly Dictionary<UUID, List<KeyValuePair<UUID, UUID>>> m_holders = new Dictionary<UUID, List<KeyValuePair<UUID, UUID>>>();
        private readonly Dictionary<UUID, IClientAPI> m_listening = new Dictionary<UUID, IClientAPI>();
        private Scene m_scene;

        /// <summary>The clock for the late-arrival rule, in milliseconds. A test sets it.</summary>
        public Func<long> Clock { get; set; } = () => Environment.TickCount64;

        public string Name { get { return "GameControlModule"; } }

        public Type ReplaceableInterface { get { return null; } }

        public void Initialize(IConfigSource source) { }

        public void AddRegion(Scene scene)
        {
            m_scene = scene;
            scene.RegisterModuleInterface<IGameControlModule>(this);
        }

        public void RegionLoaded(Scene scene)
        {
            // No operator setting (ADR 0047 point 4: nothing a minor adds needs one): the region's start is the setting. The shared simulator features module keeps one map for every region of the process.
            scene.RequestModuleInterface<ISimulatorFeaturesModule>()?.AddFeature("GameControlEnabled", OSD.FromBoolean(true));
            scene.EventManager.OnNewClient += OnNewClient;
            scene.EventManager.OnClientClosed += OnClientClosed;
        }

        public void RemoveRegion(Scene scene)
        {
            scene.EventManager.OnNewClient -= OnNewClient;
            scene.EventManager.OnClientClosed -= OnClientClosed;
            scene.UnregisterModuleInterface<IGameControlModule>(this);

            lock (m_lock)
            {
                foreach (IClientAPI client in m_listening.Values)
                    client.OnGameControlData -= OnGameControlData;
                m_listening.Clear();
                m_states.Clear();
                m_holders.Clear();
                m_postQueues.Clear();
                m_absentSince.Clear();
            }
        }

        public void Close() { }

        // ---------------------------------------------------------------- the clients

        private void OnNewClient(IClientAPI client)
        {
            lock (m_lock)
            {
                if (m_listening.TryGetValue(client.AgentId, out IClientAPI before))
                    before.OnGameControlData -= OnGameControlData;
                client.OnGameControlData -= OnGameControlData;   // one subscription for each client, whatever raised the event
                client.OnGameControlData += OnGameControlData;
                m_listening[client.AgentId] = client;
            }
        }

        private void OnClientClosed(UUID agentId, Scene scene)
        {
            lock (m_lock)
            {
                if (m_listening.TryGetValue(agentId, out IClientAPI client))
                    client.OnGameControlData -= OnGameControlData;
                m_listening.Remove(agentId);
                m_states.Remove(agentId);   // the holders stay: the avatar may come back, and the script's own record says whether it still holds the permission
            }
        }

        private void OnGameControlData(IClientAPI client, GameControlState state)
        {
            Scene scene = m_scene;
            ScenePresence presence = scene?.GetScenePresence(client.AgentId);
            if (presence == null || presence.IsDeleted)
                return;

            // The viewer's own message is here: whatever the region it left forwards after this is older (ADR scripting/0009 point 7.7), as for an AgentUpdate. A held avatar takes no input of its own.
            GameControlRoute route = presence.GameControlRoute;
            if (!presence.IsHeld)
                presence.NoteDirectGameControl();

            switch (route)
            {
                case GameControlRoute.Take:
                    ApplyAsFromViewer(client.AgentId, state);
                    break;
                case GameControlRoute.Keep:
                    Keep(client.AgentId, state);   // in transit: kept for the window to offer, posted by nobody (7.1, 7.5)
                    break;
                case GameControlRoute.Forward:
                    if (Keep(client.AgentId, state))
                        presence.OfferGameControlToRegionEntered(state);
                    break;
            }
        }

        // ---------------------------------------------------------------- the state

        /// <summary>
        /// Takes <paramref name="state"/> as the viewer's own message for <paramref name="agent"/>: drops a late arrival by its Packet number, keeps the state, and posts the event when something changed. This is
        /// the one place a state is taken, so the state a region forwards to a region entered goes through here as well.
        /// </summary>
        public GameControlOutcome ApplyAsFromViewer(UUID agent, GameControlState state)
        {
            if (state == null)
                return GameControlOutcome.Late;

            long now = Clock();
            bool changed;
            bool deliver = false;
            lock (m_lock)
            {
                if (!Accepts(agent, state, now, out AvatarState known))
                    return GameControlOutcome.Late;

                // A change is judged against what the scripts were last given, not against what was kept meanwhile (in transit): a state this region never posted is news to them.
                changed = known.Posted == null || !known.Posted.SameInputAs(state);
                known.Latest = state;
                known.Posted = state;
                known.AcceptedAt = now;
                if (changed && m_holders.TryGetValue(agent, out List<KeyValuePair<UUID, UUID>> list))
                    deliver = EnqueuePost(agent, state, new List<KeyValuePair<UUID, UUID>>(list));
            }

            if (!changed)
                return GameControlOutcome.Unchanged;

            if (deliver)
                Deliver(agent);
            return GameControlOutcome.Changed;
        }

        /// <summary>The Packet rule (ADR scripting/0009 point 3): a state not 1 to 127 ahead of the last accepted one is late, unless a second has passed since one was accepted. Called with the lock held.</summary>
        private bool Accepts(UUID agent, GameControlState state, long now, out AvatarState known)
        {
            if (!m_states.TryGetValue(agent, out known))
            {
                known = new AvatarState();
                m_states[agent] = known;
            }

            if (known.Latest != null)
            {
                int ahead = (byte)(state.Packet - known.Latest.Packet);
                if ((ahead < 1 || ahead > 127) && now - known.AcceptedAt < LateRuleMilliseconds)
                    return false;
            }
            return true;
        }

        public bool Keep(UUID agent, GameControlState state)
        {
            if (state == null)
                return false;

            long now = Clock();
            lock (m_lock)
            {
                if (!Accepts(agent, state, now, out AvatarState known))
                    return false;
                known.Latest = state;
                known.AcceptedAt = now;
                return true;
            }
        }

        public void ResumeAfterTransit(UUID agent)
        {
            bool deliver = false;
            lock (m_lock)
            {
                if (!m_states.TryGetValue(agent, out AvatarState known) || known.Latest == null || (known.Posted != null && known.Posted.SameInputAs(known.Latest)))
                    return;   // nothing was kept that the scripts have not had; a first state that was only kept counts as a change, as the first state of an avatar always does
                GameControlState state = known.Latest;
                known.Posted = state;
                if (m_holders.TryGetValue(agent, out List<KeyValuePair<UUID, UUID>> list))
                    deliver = EnqueuePost(agent, state, new List<KeyValuePair<UUID, UUID>>(list));
            }

            if (deliver)
                Deliver(agent);
        }

        public void DropState(UUID agent)
        {
            lock (m_lock)
                m_states.Remove(agent);
        }

        /// <summary>
        /// Queues a post for the avatar, called with the lock held by the code that read the state, so the queue is in the order of the states. True when no one is delivering for the avatar: the caller
        /// takes the turn (<see cref="Deliver"/>) once it has left the lock. False when another call is delivering: it delivers this one after the one in its hands, so a state read earlier never arrives
        /// after one read later, whichever thread gets to the engine first (the viewer's thread, the thread of a crossing, the thread that loads a script).
        /// </summary>
        private bool EnqueuePost(UUID agent, GameControlState state, List<KeyValuePair<UUID, UUID>> holders)
        {
            bool first = false;
            if (!m_postQueues.TryGetValue(agent, out PostQueue queue))
            {
                m_postQueues[agent] = queue = new PostQueue();
                first = true;
            }
            queue.Items.Enqueue(new PendingPost { State = state, Holders = holders });
            return first;
        }

        private void Deliver(UUID agent)
        {
            try
            {
                while (true)
                {
                    PendingPost next;
                    lock (m_lock)
                    {
                        if (!m_postQueues.TryGetValue(agent, out PostQueue queue) || queue.Items.Count == 0)
                        {
                            m_postQueues.Remove(agent);
                            return;
                        }
                        next = queue.Items.Dequeue();
                    }
                    Post(agent, next.State, next.Holders);
                }
            }
            catch
            {
                lock (m_lock)
                    m_postQueues.Remove(agent);   // the next post starts a queue of its own: nobody is left waiting for a turn that will not come
                throw;
            }
        }

        private void Post(UUID agent, GameControlState state, List<KeyValuePair<UUID, UUID>> holders)
        {
            Scene scene = m_scene;
            IScriptModule engine = scene?.RequestModuleInterface<IScriptModule>();
            if (engine == null)
                return;

            List<KeyValuePair<UUID, UUID>> gone = null;
            GameControlPost post = null;
            long now = Clock();
            foreach (KeyValuePair<UUID, UUID> holder in holders)
            {
                HolderState holds = StillHolds(scene, agent, holder.Key, holder.Value, now);
                if (holds == HolderState.Absent)
                    continue;   // the part is not in the scene now (its object is crossing, a take is undone): it is looked for again at the next state
                if (holds == HolderState.Lost)
                {
                    (gone ?? (gone = new List<KeyValuePair<UUID, UUID>>())).Add(holder);
                    continue;
                }

                if (post == null)
                    post = Build(agent, state);
                try
                {
                    engine.PostGameControl(holder.Value, post);
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[GAMECONTROL]: posting to script {0} failed: {1}", holder.Value, e.Message);
                }
            }

            if (gone != null)
                Forget(agent, gone);
        }

        private static GameControlPost Build(UUID agent, GameControlState state)
        {
            float[] axes = new float[GameControlState.AxisCount];
            for (int i = 0; i < axes.Length; i++)
                axes[i] = GameControlState.AxisValue(state.Axes[i]);

            return new GameControlPost
            {
                Avatar = agent,
                ButtonLevels = unchecked((int)state.Buttons),
                Axes = axes,
                Mode = state.ActionMode,
                ModeButtons = state.ModeButtons,
                ModeAxes = state.ModeAxes,
            };
        }

        // ---------------------------------------------------------------- the holders

        private enum HolderState
        {
            /// <summary>The item says the avatar granted it the permission.</summary>
            Holds,

            /// <summary>The item is there and does not hold the permission from the avatar (revoked, granted to another, the script reset): the registration is dropped.</summary>
            Lost,

            /// <summary>The part or the item is not in the scene: the registration stays, for a while (<see cref="AbsentLimitMilliseconds"/>), and the script is not sent the event.</summary>
            Absent,
        }

        /// <summary>
        /// Whether the script's own record says the avatar granted it the permission: the registry is a list of places to look, and the item is what decides. An object that is not in the scene for the moment (it is
        /// mid-crossing, or a take that failed is being undone) comes back with its scripts and no load, so a script that cannot be found is skipped and forgotten only when it stays away.
        /// </summary>
        private HolderState StillHolds(Scene scene, UUID agent, UUID part, UUID item, long now)
        {
            KeyValuePair<UUID, UUID> key = new KeyValuePair<UUID, UUID>(part, item);
            SceneObjectPart host = scene.GetSceneObjectPart(part);
            HolderState result;
            if (host == null)
            {
                result = HolderState.Absent;
            }
            else
            {
                lock (host.TaskInventory)
                {
                    if (!host.TaskInventory.TryGetValue(item, out TaskInventoryItem record))
                        result = HolderState.Absent;
                    else
                        result = record.PermsGranter == agent && (record.PermsMask & PermissionGameControl) != 0 ? HolderState.Holds : HolderState.Lost;
                }
            }

            lock (m_lock)
            {
                if (result != HolderState.Absent)
                {
                    m_absentSince.Remove(key);
                }
                else if (!m_absentSince.TryGetValue(key, out long since))
                {
                    m_absentSince[key] = now;
                }
                else if (now - since >= AbsentLimitMilliseconds)
                {
                    m_absentSince.Remove(key);
                    result = HolderState.Lost;
                }
            }
            return result;
        }

        private void Forget(UUID agent, List<KeyValuePair<UUID, UUID>> gone)
        {
            lock (m_lock)
            {
                if (!m_holders.TryGetValue(agent, out List<KeyValuePair<UUID, UUID>> list))
                    return;
                foreach (KeyValuePair<UUID, UUID> holder in gone)
                {
                    list.Remove(holder);
                    m_absentSince.Remove(holder);
                }
                if (list.Count == 0)
                    m_holders.Remove(agent);
            }
        }

        public void NoteGrant(UUID avatar, UUID part, UUID item)
        {
            if (avatar == UUID.Zero)
                return;
            lock (m_lock)
            {
                if (!m_holders.TryGetValue(avatar, out List<KeyValuePair<UUID, UUID>> list))
                    m_holders[avatar] = list = new List<KeyValuePair<UUID, UUID>>();
                KeyValuePair<UUID, UUID> entry = new KeyValuePair<UUID, UUID>(part, item);
                if (!list.Contains(entry))
                    list.Add(entry);
            }
        }

        public void NoteScriptLoaded(UUID part, UUID item)
        {
            SceneObjectPart host = m_scene?.GetSceneObjectPart(part);
            if (host == null)
                return;
            UUID granter;
            lock (host.TaskInventory)
            {
                if (!host.TaskInventory.TryGetValue(item, out TaskInventoryItem record) || (record.PermsMask & PermissionGameControl) == 0)
                    return;
                granter = record.PermsGranter;
            }
            NoteGrant(granter, part, item);

            // One event with the region's current state (ADR scripting/0009 point 7.8): a change this region took while the script was on its way would otherwise be missed. Only when this region holds the
            // avatar's authority and has taken a state of its own for it (never one it only keeps and forwards); at worst it repeats the values the script has, and a pending event is replaced, not doubled.
            ScenePresence presence = m_scene.GetScenePresence(granter);
            if (presence == null || presence.IsDeleted || !presence.HoldsGameControlAuthority)
                return;
            bool deliver;
            lock (m_lock)
            {
                if (!m_states.TryGetValue(granter, out AvatarState known) || known.Posted == null)
                    return;
                deliver = EnqueuePost(granter, known.Latest, new List<KeyValuePair<UUID, UUID>> { new KeyValuePair<UUID, UUID>(part, item) });
            }
            if (deliver)
                Deliver(granter);
        }

        // ---------------------------------------------------------------- for tests and the next session

        /// <summary>The latest state kept for an avatar, or null when none is.</summary>
        public GameControlState LatestOf(UUID agent)
        {
            lock (m_lock)
                return m_states.TryGetValue(agent, out AvatarState known) ? known.Latest : null;
        }

        /// <summary>How many scripts are registered as holding the permission from an avatar (the ones that no longer do are dropped when an event finds them).</summary>
        public int HolderCount(UUID agent)
        {
            lock (m_lock)
                return m_holders.TryGetValue(agent, out List<KeyValuePair<UUID, UUID>> list) ? list.Count : 0;
        }
    }
}
