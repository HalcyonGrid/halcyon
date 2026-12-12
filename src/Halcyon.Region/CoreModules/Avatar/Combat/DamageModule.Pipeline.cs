// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Avatar.Combat
{
    /// <summary>
    /// The pipeline of a damage event (handoff brief 123 item B6 stage 3, ADR scripting/0010 point 7): the events for one target gather for a frame into a batch of at most <see cref="DamageRules.BatchSize"/>; the target's
    /// own scripts are asked (<c>on_damage</c>) if the region lets scripts adjust damage; the batch settles when every script posted to has finished its handler or <see cref="DamageRules.SettleMilliseconds"/> after it was
    /// posted; then each gate is asked again, the amounts are applied, <c>final_damage</c> is posted and a death runs. One batch is open for a target at a time; the others wait, at most <see cref="DamageRules.MaxWaiting"/>.
    /// Everything here runs on the region's frame, and no lock is held across a post to the script engine or a send to a viewer.
    /// </summary>
    public sealed partial class DamageModule
    {
        /// <summary>The events of one target (an avatar, or the root prim of an object): the open batch and those waiting for it. Touched only on the frame.</summary>
        private sealed class TargetQueue
        {
            public readonly Queue<(DamageEvent Event, UUID Source)> Waiting = new Queue<(DamageEvent, UUID)>();

            /// <summary>How many of the waiting events each source has (the key is what <see cref="SourceOf"/> answered when the event queued), so that one source cannot fill the queue.</summary>
            public readonly Dictionary<UUID, int> WaitingBySource = new Dictionary<UUID, int>();
            public DamageBatch Open;
            public bool IsObject;
        }

        private readonly Dictionary<UUID, TargetQueue> m_targets = new Dictionary<UUID, TargetQueue>();

        /// <summary>For tests: the batches open now (events posted to scripts that have not yet settled).</summary>
        internal int OpenBatches
        {
            get { return m_targets.Values.Count(t => t.Open != null); }
        }

        /// <summary>For tests: the events waiting for a target's open batch.</summary>
        internal int Waiting(UUID target)
        {
            return m_targets.TryGetValue(target, out TargetQueue queue) ? queue.Waiting.Count : 0;
        }

        /// <summary>Puts an event from the inbox in its target's queue; one that has no target here (another region's avatar, an object that is gone, a child agent) is not a damage event of this region.</summary>
        private void Enqueue(Scene scene, DamageEvent damage)
        {
            UUID key = damage.Target;
            if (key == UUID.Zero)
                return;

            if (damage.TargetIsObject)
            {
                SceneObjectPart part = scene.GetSceneObjectPart(key);
                if (part == null || part.ParentGroup == null || part.ParentGroup.IsDeleted || part.ParentGroup.RootPart == null)
                    return;
                key = part.ParentGroup.RootPart.UUID;
                damage.Target = key;
            }
            else
            {
                ScenePresence avatar = scene.GetScenePresence(key);
                if (avatar == null || avatar.IsChildAgent || avatar.IsInTransit)
                    return;
            }

            // What the target's own attachment or seat does to it is not queued behind the target's scripts: the scripts are not asked about it (point 7), so it has nothing to wait for, and a target that stalls its own
            // handlers cannot hold it back (review of the damage build, H2).
            if (!damage.TargetIsObject && IsOwnSource(scene, scene.GetScenePresence(key), damage))
            {
                ApplyOwnSource(scene, key, damage);
                return;
            }

            if (!m_targets.TryGetValue(key, out TargetQueue queue))
            {
                queue = new TargetQueue { IsObject = damage.TargetIsObject };
                m_targets[key] = queue;
            }

            // With no batch open the first of them form one in this frame: the room for those is not counted as waiting.
            int room = DamageRules.MaxWaiting + (queue.Open == null ? DamageRules.BatchSize : 0);
            UUID source = SourceOf(scene, damage);
            queue.WaitingBySource.TryGetValue(source, out int held);
            if (queue.Waiting.Count >= room || held >= DamageRules.MaxWaitingPerSource)
            {
                scene.StatsReporter?.Measurements.DamageDropped(DamageDropReason.WaitingFull);
                return;
            }

            queue.WaitingBySource[source] = held + 1;
            queue.Waiting.Enqueue((damage, source));
        }

        /// <summary>The next waiting event of a queue, and the source's share of the queue freed.</summary>
        private static DamageEvent TakeWaiting(TargetQueue queue)
        {
            (DamageEvent damage, UUID source) = queue.Waiting.Dequeue();
            if (queue.WaitingBySource.TryGetValue(source, out int held))
            {
                if (held <= 1)
                    queue.WaitingBySource.Remove(source);
                else
                    queue.WaitingBySource[source] = held - 1;
            }

            return damage;
        }

        private void RunTargets(Scene scene, long now)
        {
            if (m_targets.Count == 0)
                return;

            foreach (UUID key in m_targets.Keys.ToArray())
            {
                TargetQueue queue = m_targets[key];
                try
                {
                    RunTarget(scene, key, queue, now);
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    m_log.ErrorFormat("[DAMAGE]: the events for {0} could not be run ({1}): dropped", key, e.GetType().Name);
                    DropTarget(scene, queue);
                }

                if (queue.Open == null && queue.Waiting.Count == 0)
                    m_targets.Remove(key);
            }
        }

        private void RunTarget(Scene scene, UUID key, TargetQueue queue, long now)
        {
            if (!TargetIsHere(scene, key, queue))
            {
                DropTarget(scene, queue);
                return;
            }

            // A batch settles, and the next one forms in the same frame; each round does one of the two, and 256 waiting make five batches at most.
            for (int round = 0; round < 16; round++)
            {
                if (queue.Open != null)
                {
                    if (!queue.Open.IsComplete && now - queue.Open.PostedAt < DamageRules.SettleMilliseconds)
                        return;

                    Settle(scene, key, queue, now);
                }
                else if (queue.Waiting.Count > 0)
                {
                    Form(scene, key, queue, now);
                }
                else
                {
                    return;
                }
            }
        }

        private static bool TargetIsHere(Scene scene, UUID key, TargetQueue queue)
        {
            if (queue.IsObject)
            {
                SceneObjectPart part = scene.GetSceneObjectPart(key);
                return part != null && part.ParentGroup != null && !part.ParentGroup.IsDeleted;
            }

            // An avatar in transit has left for this purpose: its open batch is dropped as for one that crossed
            ScenePresence avatar = scene.GetScenePresence(key);
            return avatar != null && !avatar.IsChildAgent && !avatar.IsInTransit;
        }

        /// <summary>The target left the region (it crossed, logged out, or the object was deleted): what was open and what waited is dropped, and counted.</summary>
        private void DropTarget(Scene scene, TargetQueue queue)
        {
            int dropped = queue.Waiting.Count + (queue.Open == null ? 0 : queue.Open.Entries.Length);
            queue.Open?.Close();
            queue.Open = null;
            queue.Waiting.Clear();
            queue.WaitingBySource.Clear();
            for (int i = 0; i < dropped; i++)
                scene.StatsReporter?.Measurements.DamageDropped(DamageDropReason.TargetLeft);
        }

        /// <summary>
        /// The gates that stand before a script is asked and are asked again before the amount is applied: the target can be hurt, damage is on where it is, no ban stops it, no seat protects it. An event that fails them
        /// has not happened: nobody is asked and nothing is final.
        /// </summary>
        private static bool PassesGates(Scene scene, ScenePresence avatar, SceneObjectGroup group, DamageEvent damage)
        {
            if (float.IsNaN(damage.Amount) || float.IsInfinity(damage.Amount) || DamageRules.OwnerIsInvulnerable(scene, damage.SourceOwner))
                return false;

            if (avatar != null)
            {
                if (avatar.IsChildAgent || !avatar.CanBeDamaged || avatar.IsInvulnerable)
                    return false;

                Vector3 where = avatar.AbsolutePosition;
                if (!DamageRules.IsOnAt(scene, where) || DamageRules.BansStopDamage(scene, avatar.UUID, where, damage.SourceOwner))
                    return false;

                SceneObjectPart seat = avatar.GetSitTargetPart();
                return seat == null || !seat.SitNoDamage;
            }

            if (group == null || group.IsDeleted || group.RootPart == null || (group.GroupScriptEvents & (ScriptEvents.on_damage | ScriptEvents.final_damage)) == 0)
                return false;

            Vector3 here = group.RootPart.GetWorldPosition();
            return DamageRules.IsOnAt(scene, here) && !DamageRules.BansStopDamage(scene, UUID.Zero, here, damage.SourceOwner);
        }

        /// <summary>Whether the event's source is the avatar's own attachment or the object the avatar sits on: it is applied, and the avatar's scripts are not asked to adjust it (ADR scripting/0010 point 7).</summary>
        private static bool IsOwnSource(Scene scene, ScenePresence avatar, DamageEvent damage)
        {
            if (avatar == null)
                return false;

            UUID wearer = damage.SourceInfo?.Wearer ?? UUID.Zero;
            UUID root = damage.SourceInfo?.ObjectRoot ?? UUID.Zero;
            if (damage.SourceInfo == null && damage.SourcePart != UUID.Zero)
            {
                SceneObjectGroup source = scene.GetSceneObjectPart(damage.SourcePart)?.ParentGroup;
                if (source != null)
                {
                    root = source.RootPart.UUID;
                    wearer = source.IsAttachment ? source.AttachedAvatar : UUID.Zero;
                }
            }

            if (wearer != UUID.Zero && wearer == avatar.UUID)
                return true;

            SceneObjectPart seat = avatar.GetSitTargetPart();
            return root != UUID.Zero && seat != null && seat.ParentGroup != null && seat.ParentGroup.RootPart != null && seat.ParentGroup.RootPart.UUID == root;
        }

        /// <summary>The prims of the target that handle an event: the attachments' of an avatar, the prims of an object. A seat an avatar sits on is not the avatar's.</summary>
        private static List<SceneObjectPart> HandlerParts(ScenePresence avatar, SceneObjectGroup group, ScriptEvents handles)
        {
            List<SceneObjectPart> parts = new List<SceneObjectPart>();
            void Collect(SceneObjectPart part)
            {
                if ((part.ScriptEvents & handles) != 0)
                    parts.Add(part);
            }

            if (avatar != null)
            {
                foreach (SceneObjectGroup attachment in avatar.GetAttachments())
                    attachment.ForEachPart(Collect);
            }
            else if (group != null)
            {
                group.ForEachPart(Collect);
            }

            return parts;
        }

        /// <summary>Takes up to a batch of the target's waiting events, asks the scripts to adjust them (<c>on_damage</c>) and opens the batch.</summary>
        private void Form(Scene scene, UUID key, TargetQueue queue, long now)
        {
            ScenePresence avatar = queue.IsObject ? null : scene.GetScenePresence(key);
            SceneObjectGroup group = queue.IsObject ? scene.GetSceneObjectPart(key)?.ParentGroup : null;

            // damage_limit caps what the scripts are shown (and again what they leave, at the settle); the original amount stays what the source asked
            RegionCombatSettings settings = scene.CombatSettings;
            List<DamageBatch.Entry> entries = new List<DamageBatch.Entry>(DamageRules.BatchSize);
            while (entries.Count < DamageRules.BatchSize && queue.Waiting.Count > 0)
            {
                DamageEvent damage = TakeWaiting(queue);
                if (!PassesGates(scene, avatar, group, damage))
                    continue;

                float capped = CapToLimit(settings, damage.Amount);
                if (capped != damage.Amount)
                    damage = damage.WithAmount(capped);
                entries.Add(new DamageBatch.Entry(damage, IsOwnSource(scene, avatar, damage)));
            }

            if (entries.Count == 0)
                return;

            DamageBatch batch = new DamageBatch(entries.ToArray(), () => scene.CombatSettings, now);
            queue.Open = batch;

            // The post goes with no lock held: an engine may run the script, and its report, on this thread inside the call.
            int expected = 0;
            IScriptModule[] engines = scene.RequestModuleInterfaces<IScriptModule>();
            if (engines != null && engines.Length > 0 && batch.HasView && scene.CombatSettings.AllowDamageAdjust)
            {
                List<SceneObjectPart> handlers = HandlerParts(avatar, group, ScriptEvents.on_damage);
                if (handlers.Count > 0)
                {
                    DamagePost post = new DamagePost { EventName = "on_damage", Details = batch.Details(), Batch = batch, Ended = batch.OnEnded };
                    foreach (SceneObjectPart part in handlers)
                    {
                        foreach (IScriptModule engine in engines)
                            expected += engine == null ? 0 : engine.PostDamageEvent(part.LocalId, post);
                    }
                }
            }

            batch.SetExpected(expected);
        }

        /// <summary>
        /// Settles the open batch: no script changes it from now; the region's limits (stage 4) are asked, each event is applied if its gates still hold, <c>final_damage</c> goes to the target's scripts for what was applied, and
        /// the death runs, if one of the events took the avatar's health to 0 (the rest of the batch is for a life that ended and is dropped).
        /// </summary>
        private void Settle(Scene scene, UUID key, TargetQueue queue, long now)
        {
            DamageBatch batch = queue.Open;
            batch.Close();
            queue.Open = null;

            List<(DamageEvent Event, float Amount, DamageBatch.Entry Entry)> applied = new List<(DamageEvent, float, DamageBatch.Entry)>(batch.Entries.Length);
            bool killed = false;
            DamageEvent killer = null;
            RegionCombatSettings settings = scene.CombatSettings;

            if (queue.IsObject)
            {
                SceneObjectGroup group = scene.GetSceneObjectPart(key)?.ParentGroup;
                foreach (DamageBatch.Entry entry in batch.Entries)
                {
                    // The region's limits come after the scripts' say: what a script left is capped again, then the throttles
                    float amount = Allow(scene, settings, entry.Event, CapToLimit(settings, entry.Amount), now, out var tracked);
                    if (amount == 0f && entry.Amount != 0f)
                    {
                        scene.StatsReporter?.Measurements.DamageDropped(DamageDropReason.Throttled);
                        continue;
                    }

                    // The region never changes an object's health: the scripts of the object see the damage and decide what it means.
                    if (PassesGates(scene, null, group, entry.Event.WithAmount(amount)))
                    {
                        Record(tracked, amount, now);
                        applied.Add((entry.Event, amount, entry));
                    }
                }
            }
            else
            {
                ApplyToAvatar(scene, batch.Entries, settings, now, applied, out killed, out killer);
            }

            Conclude(scene, key, queue.IsObject, applied, killed, killer, now);
        }

        /// <summary>Applies one event of the avatar's own attachment or seat at once, as a batch of one that no script was asked about (the handlers are not shown it).</summary>
        private void ApplyOwnSource(Scene scene, UUID key, DamageEvent damage)
        {
            RegionCombatSettings settings = scene.CombatSettings;
            long now = scene.DamageClock();
            DamageBatch.Entry entry = new DamageBatch.Entry(damage, true);
            List<(DamageEvent Event, float Amount, DamageBatch.Entry Entry)> applied = new List<(DamageEvent, float, DamageBatch.Entry)>(1);
            ApplyToAvatar(scene, new[] { entry }, settings, now, applied, out bool killed, out DamageEvent killer);
            Conclude(scene, key, false, applied, killed, killer, now);
        }

        /// <summary>
        /// The settle of an avatar's entries: the region's limits come after the scripts' say, each gate is asked again, the health changes; a death in it ends the list (what follows is for a life that ended and is dropped).
        /// </summary>
        private void ApplyToAvatar(Scene scene, DamageBatch.Entry[] entries, RegionCombatSettings settings, long now, List<(DamageEvent Event, float Amount, DamageBatch.Entry Entry)> applied, out bool killed, out DamageEvent killer)
        {
            killed = false;
            killer = null;
            foreach (DamageBatch.Entry entry in entries)
            {
                float amount = Allow(scene, settings, entry.Event, CapToLimit(settings, entry.Amount), now, out var tracked);
                if (amount == 0f && entry.Amount != 0f)
                {
                    scene.StatsReporter?.Measurements.DamageDropped(DamageDropReason.Throttled);
                    continue;
                }

                bool died;
                if (TryApply(scene, entry.Event, amount, out died))
                {
                    Record(tracked, amount, now);
                    applied.Add((entry.Event, amount, entry));
                }
                if (died)
                {
                    killed = true;
                    killer = entry.Event;
                    break;
                }
            }
        }

        /// <summary>What follows what was applied: <c>final_damage</c> for the scripts of the target, the combat log, and the death.</summary>
        private void Conclude(Scene scene, UUID key, bool isObject, List<(DamageEvent Event, float Amount, DamageBatch.Entry Entry)> applied, bool killed, DamageEvent killer, long now)
        {
            if (applied.Count > 0)
            {
                PostFinalDamage(scene, key, isObject, applied);
                foreach ((DamageEvent evt, float amount, DamageBatch.Entry entry) in applied)
                    LogDamage(scene, evt, amount, entry);
            }

            if (killed)
            {
                ScenePresence dead = scene.GetScenePresence(key);
                if (dead != null)
                    RunDeath(scene, dead, killer, now);
            }
        }

        private static void PostFinalDamage(Scene scene, UUID key, bool isObject, List<(DamageEvent Event, float Amount, DamageBatch.Entry Entry)> applied)
        {
            IScriptModule[] engines = scene.RequestModuleInterfaces<IScriptModule>();
            if (engines == null || engines.Length == 0)
                return;

            ScenePresence avatar = isObject ? null : scene.GetScenePresence(key);
            SceneObjectGroup group = isObject ? scene.GetSceneObjectPart(key)?.ParentGroup : null;
            List<SceneObjectPart> handlers = HandlerParts(avatar, group, ScriptEvents.final_damage);
            if (handlers.Count == 0)
                return;

            DamagePost post = new DamagePost { EventName = "final_damage", Details = applied.Select(a => DamageBatch.Describe(a.Event, a.Amount)).ToArray() };
            foreach (SceneObjectPart part in handlers)
            {
                foreach (IScriptModule engine in engines)
                    engine?.PostDamageEvent(part.LocalId, post);
            }
        }
    }
}
