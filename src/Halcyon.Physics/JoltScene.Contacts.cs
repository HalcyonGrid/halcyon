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

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using JoltPhysicsSharp;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics
{
    /// <summary>
    /// Contacts: the collision filter, materials, and the events that become collision_start,
    /// collision_end and their land and volume-detect forms.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Under PhysX a native filter shader decided each pair (<see cref="CollisionGroup.Decide"/>
    /// is that shader) and the SDK delivered found and lost touches on the simulation thread
    /// after the step. Jolt calls back on its worker threads during the step, so the callbacks
    /// here only decide, set the contact's friction, restitution and sensor flag, and queue an
    /// event. The queue is drained on the simulation thread right after the step
    /// (<see cref="ProcessContactEvents"/>), where the PhysX engine's handlers run unchanged.
    /// </para>
    /// <para>
    /// The callbacks read prim state (groups, materials, which part a sub-shape is) without
    /// locks. That is safe because only the simulation thread changes it, and that thread is
    /// inside <see cref="JoltWorld.Step"/> while they run.
    /// </para>
    /// <para>
    /// Jolt reports one contact per pair of leaf shapes (a hull of a prim, a triangle of the
    /// terrain), where PhysX reported one per pair of PhysX shapes. The prims count touches per
    /// object pair and only the first and last count, so finer contacts change nothing they
    /// report. Every live contact is kept in <see cref="_contacts"/>, because Jolt's removal
    /// callback names only the sub-shapes, and because of two things PhysX did differently:
    /// Jolt removes a contact when its body falls asleep and adds it again when the body wakes,
    /// and it does not tell the bodies of a contact that one of them was destroyed in a way the
    /// prims can use. A removal while a dynamic body of the pair is asleep makes the contact
    /// dormant instead of ending it; a dormant contact whose bodies are awake and that Jolt has
    /// not found again within <see cref="DORMANT_VERIFY_FRAMES"/> steps has really ended.
    /// </para>
    /// </remarks>
    public partial class JoltScene
    {
        /// <summary>
        /// Steps after a body wakes in which Jolt must find a dormant contact of it again, or the
        /// contact is taken to have ended while the body slept.
        /// </summary>
        private const int DORMANT_VERIFY_FRAMES = 2;

        private enum ContactEventKind : byte
        {
            Added,

            /// <summary>Persisted, but the sub-shape ids now name other parts (a linkset changed).</summary>
            PartsChanged,

            Removed,

            /// <summary>Persisted while the contact debugger is collecting.</summary>
            Persisted,

            BodyActivated,
        }

        /// <summary>
        /// One contact, by its bodies and leaf sub-shapes, lower body id first.
        /// </summary>
        private readonly struct ContactKey : IEquatable<ContactKey>
        {
            public readonly uint Body1;
            public readonly uint SubShape1;
            public readonly uint Body2;
            public readonly uint SubShape2;

            public ContactKey(uint body1, uint subShape1, uint body2, uint subShape2)
            {
                Body1 = body1;
                SubShape1 = subShape1;
                Body2 = body2;
                SubShape2 = subShape2;
            }

            public bool Equals(ContactKey other)
            {
                return Body1 == other.Body1 && SubShape1 == other.SubShape1 && Body2 == other.Body2 && SubShape2 == other.SubShape2;
            }

            public override bool Equals(object obj)
            {
                return obj is ContactKey && Equals((ContactKey)obj);
            }

            public override int GetHashCode()
            {
                return HashCode.Combine(Body1, SubShape1, Body2, SubShape2);
            }
        }

        /// <summary>
        /// One side of a contact as the callback resolved it.
        /// </summary>
        private struct ContactSide
        {
            /// <summary>The body's owner: a root prim. Null for the terrain and avatars.</summary>
            public JoltPrim Root;

            /// <summary>The part of <see cref="Root"/> touching. Null for the terrain and avatars.</summary>
            public JoltPrim Part;

            /// <summary>The avatar whose inner body this is. Null for the terrain and prims.</summary>
            public JoltCharacter Character;

            public BodyID Body;

            public bool IsTerrain
            {
                get { return Root == null && Character == null; }
            }
        }

        private struct ContactEvent
        {
            public ContactEventKind Kind;
            public ContactKey Key;
            public ContactSide Side1;
            public ContactSide Side2;
            public uint PointCount;
            public BodyID Activated;
        }

        private sealed class TrackedContact
        {
            public ContactKey Key;
            public ContactSide Side1;
            public ContactSide Side2;

            /// <summary>One side is a volume-detect (sensor) body: PhysX reported these as trigger pairs.</summary>
            public bool IsTrigger;

            /// <summary>Removed by Jolt because a body of it fell asleep; still a touch.</summary>
            public bool Dormant;

            /// <summary>When set, the frame by which a dormant contact must have been found again.</summary>
            public uint VerifyBy;
        }

        /// <summary>Written by Jolt's threads during the step, drained by the simulation thread after it.</summary>
        private readonly ConcurrentQueue<ContactEvent> _contactEvents = new ConcurrentQueue<ContactEvent>();

        /// <summary>Every contact Jolt has reported and not removed. Simulation thread only (read by the callbacks).</summary>
        private readonly Dictionary<ContactKey, TrackedContact> _contacts = new Dictionary<ContactKey, TrackedContact>();

        /// <summary>The contacts of each body but the terrain, by body id.</summary>
        private readonly Dictionary<uint, HashSet<ContactKey>> _contactsByBody = new Dictionary<uint, HashSet<ContactKey>>();

        /// <summary>Dormant contacts whose bodies have woken, waiting to be found again.</summary>
        private readonly List<TrackedContact> _dormantToVerify = new List<TrackedContact>();

        /// <summary>
        /// How many contacts each part of a prim has with each avatar's inner body. A part of
        /// several hulls makes a contact per hull; PhysX made one per shape, and the avatar and
        /// prim code expects one start and one end per part.
        /// </summary>
        private readonly Dictionary<(JoltCharacter, JoltPrim), int> _characterTouches = new Dictionary<(JoltCharacter, JoltPrim), int>();

        /// <summary>Read by the callbacks: whether persisted contacts are wanted for the contact debugger.</summary>
        private volatile bool _contactDebugCollecting;

        /// <summary>Set by the callbacks when one of them failed, logged after the step.</summary>
        private Exception _callbackFailure;

        private void SubscribeContactCallbacks()
        {
            PhysicsSystem system = _world.System;
            system.OnContactValidate += OnContactValidate;
            system.OnContactAdded += OnContactAdded;
            system.OnContactPersisted += OnContactPersisted;
            system.OnContactRemoved += OnContactRemoved;
            system.OnBodyActivated += OnBodyActivated;
        }

        private void UnsubscribeContactCallbacks()
        {
            PhysicsSystem system = _world.System;
            system.OnContactValidate -= OnContactValidate;
            system.OnContactAdded -= OnContactAdded;
            system.OnContactPersisted -= OnContactPersisted;
            system.OnContactRemoved -= OnContactRemoved;
            system.OnBodyActivated -= OnBodyActivated;
        }

        #region Callbacks (Jolt's threads, during the step)

        /// <summary>
        /// The filter shader. Kill rejects the pair; the other decisions accept it and are applied
        /// when the contact is added (<see cref="ApplyContactSettings"/>).
        /// </summary>
        private ValidateResult OnContactValidate(PhysicsSystem system, in Body body1, in Body body2, RVector3 baseOffset, in CollideShapeResult collisionResult)
        {
            try
            {
                // PhysX never paired two bodies of which neither was dynamic (it had kinematic
                // and static pairs switched off). Jolt does pair a sensor with a kinematic or a
                // static body, so a volume-detect prim would otherwise report the non-physical
                // prims moved through it. An avatar's inner body is kinematic, but PhysX's
                // controller actor met volume-detect prims, so it is exempt.
                if (body1.MotionType != MotionType.Dynamic && body2.MotionType != MotionType.Dynamic &&
                    !IsCharacterBody(body1) && !IsCharacterBody(body2))
                {
                    return ValidateResult.RejectAllContactsForThisBodyPair;
                }

                CollisionFilter filter1 = FilterOf(body1);
                CollisionFilter filter2 = FilterOf(body2);

                if (CollisionGroup.Decide(filter1, filter2) == ContactDecision.Kill)
                {
                    return ValidateResult.RejectAllContactsForThisBodyPair;
                }

                bool terrainFirst = _world.IsTerrain(body1.ID);
                if (terrainFirst || _world.IsTerrain(body2.ID))
                {
                    return PushesOffTheGround(terrainFirst ? body1 : body2, terrainFirst, collisionResult) ? ValidateResult.AcceptContact : ValidateResult.RejectContact;
                }
            }
            catch (Exception e)
            {
                _callbackFailure = e;
            }

            return ValidateResult.AcceptAllContactsForThisBodyPair;
        }

        /// <summary>The least share of a triangle's normal in a contact's direction for the terrain to give that contact: a contact more than 84 degrees off the normal is not the triangle's to give.</summary>
        private const float LEAST_OFF_THE_GROUND = 0.1f;

        /// <summary>
        /// Whether a contact with a triangle of the terrain pushes the body off that triangle. The shortest way out of a triangle can be along it or against its normal: out by the top of a plate that is
        /// half its thickness in the ground, or back from the edge of the next triangle on the same slope. The first pushes the plate through the ground and the second stops it. Ground pushes neither way:
        /// at an edge or a corner the direction lies between the normals of the triangles that meet there, so one of them has it near its own normal and gives the contact.
        /// </summary>
        private static bool PushesOffTheGround(in Body terrain, bool terrainFirst, in CollideShapeResult hit)
        {
            // Jolt's axis is the way to move the second body out
            System.Numerics.Vector3 way = terrainFirst ? hit.PenetrationAxis : -hit.PenetrationAxis;
            System.Numerics.Vector3 normal = terrain.GetWorldSpaceSurfaceNormal(terrainFirst ? hit.SubShapeID1 : hit.SubShapeID2, terrain.Position);
            return System.Numerics.Vector3.Dot(way, normal) >= LEAST_OFF_THE_GROUND * way.Length();
        }

        private void OnContactAdded(PhysicsSystem system, in Body body1, in Body body2, in ContactManifold manifold, ref ContactSettings settings)
        {
            try
            {
                ContactSide side1, side2;
                if (!ResolveSide(body1, manifold.SubShapeID1.Value, out side1) || !ResolveSide(body2, manifold.SubShapeID2.Value, out side2))
                {
                    return;
                }

                ApplyContactSettings(system, body1, body2, manifold, side1, side2, ref settings);
                NoteAvatarHit(system, body1, body2, manifold, side1, side2, settings);

                _contactEvents.Enqueue(MakeEvent(ContactEventKind.Added, side1, manifold.SubShapeID1.Value, side2, manifold.SubShapeID2.Value, manifold.PointCount));
            }
            catch (Exception e)
            {
                _callbackFailure = e;
            }
        }

        private void OnContactPersisted(PhysicsSystem system, in Body body1, in Body body2, in ContactManifold manifold, ref ContactSettings settings)
        {
            try
            {
                ContactSide side1, side2;
                if (!ResolveSide(body1, manifold.SubShapeID1.Value, out side1) || !ResolveSide(body2, manifold.SubShapeID2.Value, out side2))
                {
                    return;
                }

                // Jolt hands every contact default settings each step.
                ApplyContactSettings(system, body1, body2, manifold, side1, side2, ref settings);
                NoteAvatarHit(system, body1, body2, manifold, side1, side2, settings);

                ContactEvent ev = MakeEvent(ContactEventKind.Persisted, side1, manifold.SubShapeID1.Value, side2, manifold.SubShapeID2.Value, manifold.PointCount);

                // A sub-shape id is an index into a compound. When a linkset loses a part, the ids
                // of the parts after it move down, and Jolt may carry a contact over under the
                // same id although it is now another part's.
                TrackedContact tracked;
                if (!_contacts.TryGetValue(ev.Key, out tracked))
                {
                    ev.Kind = ContactEventKind.Added;
                    _contactEvents.Enqueue(ev);
                }
                else if (tracked.Side1.Part != ev.Side1.Part || tracked.Side2.Part != ev.Side2.Part)
                {
                    ev.Kind = ContactEventKind.PartsChanged;
                    _contactEvents.Enqueue(ev);
                }
                else if (_contactDebugCollecting &&
                    ((side1.Root != null && side1.Root.ContactDebugActive) || (side2.Root != null && side2.Root.ContactDebugActive)))
                {
                    _contactEvents.Enqueue(ev);
                }
            }
            catch (Exception e)
            {
                _callbackFailure = e;
            }
        }

        private void OnContactRemoved(PhysicsSystem system, ref SubShapeIDPair subShapePair)
        {
            try
            {
                ContactEvent ev = new ContactEvent { Kind = ContactEventKind.Removed };
                ev.Key = MakeKey(subShapePair.Body1ID.ID, subShapePair.SubShapeID1, subShapePair.Body2ID.ID, subShapePair.SubShapeID2);
                _contactEvents.Enqueue(ev);
            }
            catch (Exception e)
            {
                _callbackFailure = e;
            }
        }

        private void OnBodyActivated(PhysicsSystem system, in BodyID bodyID, ulong bodyUserData)
        {
            try
            {
                _contactEvents.Enqueue(new ContactEvent { Kind = ContactEventKind.BodyActivated, Activated = bodyID });
            }
            catch (Exception e)
            {
                _callbackFailure = e;
            }
        }

        private static ContactKey MakeKey(uint body1, uint subShape1, uint body2, uint subShape2)
        {
            // Jolt orders the bodies of a contact by id in every callback; this keeps the key
            // the same if that ever changes.
            if (body1 > body2)
            {
                return new ContactKey(body2, subShape2, body1, subShape1);
            }

            return new ContactKey(body1, subShape1, body2, subShape2);
        }

        private static ContactEvent MakeEvent(ContactEventKind kind, ContactSide side1, uint subShape1, ContactSide side2, uint subShape2, uint pointCount)
        {
            if (side1.Body.ID > side2.Body.ID)
            {
                ContactSide swap = side1;
                side1 = side2;
                side2 = swap;

                uint swapId = subShape1;
                subShape1 = subShape2;
                subShape2 = swapId;
            }

            return new ContactEvent
            {
                Kind = kind,
                Key = new ContactKey(side1.Body.ID, subShape1, side2.Body.ID, subShape2),
                Side1 = side1,
                Side2 = side2,
                PointCount = pointCount,
            };
        }

        /// <summary>
        /// The terrain, or the prim and part a body and sub-shape belong to. False for a body
        /// with no known owner.
        /// </summary>
        private bool ResolveSide(Body body, uint subShapeId, out ContactSide side)
        {
            side = new ContactSide { Body = body.ID };

            if (_world.IsTerrain(side.Body))
            {
                return true;
            }

            PhysicsActor owner;
            if (!_bodyOwners.TryGetValue(body.GetUserData(), out owner))
            {
                return false;
            }

            JoltPrim root = owner as JoltPrim;
            if (root == null)
            {
                side.Character = owner as JoltCharacter;
                return side.Character != null;
            }

            side.Root = root;
            side.Part = root.PartForSubShape(subShapeId);
            return true;
        }

        private CollisionFilter FilterOf(Body body)
        {
            if (_world.IsTerrain(body.ID))
            {
                return GroundFilter;
            }

            PhysicsActor owner;
            if (_bodyOwners.TryGetValue(body.GetUserData(), out owner))
            {
                JoltPrim prim = owner as JoltPrim;
                if (prim != null) return prim.ContactFilter;

                if (owner is JoltCharacter) return CharacterFilter;
            }

            return new CollisionFilter(ContactNotify.None, ShapeCommand.None, CollisionGroupFlag.Normal);
        }

        private static readonly CollisionFilter GroundFilter = new CollisionFilter(ContactNotify.None, ShapeCommand.None, CollisionGroupFlag.Ground);
        private static readonly CollisionFilter CharacterFilter = new CollisionFilter(ContactNotify.None, ShapeCommand.None, CollisionGroupFlag.Character);

        private bool IsCharacterBody(in Body body)
        {
            PhysicsActor owner;
            return _bodyOwners.TryGetValue(body.GetUserData(), out owner) && owner is JoltCharacter;
        }

        private static Material MaterialOf(in ContactSide side)
        {
            if (side.Character != null) return JoltCharacter.MATERIAL;

            return side.IsTerrain ? Material.GROUND : side.Part.JoltProperties.MaterialImpl;
        }

        private static CollisionFilter FilterOf(in ContactSide side)
        {
            if (side.Character != null) return CharacterFilter;

            return side.IsTerrain ? GroundFilter : side.Root.ContactFilter;
        }

        /// <summary>
        /// The slip speed, in m/s, under which a contact holds with its static friction coefficient and over which it slides with the dynamic one (ADR physics/0007 item 2, spike S3: the
        /// angle a box starts to slide at and the deceleration of a slide are within 10% of atan(mu_s) and mu_k g for thresholds of 0.01, 0.03 and 0.05 alike).
        /// </summary>
        internal const float STATIC_SLIP_THRESHOLD = 0.03f;

        /// <summary>The length of the step being simulated, in seconds, for the contact callbacks (which run during <see cref="JoltWorld.Step"/>).</summary>
        private volatile float _stepSeconds = TIMESTEP_IN_SECONDS;

        /// <summary>The length of the step just simulated (it is longer in a dilated one): what the avatar's hold and the press's friction are taken over.</summary>
        internal float StepSeconds { get { return _stepSeconds; } }

        /// <summary>
        /// What PhysX did with each contact through its materials and the filter shader's pair
        /// flags, now per contact: the pair's friction (static while the contact holds, dynamic once it slips, <see cref="Material"/>) and restitution, and no response for groups
        /// that do not agree.
        /// </summary>
        private void ApplyContactSettings(PhysicsSystem system, in Body body1, in Body body2, in ContactManifold manifold, in ContactSide side1, in ContactSide side2, ref ContactSettings settings)
        {
            Material material1 = MaterialOf(side1);
            Material material2 = MaterialOf(side2);

            if (material1 != null && material2 != null)
            {
                float dynamicFriction = Material.CombineDynamicFriction(material1, material2);
                float staticFriction = Material.CombineStaticFriction(material1, material2);

                settings.CombinedFriction = staticFriction > dynamicFriction && ContactHolds(system, body1, body2, manifold, side1, side2)
                    ? staticFriction
                    : dynamicFriction;
                settings.CombinedRestitution = Material.CombineRestitution(material1, material2);

                float rolling = Material.CombineRollingResistance(material1, material2);
                if (side1.Root != null && side1.Root.RollsOnContacts && body1.MotionType == MotionType.Dynamic)
                    NoteRollingSupport(side1.Root, body1, -manifold.WorldSpaceNormal, manifold, false, rolling);
                if (side2.Root != null && side2.Root.RollsOnContacts && body2.MotionType == MotionType.Dynamic)
                    NoteRollingSupport(side2.Root, body2, manifold.WorldSpaceNormal, manifold, true, rolling);
            }

            CollisionFilter filter1 = FilterOf(side1);
            CollisionFilter filter2 = FilterOf(side2);

            if (CollisionGroup.Decide(filter1, filter2) == ContactDecision.DoNotResolve)
            {
                // PhysX cleared eRESOLVE_CONTACTS and kept notifying: a sensor contact.
                settings.IsSensor = true;
            }
        }

        /// <summary>
        /// Whether the two bodies are not sliding on each other at the contact: the largest tangential speed of the touching points, from the velocities the previous step ended with, is
        /// under <see cref="STATIC_SLIP_THRESHOLD"/>. Jolt calls the contact callbacks after it has added the step's gravity to the velocities, so a body at rest reads g dt of slip
        /// (0.15 m/s at 15 ms, spike S3's trap) until that is taken out again; the weight is the one the body's gravity factor gives it.
        /// </summary>
        private bool ContactHolds(PhysicsSystem system, in Body body1, in Body body2, in ContactManifold manifold, in ContactSide side1, in ContactSide side2)
        {
            System.Numerics.Vector3 gravityStep = system.Gravity * _stepSeconds;
            System.Numerics.Vector3 gravity1 = body1.MotionType == MotionType.Dynamic ? gravityStep * GravityFactorOf(side1) + CompensationOf(side1) : System.Numerics.Vector3.Zero;
            System.Numerics.Vector3 gravity2 = body2.MotionType == MotionType.Dynamic ? gravityStep * GravityFactorOf(side2) + CompensationOf(side2) : System.Numerics.Vector3.Zero;
            System.Numerics.Vector3 n = manifold.WorldSpaceNormal;

            for (uint i = 0; i < manifold.PointCount; i++)
            {
                System.Numerics.Vector3 p = manifold.GetWorldSpaceContactPointOn1(i);
                System.Numerics.Vector3 relative = (body1.GetPointVelocity(p) - gravity1) - (body2.GetPointVelocity(p) - gravity2);
                System.Numerics.Vector3 tangential = relative - System.Numerics.Vector3.Dot(relative, n) * n;
                if (tangential.LengthSquared() >= STATIC_SLIP_THRESHOLD * STATIC_SLIP_THRESHOLD) return false;
            }

            return true;
        }

        /// <summary>
        /// Tells a round body what it rolls on: the contact's normal pointing into the body, the distance from its centre of mass to the touching points and the pair's C_rr. The body keeps the contact that
        /// carries the most of its weight (the largest normal against gravity); <see cref="JoltPrim.ApplyRollingResistance"/> reads it after the step.
        /// </summary>
        private void NoteRollingSupport(JoltPrim prim, in Body body, System.Numerics.Vector3 normalIntoBody, in ContactManifold manifold, bool isBody2, float rollingResistance)
        {
            if (manifold.PointCount == 0) return;

            System.Numerics.Vector3 sum = System.Numerics.Vector3.Zero;
            for (uint i = 0; i < manifold.PointCount; i++)
                sum += isBody2 ? manifold.GetWorldSpaceContactPointOn2(i) : manifold.GetWorldSpaceContactPointOn1(i);

            float reach = (sum / manifold.PointCount - body.CenterOfMassPosition).Length();
            prim.NoteRollingSupport(normalIntoBody, reach, rollingResistance, StepSerial);
        }

        /// <summary>The velocity the body's queued compensating impulse (the old vertical rule) adds this step, to be taken out of the slip with its gravity's step.</summary>
        private static System.Numerics.Vector3 CompensationOf(in ContactSide side)
        {
            return side.Root != null ? new System.Numerics.Vector3(0f, 0f, side.Root.CompensationStep) : System.Numerics.Vector3.Zero;
        }

        private static float GravityFactorOf(in ContactSide side)
        {
            return side.Root != null ? side.Root.GravityFactor : 1f;
        }

        #endregion

        #region Processing (simulation thread, after the step)

        /// <summary>
        /// Drains the events the callbacks queued during the step and passes them to the prims.
        /// </summary>
        private void ProcessContactEvents(uint frameNum)
        {
            Exception failure = System.Threading.Interlocked.Exchange(ref _callbackFailure, null);
            if (failure != null)
            {
                m_log.ErrorFormat("[Halcyon.Physics] A contact callback failed; the contact was handled as Jolt's default: {0}", failure);
            }

            ContactEvent ev;
            while (_contactEvents.TryDequeue(out ev))
            {
                try
                {
                    switch (ev.Kind)
                    {
                        case ContactEventKind.Added:
                            ContactAdded(ev);
                            break;
                        case ContactEventKind.PartsChanged:
                            ContactPartsChanged(ev);
                            break;
                        case ContactEventKind.Removed:
                            ContactRemoved(ev.Key);
                            break;
                        case ContactEventKind.Persisted:
                            AnalyzeForContactDebug(ev.Side1, ev.Side2, ev.PointCount);
                            break;
                        case ContactEventKind.BodyActivated:
                            BodyWoke(ev.Activated, frameNum);
                            break;
                    }
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[Halcyon.Physics] Processing a contact failed: {0}", e);
                }
            }

            VerifyWokenContacts(frameNum);
        }

        private void ContactAdded(in ContactEvent ev)
        {
            TrackedContact tracked;
            if (_contacts.TryGetValue(ev.Key, out tracked))
            {
                if (tracked.Dormant)
                {
                    // Found again after its body woke: it never ended.
                    tracked.Dormant = false;
                    tracked.VerifyBy = 0;
                    return;
                }

                if (tracked.Side1.Part != ev.Side1.Part || tracked.Side2.Part != ev.Side2.Part)
                {
                    ContactPartsChanged(ev);
                }

                return;
            }

            tracked = new TrackedContact
            {
                Key = ev.Key,
                Side1 = ev.Side1,
                Side2 = ev.Side2,
                IsTrigger = (ev.Side1.Root != null && ev.Side1.Root.IsVolumeDetect) || (ev.Side2.Root != null && ev.Side2.Root.IsVolumeDetect),
            };

            _contacts.Add(ev.Key, tracked);
            IndexContact(tracked.Side1, ev.Key);
            IndexContact(tracked.Side2, ev.Key);

            if (IsStillValid(tracked))
            {
                DeliverContactChange(tracked, 1);
            }
        }

        private void ContactPartsChanged(in ContactEvent ev)
        {
            TrackedContact tracked;
            if (!_contacts.TryGetValue(ev.Key, out tracked))
            {
                ContactAdded(ev);
                return;
            }

            // The new parts' touch first, so that a part pair still touching through another
            // contact does not see its count reach zero in between.
            TrackedContact replacement = new TrackedContact
            {
                Key = ev.Key,
                Side1 = ev.Side1,
                Side2 = ev.Side2,
                IsTrigger = tracked.IsTrigger,
            };

            DeliverContactChange(replacement, 1);
            EndContact(tracked);

            tracked.Side1 = ev.Side1;
            tracked.Side2 = ev.Side2;
            tracked.Dormant = false;
            tracked.VerifyBy = 0;
        }

        private void ContactRemoved(ContactKey key)
        {
            TrackedContact tracked;
            if (!_contacts.TryGetValue(key, out tracked))
            {
                // Its body was destroyed and its contacts forgotten (ForgetContactsOf).
                return;
            }

            if (IsStillValid(tracked) && (IsAsleep(tracked.Side1) || IsAsleep(tracked.Side2)))
            {
                // PHYSX DIFFERENCE: none, deliberately. Jolt drops the contacts of a body that
                // falls asleep and finds them again when it wakes; PhysX kept a sleeping
                // body's touches. A resting object must not see collision_end because it slept.
                tracked.Dormant = true;
                tracked.VerifyBy = 0;
                return;
            }

            ForgetContact(tracked);
            EndContact(tracked);
        }

        /// <summary>
        /// Tells the prims a contact has ended, or, if one of its parts has left the body it was
        /// in (destroyed, rebuilt or unlinked), only corrects the ground count, as PhysX passed
        /// no lost touch for a deleted shape or actor (the prims are told of those otherwise).
        /// </summary>
        private void EndContact(TrackedContact tracked)
        {
            if (IsStillValid(tracked))
            {
                DeliverContactChange(tracked, -1);
            }
            else
            {
                ForgetGroundContact(tracked);
            }
        }

        private void BodyWoke(BodyID body, uint frameNum)
        {
            HashSet<ContactKey> keys;
            if (!_contactsByBody.TryGetValue(body.ID, out keys))
            {
                return;
            }

            foreach (ContactKey key in keys)
            {
                TrackedContact tracked = _contacts[key];
                if (tracked.Dormant && tracked.VerifyBy == 0)
                {
                    tracked.VerifyBy = frameNum + DORMANT_VERIFY_FRAMES;
                    _dormantToVerify.Add(tracked);
                }
            }
        }

        /// <summary>
        /// A dormant contact whose bodies woke and that Jolt did not find again ended while they
        /// slept (the object was moved, or what it rested on was removed).
        /// </summary>
        private void VerifyWokenContacts(uint frameNum)
        {
            if (_dormantToVerify.Count == 0) return;

            for (int i = _dormantToVerify.Count - 1; i >= 0; i--)
            {
                TrackedContact tracked = _dormantToVerify[i];

                if (!tracked.Dormant || tracked.VerifyBy == 0 || !_contacts.ContainsKey(tracked.Key))
                {
                    _dormantToVerify.RemoveAt(i);
                    continue;
                }

                if (IsAsleep(tracked.Side1) || IsAsleep(tracked.Side2))
                {
                    // Asleep again before it was found: still a touch, wait for the next wake.
                    tracked.VerifyBy = 0;
                    _dormantToVerify.RemoveAt(i);
                    continue;
                }

                if (frameNum < tracked.VerifyBy) continue;

                _dormantToVerify.RemoveAt(i);
                ForgetContact(tracked);
                EndContact(tracked);
            }
        }

        private bool IsAsleep(in ContactSide side)
        {
            // An avatar's inner body never sleeps.
            if (side.IsTerrain || side.Character != null) return false;

            // Static and kinematic bodies are never "asleep" for this purpose: Jolt keeps no
            // contact between them and a static body, so a contact of theirs that ends is gone.
            return _world.Bodies.GetMotionType(side.Body) == MotionType.Dynamic && !_world.Bodies.IsActive(side.Body);
        }

        /// <summary>
        /// Whether both parts are still where the contact found them. PhysX flagged a lost touch
        /// of a deleted shape or actor, and the prims ignored it.
        /// </summary>
        private static bool IsStillValid(TrackedContact tracked)
        {
            return IsStillValid(tracked.Side1) && IsStillValid(tracked.Side2);
        }

        private static bool IsStillValid(in ContactSide side)
        {
            // The terrain is one ground to the prims, whichever body holds it.
            if (side.IsTerrain) return true;

            if (side.Character != null) return !side.Character.Disposed && side.Character.InnerBody == side.Body;

            return side.Part.IsPartOfBody(side.Body);
        }

        private void IndexContact(in ContactSide side, ContactKey key)
        {
            if (side.IsTerrain) return;

            HashSet<ContactKey> keys;
            if (!_contactsByBody.TryGetValue(side.Body.ID, out keys))
            {
                keys = new HashSet<ContactKey>();
                _contactsByBody.Add(side.Body.ID, keys);
            }

            keys.Add(key);
        }

        private void UnindexContact(in ContactSide side, ContactKey key)
        {
            if (side.IsTerrain) return;

            HashSet<ContactKey> keys;
            if (_contactsByBody.TryGetValue(side.Body.ID, out keys))
            {
                keys.Remove(key);
                if (keys.Count == 0) _contactsByBody.Remove(side.Body.ID);
            }
        }

        private void ForgetContact(TrackedContact tracked)
        {
            _contacts.Remove(tracked.Key);
            UnindexContact(tracked.Side1, tracked.Key);
            UnindexContact(tracked.Side2, tracked.Key);
        }

        /// <summary>
        /// Forgets the contacts of a body that is being destroyed. Jolt reports the removal of
        /// the ones that were awake a step later, and never reports those that were dormant.
        /// The prims learn of a destroyed object through <see cref="JoltPrim.OnDeleted"/> and
        /// their own clean-up, as under PhysX; only ground counts are corrected here.
        /// </summary>
        internal void ForgetContactsOf(BodyID body)
        {
            HashSet<ContactKey> keys;
            if (!_contactsByBody.TryGetValue(body.ID, out keys))
            {
                return;
            }

            List<TrackedContact> forgotten = new List<TrackedContact>(keys.Count);
            foreach (ContactKey key in keys)
            {
                forgotten.Add(_contacts[key]);
            }

            foreach (TrackedContact tracked in forgotten)
            {
                ForgetContact(tracked);
                ForgetGroundContact(tracked);

                // PhysX woke what touched a removed actor. Jolt leaves a body asleep when what
                // it rests on is destroyed, and it would hang in the air.
                WakeIfDynamic(tracked.Side1.Body == body ? tracked.Side2 : tracked.Side1);
            }
        }

        private void WakeIfDynamic(in ContactSide side)
        {
            if (side.IsTerrain || side.Character != null || !side.Part.IsPartOfBody(side.Body)) return;

            if (_world.Bodies.GetMotionType(side.Body) == MotionType.Dynamic)
            {
                _world.Bodies.ActivateBody(side.Body);
            }
        }

        /// <summary>
        /// The ground touch a contact gave a prim, taken back without an event.
        /// </summary>
        /// <remarks>
        /// PhysX passed the lost touch of a deleted actor to nobody, so a prim rebuilt while on the
        /// ground (made physical, linked, reshaped) kept a ground count of two and never reported
        /// land_collision_end or a new land_collision_start again. The count is corrected here.
        /// </remarks>
        private void ForgetGroundContact(TrackedContact tracked)
        {
            if (tracked.Side1.Character != null || tracked.Side2.Character != null)
            {
                ForgetCharacterTouch(tracked);
                return;
            }

            if (tracked.IsTrigger) return;

            if (tracked.Side1.IsTerrain && !tracked.Side2.IsTerrain)
            {
                tracked.Side2.Root.ForgetGroundContactSync(tracked.Side2.Part);
            }
            else if (tracked.Side2.IsTerrain && !tracked.Side1.IsTerrain)
            {
                tracked.Side1.Root.ForgetGroundContactSync(tracked.Side1.Part);
            }
        }

        /// <summary>
        /// The PhysX engine's OnContact and OnTrigger, for one contact: passes the start
        /// (change 1) or end (-1) of a touch to the prims on both sides.
        /// </summary>
        private void DeliverContactChange(TrackedContact tracked, int change)
        {
            ContactSide side1 = tracked.Side1;
            ContactSide side2 = tracked.Side2;

            if (side1.Character != null || side2.Character != null)
            {
                DeliverCharacterContactChange(tracked, change);
                return;
            }

            if (tracked.IsTrigger)
            {
                // PhysX told only the trigger shape's actor about a trigger pair.
                if (side1.Root != null && side1.Root.IsVolumeDetect)
                {
                    side1.Root.OnTriggerChangeSync(change, side2.Root);
                }

                if (side2.Root != null && side2.Root.IsVolumeDetect)
                {
                    side2.Root.OnTriggerChangeSync(change, side1.Root);
                }

                return;
            }

            if (change > 0)
            {
                AnalyzeForContactDebug(side1, side2, 1);
            }

            DeliverToSide(side1, side2, change);
            DeliverToSide(side2, side1, change);
        }

        private void DeliverToSide(in ContactSide ours, in ContactSide other, int change)
        {
            if (ours.IsTerrain) return;

            // Under contact debugging PhysX passed an object's contacts to the debugger instead.
            if (ours.Root.ContactDebugActive) return;

            if (other.IsTerrain)
            {
                ours.Root.OnGroundContactChangeSync(change, ours.Part);
            }
            else
            {
                ours.Root.OnPrimContactChangeSync(change, ours.Part, other.Root);
            }
        }

        private static readonly object TerrainDebugKey = new object();

        private void AnalyzeForContactDebug(in ContactSide side1, in ContactSide side2, uint pointCount)
        {
            if (!_contactDebugCollecting) return;

            bool side1Debugging = side1.Root != null && side1.Root.ContactDebugActive;
            bool side2Debugging = side2.Root != null && side2.Root.ContactDebugActive;

            // PhysX's OnContact ran once for each actor; each one in debugging counted the pair.
            if (side1Debugging)
            {
                ContactDebug.AnalyzeContactChange(DebugKeyOf(side1), DebugKeyOf(side2), (int)pointCount);
            }

            if (side2Debugging)
            {
                ContactDebug.AnalyzeContactChange(DebugKeyOf(side1), DebugKeyOf(side2), (int)pointCount);
            }
        }

        private static object DebugKeyOf(in ContactSide side)
        {
            return (object)side.Root ?? (object)side.Character ?? TerrainDebugKey;
        }

        /// <summary>
        /// A contact between a prim and an avatar's inner body began or ended: PhysX's contact
        /// between a prim and the controller's actor. The prim learns of it as a touch by the
        /// avatar and the avatar as a prim running into it (trigger pairs: only the
        /// volume-detect prim), once per part however many contacts the part has.
        /// </summary>
        private void DeliverCharacterContactChange(TrackedContact tracked, int change)
        {
            ContactSide ours = tracked.Side1.Character != null ? tracked.Side1 : tracked.Side2;
            ContactSide other = tracked.Side1.Character != null ? tracked.Side2 : tracked.Side1;

            // Inner bodies are kinematic: they meet neither the terrain nor each other.
            if (other.Root == null) return;

            if (!CountCharacterTouch(ours.Character, other.Part, change)) return;

            if (tracked.IsTrigger)
            {
                if (other.Root.IsVolumeDetect)
                {
                    other.Root.OnTriggerChangeSync(change, other.Part, ours.Character);
                }

                return;
            }

            if (change > 0)
            {
                AnalyzeForContactDebug(tracked.Side1, tracked.Side2, 1);
            }

            if (!other.Root.ContactDebugActive)
            {
                other.Root.OnCharacterBodyContactChangeSync(change, other.Part, ours.Character);
            }

            ours.Character.OnContactChangeSync(change, other.Part, other.Root);
        }

        /// <summary>
        /// Counts a contact between an avatar and a part. True when the part's first contact
        /// begins or its last one ends.
        /// </summary>
        private bool CountCharacterTouch(JoltCharacter character, JoltPrim part, int change)
        {
            (JoltCharacter, JoltPrim) key = (character, part);

            int count;
            _characterTouches.TryGetValue(key, out count);

            int updated = Math.Max(count + change, 0);
            if (updated == 0)
            {
                _characterTouches.Remove(key);
            }
            else
            {
                _characterTouches[key] = updated;
            }

            return (count == 0 && updated > 0) || (count > 0 && updated == 0);
        }

        /// <summary>
        /// Takes back, without an event, an avatar contact whose part or avatar left its body.
        /// The prim and the avatar clear their own records of it (ClearTrackedTouches,
        /// OnDeleted, ContactedCharacterDeleted), as under PhysX.
        /// </summary>
        private void ForgetCharacterTouch(TrackedContact tracked)
        {
            ContactSide ours = tracked.Side1.Character != null ? tracked.Side1 : tracked.Side2;
            ContactSide other = tracked.Side1.Character != null ? tracked.Side2 : tracked.Side1;

            if (other.Part != null)
            {
                CountCharacterTouch(ours.Character, other.Part, -1);
            }
        }

        /// <summary>
        /// Forgets the contacts of an avatar's inner body before it is destroyed. A prim
        /// resting on the avatar is woken.
        /// </summary>
        internal void ForgetContactsOf(JoltCharacter character)
        {
            ForgetContactsOf(character.InnerBody);

            List<(JoltCharacter, JoltPrim)> stale = new List<(JoltCharacter, JoltPrim)>();
            foreach ((JoltCharacter, JoltPrim) key in _characterTouches.Keys)
            {
                if (key.Item1 == character) stale.Add(key);
            }

            foreach ((JoltCharacter, JoltPrim) key in stale)
            {
                _characterTouches.Remove(key);
            }
        }

        /// <summary>
        /// Called when a prim begins asking for collision events: tells it about the touches it
        /// already has, as PhysX did by finding the pairs again (ResetFiltering) once their
        /// notification flags were set.
        /// </summary>
        internal void ReplayContactsSync(JoltPrim prim)
        {
            JoltPrim root = prim.IsChild ? prim.Parent : prim;
            if (root == null || !root.HasActor) return;

            HashSet<ContactKey> keys;
            if (!_contactsByBody.TryGetValue(root.Body.ID, out keys))
            {
                return;
            }

            List<TrackedContact> touching = new List<TrackedContact>(keys.Count);
            foreach (ContactKey key in keys)
            {
                TrackedContact tracked = _contacts[key];
                if (IsStillValid(tracked)) touching.Add(tracked);
            }

            foreach (TrackedContact tracked in touching)
            {
                bool ourSideIs1 = tracked.Side1.Root == root;
                ContactSide ours = ourSideIs1 ? tracked.Side1 : tracked.Side2;
                ContactSide other = ourSideIs1 ? tracked.Side2 : tracked.Side1;

                if (other.Character != null)
                {
                    prim.ReplayCharacterContactSync(ours.Part, other.Character, tracked.IsTrigger);
                }
                else
                {
                    prim.ReplayContactSync(ours.Part, other.Root, other.IsTerrain, tracked.IsTrigger);
                }
            }
        }

        #endregion
    }
}
