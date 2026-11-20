using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using LibreMetaverse;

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
            lock (m_lock)
            {
                foreach (SceneObjectPart part in group.GetParts())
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
