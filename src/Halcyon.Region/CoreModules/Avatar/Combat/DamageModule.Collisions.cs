// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Avatar.Combat
{
    /// <summary>
    /// Collisions as a source of damage (handoff brief 123 item B6 stage 4, ADR scripting/0010 point 9): the physics thread posts what a touch decided (<see cref="CollisionRules.Intercept"/>), and the region's frame
    /// delivers the damage and deletes the object. Deleting an object never happens on the physics thread.
    /// </summary>
    public sealed partial class DamageModule
    {
        /// <summary>The most collisions that wait for a frame; each object posts at most one delivery and one deletion, so only a scene with this many damage prims touching in one frame can fill it.</summary>
        internal const int MaxCollisions = 4096;

        /// <summary>A touch that the frame is to act on: a delivery from a damage prim to an avatar or to a part of an object, or an object to delete.</summary>
        private sealed class CollisionHit
        {
            public SceneObjectPart Source;
            public ScenePresence Avatar;
            public SceneObjectPart Target;
            public SceneObjectGroup Doomed;
        }

        private readonly ConcurrentQueue<CollisionHit> m_collisions = new ConcurrentQueue<CollisionHit>();
        private int m_collisionCount;

        /// <summary>
        /// The physics thread's hand-over: a damage prim touched an avatar or an object that can take damage, and its object has claimed the delivery. Nothing is delivered and nothing is deleted until the
        /// region's next frame, which asks every gate again. Safe from any thread.
        /// </summary>
        internal void PostCollision(SceneObjectPart source, ScenePresence avatar, SceneObjectPart target)
        {
            if (!Enqueue(new CollisionHit { Source = source, Avatar = avatar, Target = target }))
                source.ParentGroup?.ReleaseDamageDelivery();
        }

        /// <summary>The physics thread's hand-over: an object that dies on a collision had its first one. The frame deletes it, once however many touches it had. Safe from any thread.</summary>
        internal void PostDeletion(SceneObjectGroup group)
        {
            if (group != null && group.TryMarkForDeletionByCollision())
                Enqueue(new CollisionHit { Doomed = group });
        }

        private bool Enqueue(CollisionHit hit)
        {
            if (m_scene == null)
                return false;

            if (Interlocked.Increment(ref m_collisionCount) > MaxCollisions)
            {
                Interlocked.Decrement(ref m_collisionCount);
                return false;
            }

            m_collisions.Enqueue(hit);
            return true;
        }

        private void DrainCollisions()
        {
            while (m_collisions.TryDequeue(out _))
            {
            }
            Volatile.Write(ref m_collisionCount, 0);
        }

        /// <summary>
        /// The frame's part of the collisions: the deliveries first (each gate asked again; an object is deleted whole when its damage was posted), then the objects that die on a collision. The touches posted while
        /// this runs wait for the next frame.
        /// </summary>
        private void RunCollisions(Scene scene)
        {
            int waiting = Volatile.Read(ref m_collisionCount);
            if (waiting == 0)
                return;

            List<SceneObjectGroup> doomed = null;
            for (int i = 0; i < waiting && m_collisions.TryDequeue(out CollisionHit hit); i++)
            {
                Interlocked.Decrement(ref m_collisionCount);
                if (hit.Doomed != null)
                {
                    (doomed ??= new List<SceneObjectGroup>()).Add(hit.Doomed);
                    continue;
                }

                try
                {
                    DeliverCollision(scene, hit);
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    m_log.ErrorFormat("[DAMAGE]: a collision of {0} could not be delivered ({1})", hit.Source?.UUID, e.GetType().Name);
                    hit.Source?.ParentGroup?.ReleaseDamageDelivery();
                }
            }

            if (doomed == null)
                return;

            foreach (SceneObjectGroup group in doomed)
            {
                try
                {
                    if (!group.IsDeleted)
                        scene.DeleteSceneObject(group, false);
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    m_log.ErrorFormat("[DAMAGE]: object {0} that dies on a collision could not be deleted ({1})", group.UUID, e.GetType().Name);
                }
            }
        }

        /// <summary>Delivers one touch: the damage event goes into the inbox (the pipeline of the same frame takes it), and the object that made it is deleted whole. A touch that no longer passes a gate delivers nothing and the object lives.</summary>
        private void DeliverCollision(Scene scene, CollisionHit hit)
        {
            SceneObjectPart source = hit.Source;
            SceneObjectGroup group = source.ParentGroup;
            if (group == null || group.IsDeleted)
                return;

            float amount = source.Damage;
            bool allowed = amount != 0f;
            DamageEvent damage = null;
            if (allowed)
            {
                if (hit.Avatar != null)
                {
                    allowed = ReferenceEquals(scene.GetScenePresence(hit.Avatar.UUID), hit.Avatar) && CollisionRules.CanHit(scene, source, hit.Avatar);
                    damage = new DamageEvent { Target = hit.Avatar.UUID };
                }
                else
                {
                    allowed = hit.Target != null && ReferenceEquals(scene.GetSceneObjectPart(hit.Target.UUID), hit.Target) && CollisionRules.CanHit(scene, source, hit.Target);
                    damage = new DamageEvent { Target = hit.Target?.UUID ?? UUID.Zero, TargetIsObject = true };
                }
            }

            if (!allowed)
            {
                group.ReleaseDamageDelivery();
                return;
            }

            damage.Amount = amount;
            damage.OriginalAmount = amount;
            damage.Type = source.DamageType;
            damage.Source = DamageSource.Collision;
            damage.SourcePart = source.UUID;
            damage.SourceOwner = source.OwnerID;
            damage.SourceInfo = DamageSourceInfo.FromPart(source);
            Post(damage);

            scene.DeleteSceneObject(group, false);
        }
    }
}
