using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using LibreMetaverse;
using Halcyon.Framework;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>What a request to start or stop an object animation came to.</summary>
    public enum ObjectAnimationResult
    {
        Started,
        Stopped,
        /// <summary>Already running: nothing changed (not a restart).</summary>
        AlreadyRunning,
        /// <summary>Stop of one that was not running: nothing changed.</summary>
        NotRunning,
        /// <summary>The object is not an animated mesh object (or the region does none): nothing changed.</summary>
        NotAnimated,
        TooManyOnPrim,
        TooManyObjects,
        TooManyAttachments,
        /// <summary>The object is worn, and its wearer is not in the region (an attachment's limits are the wearer's, so there is nothing to count them against): nothing started.</summary>
        WearerNotPresent,
    }

    /// <summary>
    /// The region's animated object animations (handoff brief 15 session 2): the start and stop the LSL functions make, the limits that bound them, and the <c>ObjectAnimation</c> messages
    /// that tell observers. The state is on each prim (<see cref="PartObjectAnimations"/>); this holds what is shared: which prims have any (so a region-wide limit and the sending need no
    /// scan of the scene) and which changed since the last send.
    /// </summary>
    /// <remarks>
    /// <b>Counting.</b> The prims that have an animation running are kept with the group each is counted under, and a count of those prims for each group, so "does this object run
    /// anything" and "how many objects run something" cost the same whatever number of prims the region has (the limit may be set to 100000). What is kept is kept true by
    /// <see cref="Reconcile"/>, which the places that change a linkset call (link, unlink, delete, restore after a failed take) and by <see cref="ClearGroup"/> (the mark taken off): a prim
    /// that is not part of an animated object any more is stopped and its viewers are told, and one whose group is deleted is not counted. Once an interval the send also finds
    /// any that a path missed.
    /// <b>Sending.</b> A change marks its prim; at most once every <see cref="AnimatedObjectSettings.UpdateIntervalMs"/> (from the frame loop) the marked prims are put in the queue of each viewer
    /// that has been sent them, and each viewer is sent the prims at the head of its queue, up to <see cref="AnimatedObjectSettings.MaxMessagesPerViewerPerInterval"/>: the whole current list of the
    /// prim, as it is when its turn comes, so a change made while it waited is what is sent, and a prim that is changed again while it is queued keeps its place and is sent once. The queue is
    /// first in, first out, so a prim that changes every interval cannot keep the others waiting, and it holds each prim at most once, so it is bounded by the prims the viewer has been sent
    /// (a viewer that leaves, a prim that is deleted or that the viewer no longer has, leave it). Changes inside an interval are merged, so a script that starts and stops an animation in a
    /// loop costs each observer at most one message for its prim an interval, whatever its rate; and an object that is not in a viewer's view is not sent to it. A viewer that is sent a prim
    /// for the first time is also sent its list, by <see cref="SceneObjectPart.SendObjectAnimationsTo"/>, from the scene view (a message for each prim it is sent anyway, and not part of the
    /// budget), so a viewer that arrives, or turns towards the object, sees it as it is.
    /// </remarks>
    public sealed class ObjectAnimationService
    {
        private readonly Scene m_scene;
        private readonly object m_lock = new object();
        // The prims with a list that is not empty, each with the group it is counted under; and, for each such group, how many of its prims are in the first.
        private readonly Dictionary<SceneObjectPart, SceneObjectGroup> m_running = new Dictionary<SceneObjectPart, SceneObjectGroup>();
        private readonly Dictionary<SceneObjectGroup, int> m_runningPrimsOfGroup = new Dictionary<SceneObjectGroup, int>();
        private readonly HashSet<SceneObjectPart> m_dirty = new HashSet<SceneObjectPart>();

        private sealed class ViewerQueue
        {
            public readonly Queue<SceneObjectPart> Order = new Queue<SceneObjectPart>();
            public readonly HashSet<SceneObjectPart> Members = new HashSet<SceneObjectPart>();
        }

        private readonly object m_queueLock = new object();
        private readonly Dictionary<UUID, ViewerQueue> m_queues = new Dictionary<UUID, ViewerQueue>();
        private long m_lastFlush;
        private long m_messagesSent;

        public ObjectAnimationService(Scene scene, AnimatedObjectSettings settings)
        {
            m_scene = scene;
            Settings = settings;
        }

        public AnimatedObjectSettings Settings { get; }

        /// <summary>How many <c>ObjectAnimation</c> messages the region has sent, to all viewers (for tests and statistics).</summary>
        public long MessagesSent
        {
            get { return Interlocked.Read(ref m_messagesSent); }
        }

        /// <summary>How many prims are waiting to be told to a viewer, over all viewers (what the per-viewer budget has not yet sent).</summary>
        public int QueuedForViewers
        {
            get
            {
                lock (m_queueLock)
                    return m_queues.Values.Sum(q => q.Order.Count);
            }
        }

        /// <summary>How many animated objects have an animation running now.</summary>
        public int RunningObjectCount
        {
            get
            {
                lock (m_lock)
                    return m_runningPrimsOfGroup.Count;
            }
        }

        /// <summary>True when the prim's linkset is an animated mesh object in a region that does animated mesh.</summary>
        public bool IsAnimated(SceneObjectPart part)
        {
            return Settings.Enabled && part != null && part.ParentGroup != null && !part.ParentGroup.IsDeleted && part.ParentGroup.RootPart.Shape.AnimatedMeshEnabled;
        }

        public ObjectAnimationResult Start(SceneObjectPart part, UUID animationId)
        {
            if (!IsAnimated(part))
                return ObjectAnimationResult.NotAnimated;

            lock (m_lock)
            {
                // Again, now that nothing else changes the lists: the mark can be taken off (and the group's lists cleared) between the check above and the lock, and a list started
                // on an object that is no longer animated would be left behind, counted and never sent.
                if (!IsAnimated(part))
                    return ObjectAnimationResult.NotAnimated;

                PartObjectAnimations animations = part.GetOrCreateObjectAnimations();
                if (animations.Contains(animationId))
                    return ObjectAnimationResult.AlreadyRunning;

                SceneObjectGroup group = part.ParentGroup;
                // The first animation of this object: the limit that counts objects (the group is not counted yet, so the count is of the others).
                if (!m_runningPrimsOfGroup.ContainsKey(group) && m_runningPrimsOfGroup.Count >= Settings.MaxRunningObjects)
                    return ObjectAnimationResult.TooManyObjects;

                if (group.IsAttachment)
                {
                    ObjectAnimationResult worn = CheckAttachmentLimit(group);
                    if (worn != ObjectAnimationResult.Started)
                        return worn;
                }

                if (!animations.TryStart(animationId, Settings.MaxAnimationsPerPrim, out bool full))
                    return full ? ObjectAnimationResult.TooManyOnPrim : ObjectAnimationResult.AlreadyRunning;

                Track(part, group);
                m_dirty.Add(part);
                return ObjectAnimationResult.Started;
            }
        }

        public ObjectAnimationResult Stop(SceneObjectPart part, UUID animationId)
        {
            if (!IsAnimated(part))
                return ObjectAnimationResult.NotAnimated;

            lock (m_lock)
            {
                PartObjectAnimations animations = part.ObjectAnimationsOrNull;
                if (animations == null || !animations.Stop(animationId))
                    return ObjectAnimationResult.NotRunning;

                if (animations.Count == 0)
                    Untrack(part);
                m_dirty.Add(part);
                return ObjectAnimationResult.Stopped;
            }
        }

        /// <summary>
        /// Stops every animation of every prim of the group, and tells observers: the object stopped being animated, or was deleted. (A deleted object needs no message: its viewers are told it is gone.)
        /// </summary>
        public void ClearGroup(SceneObjectGroup group, bool tellViewers)
        {
            // (The group's parts are read before this class's lock is taken: the group has locks of its own.)
            IReadOnlyCollection<SceneObjectPart> parts = group.GetParts();
            lock (m_lock)
            {
                foreach (SceneObjectPart part in parts)
                {
                    PartObjectAnimations animations = part.ObjectAnimationsOrNull;
                    if (animations != null && animations.Clear())
                    {
                        Untrack(part);
                        if (tellViewers)
                            m_dirty.Add(part);
                    }
                }
            }
        }

        /// <summary>
        /// Makes what is kept about the group's prims true after the group changed: prims were linked into it or unlinked from it, it was deleted, or a take of it failed and it is back. A prim
        /// that is not part of an animated object (its root is not marked, or it is a root alone with no mark) stops what it runs and its viewers are told it runs nothing; a prim of a deleted
        /// group is no longer counted (its list is left, for a take that is undone); a prim that runs something in a live animated object is counted under the group it is in now.
        /// </summary>
        public void Reconcile(SceneObjectGroup group)
        {
            if (group == null)
                return;

            // (Read before this class's lock is taken, as in ClearGroup.)
            IReadOnlyCollection<SceneObjectPart> parts = group.GetParts();
            lock (m_lock)
            {
                foreach (SceneObjectPart part in parts)
                    ReconcilePart(part);
            }
        }

        // Inside the lock.
        private void ReconcilePart(SceneObjectPart part)
        {
            PartObjectAnimations animations = part.ObjectAnimationsOrNull;
            SceneObjectGroup group = part.ParentGroup;
            if (animations == null || animations.Count == 0 || group == null || group.IsDeleted)
            {
                Untrack(part);
                return;
            }

            if (!IsAnimated(part))
            {
                animations.Clear();
                Untrack(part);
                m_dirty.Add(part);
                return;
            }

            Track(part, group);
        }

        // Inside the lock.
        private void Track(SceneObjectPart part, SceneObjectGroup group)
        {
            if (m_running.TryGetValue(part, out SceneObjectGroup counted))
            {
                if (counted == group)
                    return;
                Untrack(part);
            }

            m_running[part] = group;
            m_runningPrimsOfGroup.TryGetValue(group, out int prims);
            m_runningPrimsOfGroup[group] = prims + 1;
        }

        // Inside the lock.
        private void Untrack(SceneObjectPart part)
        {
            if (!m_running.Remove(part, out SceneObjectGroup counted))
                return;

            if (m_runningPrimsOfGroup.TryGetValue(counted, out int prims))
            {
                if (prims <= 1)
                    m_runningPrimsOfGroup.Remove(counted);
                else
                    m_runningPrimsOfGroup[counted] = prims - 1;
            }
        }

        // Inside the lock. The safety net: a prim counted under a group that is deleted or that it has left, or no longer part of an animated object, whichever path missed it.
        private void SweepStale()
        {
            List<SceneObjectPart> stale = null;
            foreach (KeyValuePair<SceneObjectPart, SceneObjectGroup> counted in m_running)
            {
                SceneObjectPart part = counted.Key;
                if (counted.Value.IsDeleted || part.ParentGroup != counted.Value || !IsAnimated(part))
                    (stale ?? (stale = new List<SceneObjectPart>())).Add(part);
            }

            if (stale != null)
            {
                foreach (SceneObjectPart part in stale)
                    ReconcilePart(part);
            }
        }

        /// <summary>
        /// Called every frame by the region; sends what changed once the interval since the last send has passed.
        /// </summary>
        public void OnFrame()
        {
            long now = Environment.TickCount64;
            if (now - m_lastFlush < Settings.UpdateIntervalMs)
                return;

            m_lastFlush = now;
            Flush();
        }

        /// <summary>
        /// One interval's send, now whatever the interval: the prims that changed since the last one are queued for each viewer that has been sent them, and each viewer is sent the
        /// prims at the head of its queue, no more than <see cref="AnimatedObjectSettings.MaxMessagesPerViewerPerInterval"/> of them.
        /// </summary>
        public void Flush()
        {
            SceneObjectPart[] dirty;
            lock (m_lock)
            {
                if (m_running.Count > 0)
                    SweepStale();
                dirty = m_dirty.Where(p => p.ParentGroup != null && !p.ParentGroup.IsDeleted).ToArray();
                m_dirty.Clear();
            }

            lock (m_queueLock)
            {
                if (dirty.Length == 0 && m_queues.Count == 0)
                    return;
            }

            List<ScenePresence> presences = m_scene.GetScenePresences();
            List<KeyValuePair<ScenePresence, List<SceneObjectPart>>> toSend = new List<KeyValuePair<ScenePresence, List<SceneObjectPart>>>();
            lock (m_queueLock)
            {
                // A viewer that is gone (or on its way out) takes its queue with it.
                HashSet<UUID> present = new HashSet<UUID>();
                foreach (ScenePresence presence in presences)
                {
                    if (!presence.IsDeleted && !presence.IsInTransit && presence.SceneView != null)
                        present.Add(presence.UUID);
                }
                foreach (UUID gone in m_queues.Keys.Where(id => !present.Contains(id)).ToList())
                    m_queues.Remove(gone);

                int budget = Settings.MaxMessagesPerViewerPerInterval;
                foreach (ScenePresence presence in presences)
                {
                    if (!present.Contains(presence.UUID))
                        continue;

                    m_queues.TryGetValue(presence.UUID, out ViewerQueue queue);
                    foreach (SceneObjectPart part in dirty)
                    {
                        if (!presence.SceneView.HasSentPart(part.LocalId))
                            continue;
                        if (queue == null)
                            m_queues[presence.UUID] = queue = new ViewerQueue();
                        if (queue.Members.Add(part))
                            queue.Order.Enqueue(part);
                    }

                    if (queue == null)
                        continue;

                    List<SceneObjectPart> batch = new List<SceneObjectPart>();
                    while (batch.Count < budget && queue.Order.Count > 0)
                    {
                        SceneObjectPart part = queue.Order.Dequeue();
                        queue.Members.Remove(part);
                        // The prim may have gone, or the viewer lost it, while it waited; neither costs a message.
                        if (part.ParentGroup == null || part.ParentGroup.IsDeleted || !presence.SceneView.HasSentPart(part.LocalId))
                            continue;
                        batch.Add(part);
                    }

                    if (queue.Order.Count == 0)
                        m_queues.Remove(presence.UUID);
                    if (batch.Count > 0)
                        toSend.Add(new KeyValuePair<ScenePresence, List<SceneObjectPart>>(presence, batch));
                }
            }

            foreach (KeyValuePair<ScenePresence, List<SceneObjectPart>> send in toSend)
            {
                foreach (SceneObjectPart part in send.Value)
                {
                    // Its list as it is now: what changed while it waited is what is sent.
                    part.SendObjectAnimationsTo(send.Key.ControllingClient);
                    Interlocked.Increment(ref m_messagesSent);
                }
            }
        }

        /// <summary>
        /// The animation a script means by a name, for starting: an animation in the prim's own inventory, else one of the viewer's built-in animations by name (the viewer's keyword file
        /// says "inventory or built-in"; the wiki says inventory). Never a key: an animation cannot be started by an id a script was handed. Zero when there is none.
        /// </summary>
        public UUID ResolveToStart(SceneObjectPart part, string name)
        {
            UUID id = InventoryAnimation(part, name);
            return id != UUID.Zero ? id : BuiltInAnimation(name);
        }

        /// <summary>The animation a script means by a name or key, for stopping: as <see cref="ResolveToStart"/>, or a key (any key: stopping one that is not running changes nothing).</summary>
        public UUID ResolveToStop(SceneObjectPart part, string name)
        {
            UUID id = ResolveToStart(part, name);
            if (id == UUID.Zero)
                UUID.TryParse(name, out id);
            return id;
        }

        /// <summary>
        /// The names a script is told for the prim's running animations: the name of the animation in the prim's inventory, else the built-in animation's name, else the key as a string
        /// (the wiki: "If an animation can't be found, the key is returned instead").
        /// </summary>
        public List<string> NamesOf(SceneObjectPart part)
        {
            List<string> names = new List<string>();
            foreach (PartObjectAnimations.Running running in part.GetObjectAnimations())
            {
                string name = null;
                lock (part.TaskInventory)
                {
                    foreach (TaskInventoryItem item in part.TaskInventory.Values)
                    {
                        if (item.AssetID == running.AnimationId && item.Type == (int)AssetType.Animation)
                        {
                            name = item.Name;
                            break;
                        }
                    }
                }
                if (name == null)
                    AnimationSet.Animations.AnimsNames.TryGetValue(running.AnimationId, out name);
                names.Add(name ?? running.AnimationId.ToString());
            }
            return names;
        }

        private static UUID InventoryAnimation(SceneObjectPart part, string name)
        {
            lock (part.TaskInventory)
            {
                foreach (TaskInventoryItem item in part.TaskInventory.Values)
                {
                    // An item of another type with the name does not hide an animation that has it, further on, or the built-in one after them.
                    if (item.Name == name && item.Type == (int)AssetType.Animation)
                        return item.AssetID;
                }
            }
            return UUID.Zero;
        }

        private static UUID BuiltInAnimation(string name)
        {
            foreach (KeyValuePair<string, UUID> known in AnimationSet.Animations.AnimsUUID)
            {
                if (string.Equals(known.Key, name, StringComparison.OrdinalIgnoreCase))
                    return known.Value;
            }
            return UUID.Zero;
        }

        /// <summary>
        /// The limit on animated objects an avatar wears, for an attachment that is starting an animation: the wearer's animated attachments that were attached before this one are within
        /// it first, so an animated object attached beyond the limit is refused its animation and not its attach (taking one off makes room, by being earlier in the list no more).
        /// <see cref="ObjectAnimationResult.Started"/> here means "within the limit".
        /// </summary>
        private ObjectAnimationResult CheckAttachmentLimit(SceneObjectGroup group)
        {
            ScenePresence wearer = m_scene.GetScenePresence(group.OwnerID);
            if (wearer == null)
                return ObjectAnimationResult.WearerNotPresent;

            int before = 0;
            foreach (SceneObjectGroup worn in wearer.GetAttachments())
            {
                if (worn == group)
                    break;
                if (worn.RootPart != null && worn.RootPart.Shape.AnimatedMeshEnabled)
                    before++;
            }

            return before >= Settings.MaxAgentAttachments ? ObjectAnimationResult.TooManyAttachments : ObjectAnimationResult.Started;
        }
    }
}
