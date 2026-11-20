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
    }

    /// <summary>
    /// The region's animated object animations (handoff brief 15 session 2): the start and stop the LSL functions make, the limits that bound them, and the <c>ObjectAnimation</c> messages
    /// that tell observers. The state is on each prim (<see cref="PartObjectAnimations"/>); this holds what is shared: which prims have any (so a region-wide limit and the sending need no
    /// scan of the scene) and which changed since the last send.
    /// </summary>
    /// <remarks>
    /// <b>Sending.</b> A change marks its prim; at most once every <see cref="AnimatedObjectSettings.UpdateIntervalMs"/> (from the frame loop) each marked prim's whole current list is sent once
    /// to every viewer that has been sent the prim. Changes inside the interval are merged, so a script that starts and stops an animation in a loop sends nothing more than one message per prim per
    /// interval to each observer, whatever its rate; and an object that is not in a viewer's view is not sent to it. A viewer that is sent a prim for the first time is also sent its list, by
    /// <see cref="SceneObjectPart.SendObjectAnimationsTo"/>, from the scene view, so a viewer that arrives, or turns towards the object, sees it as it is.
    /// </remarks>
    public sealed class ObjectAnimationService
    {
        private readonly Scene m_scene;
        private readonly object m_lock = new object();
        private readonly HashSet<SceneObjectPart> m_running = new HashSet<SceneObjectPart>();
        private readonly HashSet<SceneObjectPart> m_dirty = new HashSet<SceneObjectPart>();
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

        /// <summary>How many animated objects have an animation running now.</summary>
        public int RunningObjectCount
        {
            get
            {
                lock (m_lock)
                    return CountRunningGroups(null);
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
                PartObjectAnimations animations = part.GetOrCreateObjectAnimations();
                if (animations.Contains(animationId))
                    return ObjectAnimationResult.AlreadyRunning;

                SceneObjectGroup group = part.ParentGroup;
                if (!HasRunning(group))
                {
                    // The first animation of this object: the limits that count objects.
                    if (CountRunningGroups(group) >= Settings.MaxRunningObjects)
                        return ObjectAnimationResult.TooManyObjects;
                    if (group.IsAttachment && AttachmentsRunning(group) >= Settings.MaxAgentAttachments)
                        return ObjectAnimationResult.TooManyAttachments;
                }

                if (!animations.TryStart(animationId, Settings.MaxAnimationsPerPrim, out bool full))
                    return full ? ObjectAnimationResult.TooManyOnPrim : ObjectAnimationResult.AlreadyRunning;

                m_running.Add(part);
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
                    m_running.Remove(part);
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
                        m_running.Remove(part);
                        if (tellViewers)
                            m_dirty.Add(part);
                    }
                }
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

        /// <summary>Sends now every prim whose animations changed since the last send, whatever the interval.</summary>
        public void Flush()
        {
            SceneObjectPart[] dirty;
            lock (m_lock)
            {
                if (m_dirty.Count == 0 && m_running.Count == 0)
                    return;
                m_running.RemoveWhere(p => p.ParentGroup == null || p.ParentGroup.IsDeleted);
                dirty = m_dirty.Where(p => p.ParentGroup != null && !p.ParentGroup.IsDeleted).ToArray();
                m_dirty.Clear();
            }

            if (dirty.Length == 0)
                return;

            List<ScenePresence> presences = m_scene.GetScenePresences();
            foreach (SceneObjectPart part in dirty)
            {
                foreach (ScenePresence presence in presences)
                {
                    if (presence.IsDeleted || presence.IsInTransit || presence.SceneView == null)
                        continue;
                    if (!presence.SceneView.HasSentPart(part.LocalId))
                        continue;

                    part.SendObjectAnimationsTo(presence.ControllingClient);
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
                    if (item.Name == name)
                        return item.Type == (int)AssetType.Animation ? item.AssetID : UUID.Zero;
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

        private bool HasRunning(SceneObjectGroup group)
        {
            return m_running.Any(p => p.ParentGroup == group);
        }

        private int CountRunningGroups(SceneObjectGroup except)
        {
            return m_running.Where(p => p.ParentGroup != null && !p.ParentGroup.IsDeleted && p.ParentGroup != except).Select(p => p.ParentGroup).Distinct().Count();
        }

        private int AttachmentsRunning(SceneObjectGroup group)
        {
            ScenePresence wearer = m_scene.GetScenePresence(group.OwnerID);
            if (wearer == null)
                return 0;

            return wearer.GetAttachments().Count(a => a != group && HasRunning(a));
        }
    }
}
