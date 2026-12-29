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

//
// This file contains functions that are part of the basic functionality of a physical 
// primitive object or group.
//

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Halcyon.Physics.Manager;
using Halcyon.Physics.Manager.Vehicle;
using Halcyon.Framework;
using System.Threading;
using log4net;
using System.Reflection;
using JoltPhysicsSharp;

namespace Halcyon.Physics
{
    public partial class JoltPrim : PhysicsActor, IDisposable
    {
        private static readonly ILog m_log
            = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>
        /// Tolerance for a change in acceleration before a terse update is generated
        /// </summary>
        private const float ACCEL_COMPARISON_TOLERANCE = 0.03f; //3%

        /// <summary>
        /// Tolerance for a change in angular velocity before a terse update is generated
        /// </summary>
        private const float ANGULAR_VELOCITY_COMPARISON_TOLERANCE = 0.05f; //5%

        private const float POS_ANGULAR_VEL_TOLERANCE = 0.01f;
        
        /// <summary>
        /// The maximum number of convex hulls that is allowed in a dynamic object
        /// </summary>
        public const int MAX_DYNAMIC_COMPLEXITY = 256;

        /// <summary>
        /// The minimum physical size for a dimension in a dynamic object. If a dynamic object
        /// has more than 1 dimension smaller than this number, it will not be allowed to become
        /// dynamic
        /// </summary>
        public const float MIN_SIZE_FOR_DYNAMIC = 0.009f;
        
        /// <summary>
        /// Percentage error by which we allow the center of mass to be off in any direction
        /// before calling the object unbalanced with respect to the root prim
        /// </summary>
        private const float CENTER_OF_MASS_POS_TOLERANCE = 0.01f;


        private const float NOMINAL_FPS = 64f;

        private const ulong MIN_KINEMATIC_UPDATE_FREQ = 1 * 60 * 1000;

        /// <summary>
        /// The maximum size of any dimension of an object before the object can not be made physical
        /// </summary>
        private const float MAX_PHSYICAL_DIMENSION = 128.0f;

        /// <summary>
        /// The threshold velocity at which positional velocity is used instead PhsyX velocity.
        /// This is used to dejitter objects pressed against other stationary objects or terrain.
        /// Set to 0.0 to turn this off (once PhysX is fixed).
        /// </summary>
        private const float THRESHOLD_JITTER_DETECT = 0.5f;
 
        
        /// <summary>
        /// Flags returned from the physactor velocity change checks during 
        /// simulation
        /// </summary>
        [Flags]
        private enum VelocityStatus
        {
            NoChange = 0,
            Changed = (1 << 0),
            Zeroed = (1 << 1),
            AngularChanged = (1 << 2),
            AngularPosChanged = (1 << 3)
        }

        [Flags]
        private enum DeleteActorFlags
        {
            None = 0,
            DestroyPrimaryMaterial = (1 << 0),
            UnrefChildShapes = (1 << 1),
            DestroyChildMaterials = (1 << 2),
            DestroyAll = DestroyPrimaryMaterial | UnrefChildShapes | DestroyChildMaterials
        }

        private JoltScene _scene;
        private PrimitiveBaseShape _pbs;
        private PhysicsShape _myShape;

        /// <summary>
        /// The Jolt body of this prim's object. Only a root prim has one (<see cref="HasActor"/>);
        /// a child prim is a part of its root's body. Plays the part of the PhysX actor.
        /// </summary>
        private BodyID _body;
        private bool _hasBody;

        /// <summary>
        /// Static, kinematic or dynamic. PhysX's RigidDynamic was a kinematic or dynamic body,
        /// its RigidStatic a static one.
        /// </summary>
        private MotionType _motionType;

        /// <summary>
        /// The shape holding every part of the object: this prim's shape and one sub-shape per
        /// child, each with its prim's <see cref="PartId"/> as user data.
        /// </summary>
        private MutableCompoundShape _compound;

        /// <summary>
        /// What the body holds: <see cref="_compound"/> with its centre of mass moved to the
        /// density-weighted one (<see cref="UpdateMassAndInertia"/>).
        /// </summary>
        private Shape _bodyShape;

        /// <summary>
        /// Identifies this prim's sub-shape in its object's compound shape, and its object's body
        /// (the body's user data is its root prim's id).
        /// </summary>
        internal readonly uint PartId = JoltScene.NewBodyOwnerId();

        private uint _localId;
        private LibreMetaverse.UUID _uuid;

        private float _positiondeltaz;
        private LibreMetaverse.Vector3 _lastposition;
        private LibreMetaverse.Vector3 _position;
        private LibreMetaverse.Quaternion _rotation;
        private LibreMetaverse.Vector3 _velocity;
        private LibreMetaverse.Vector3 _angularVelocity;
        private LibreMetaverse.Vector3 _acceleration;
        private Halcyon.Framework.Geom.Box _OBBobject = new Halcyon.Framework.Geom.Box(LibreMetaverse.Vector3.Zero, LibreMetaverse.Vector3.Zero);

        private float _mass;

        /// <summary>
        /// The mass of this prim's own shape at its own density (see <see cref="OwnMass"/>), set by <see cref="ComputeMassProperties"/> for the root and for every part in its compound.
        /// </summary>
        private volatile float _ownMass;

        private bool _isPhysical;
        private int _selectCount;

        private ulong _lastKinematicUpdate = 0;

        private ulong _lastAccelVelUpdate = 0;
        bool _wasSleeping = false;


        /// <summary>
        /// The root prim that we're linked to, or null if it is ourselves
        /// </summary>
        private JoltPrim _parentPrim = null;

        /// <summary>
        /// The latest request to link this prim to a root, from the call that asked until its command is done
        /// (linked, or given up because a prim was deleted), when <see cref="_parentPrim"/> takes over.
        /// Offsets set in between are sent to the requested root. A request ends only its own marker:
        /// <see cref="EndLinkRequest"/>.
        /// </summary>
        private LinkRequest _pendingLink = null;

        /// <summary>One call of <see cref="LinkToNewParent"/>: the root asked for.</summary>
        internal sealed class LinkRequest
        {
            public readonly JoltPrim Parent;

            public LinkRequest(JoltPrim parent)
            {
                Parent = parent;
            }
        }

        /// <summary>
        /// Shapes that we've absorbed from our children
        /// </summary>
        private Dictionary<JoltPrim, RelatedShapes> _childShapes = new Dictionary<JoltPrim, RelatedShapes>();

        /// <summary>
        /// The prims whose shapes are in our compound, by <see cref="PartId"/>, ourselves included
        /// </summary>
        private Dictionary<uint, JoltPrim> _shapeToPrimIndex = new Dictionary<uint, JoltPrim>();

        /// <summary>
        /// The number of convex hulls in our compound (PhysX counted a shape per hull)
        /// </summary>
        private int _totalComplexity;

        /// <summary>
        /// Whether the body is a sensor (volume detect); PhysX's trigger shape flag
        /// </summary>
        private bool _isSensor;

        /// <summary>
        /// Cached pose for the center of mass 
        /// </summary>
        private Pose _centerOfMassLocalPose;
        private bool _centerOfMassNearlyZero;

        /// <summary>
        /// Cached intertia tensor for this shape
        /// </summary>
        private LibreMetaverse.Vector3 _massSpaceInertiaTensor;

        /// <summary>
        /// Keeps tract of the number of touch points for this prim to other prims
        /// </summary>
        private Lazy<Dictionary<JoltPrim, int>> _touchCounts = new Lazy<Dictionary<JoltPrim, int>>();

        /// <summary>
        /// Keeps tract of the number of touch points for this prim to the ground
        /// </summary>
        private int _groundTouchCounts = 0;

        /// <summary>
        /// Keeps tract of the parts of this object each character touches (PhysX kept the parts' shapes)
        /// </summary>
        private Lazy<Dictionary<JoltCharacter, HashSet<JoltPrim>>> _avatarTouchCounts = new Lazy<Dictionary<JoltCharacter, HashSet<JoltPrim>>>();

        /// <summary>
        /// Keeps tract of the number of child prims that want collision notifications
        /// </summary>
        private int _numChildPrimsWantingCollisionNotification;

        /// <summary>
        /// For IDisposable
        /// </summary>
        private bool _disposed = false;

        /// <summary>
        /// Provides consistency to a read or write of terse update properties 
        /// </summary>
        private object _terseConsistencyLock = new object();

        /// <summary>
        /// Whether or not the angular velocity of this body should be used
        /// in the terse updates going to the client
        /// </summary>
        private bool _useAngularVelocity = true;

        /// <summary>
        /// Whether or not this prim is frozen in place with its state in tact.
        /// Used when moving a physactor between regions
        /// </summary>
        private bool _suspended = false;

        /// <summary>
        /// The time physics was suspended
        /// </summary>
        private ulong _suspendedOn = 0;

        /// <summary>
        /// How many more frames we should continue killing contacts
        /// </summary>
        private uint _contactsKilledFor = 0;

        /// <summary>
        /// How much longer CCD is suspended for this prim (0 = not suspended)
        /// </summary>
        private uint _ccdSuspendedFor = 0;

        /// <summary>
        /// Prims we're watching for deletions. Tracked because we need to unbind from their handlers if we're deleted
        /// </summary>
        private Lazy<List<JoltPrim>> _primsBeingWatchedForDeletes = new Lazy<List<JoltPrim>>();

        /// <summary>
        /// Vehicle simulation entrypoint
        /// </summary>
        private Vehicle.VehicleDynamics _vehicleDynamics;


        internal Dictionary<JoltPrim, RelatedShapes> ChildShapes
        {
            get { return _childShapes; }
        }

        /// <summary>
        /// The body of this prim's object, valid when <see cref="HasActor"/>
        /// </summary>
        internal BodyID Body
        {
            get { return _body; }
        }

        /// <summary>
        /// Whether we have a body that is kinematic or dynamic: what PhysX called a dynamic
        /// actor, whether or not its kinematic flag was set
        /// </summary>
        internal bool HasDynActor
        {
            get { return _hasBody && _motionType != MotionType.Static; }
        }

        internal bool IsKinematic
        {
            get { return _hasBody && _motionType == MotionType.Kinematic; }
        }

        /// <summary>The body's velocity: PhysX's RigidDynamic.LinearVelocity, for the vehicle code.</summary>
        internal LibreMetaverse.Vector3 BodyLinearVelocity
        {
            get { return PhysUtil.JoltVectorToOmv(Bodies.GetLinearVelocity(_body)); }
        }

        /// <summary>PhysX's RigidDynamic.AngularVelocity, for the vehicle code.</summary>
        internal LibreMetaverse.Vector3 BodyAngularVelocity
        {
            get { return PhysUtil.JoltVectorToOmv(Bodies.GetAngularVelocity(_body)); }
        }

        /// <summary>
        /// The principal moments of inertia (PhysX's MassSpaceInertiaTensor), as computed by
        /// <see cref="UpdateMassAndInertia"/>.
        /// </summary>
        internal LibreMetaverse.Vector3 MassSpaceInertiaTensor
        {
            get { return _massSpaceInertiaTensor; }
        }

        /// <summary>
        /// Whether the body may fall asleep. PhysX's vehicles set a sleep threshold of zero to stay
        /// awake; that is this, false.
        /// </summary>
        internal void SetAllowSleeping(bool allow)
        {
            if (!_hasBody) return;

            BodyLockInterface locks = _scene.World.System.BodyLockInterface;
            BodyLockWrite bodyLock;
            locks.LockWrite(_body, out bodyLock);
            try
            {
                if (bodyLock.Succeeded)
                    bodyLock.Body.AllowSleeping = allow;
            }
            finally
            {
                locks.UnlockWrite(bodyLock);
            }
        }

        private BodyInterface Bodies
        {
            get { return _scene.World.Bodies; }
        }

        /// <summary>
        /// Returns the primary physics shape for this actor
        /// </summary>
        internal PhysicsShape PhyShape
        {
            get { return _myShape; }
        }

        /// <summary>
        /// Indicates whether or not this prim actually is in charge of an actor.
        /// Prims lose their physical actor shapes when they become the child
        /// in a prim group
        /// </summary>
        internal bool HasActor
        {
            get { return _hasBody; }
        }

        /// <summary>
        /// Returns whether or not this prim is just a surrgate placeholder for
        /// a physactor parent
        /// </summary>
        internal bool IsChild
        {
            get { return !_hasBody; }
        }

        /// <summary>
        /// Returns the parent of this prim if it is set. This is set when a prim
        /// has been linked to a parent 
        /// </summary>
        internal JoltPrim Parent
        {
            get { return _parentPrim; }
            set { _parentPrim = value; }
        }

        private PhysicsProperties _properties = null;
        public IPhysicsProperties Properties
        {
            get
            {
                return _properties;
            }
        }

        internal PhysicsProperties JoltProperties
        {
            get
            {
                return _properties;
            }
        }

        public override bool Disposed
        {
            get
            {
                return _disposed;
            }
        }
        
        /// <summary>
        /// Returns whether or not this object wants to have gravity turned on.
        /// An object may not want gravity if it is 1.0 buoyant, or if it has
        /// a move target
        /// </summary>
        private bool WantsGravity
        {
            get
            {
                if (_properties.MoveTargetTau > 0.0f || _hoverDisableGravity || _grabDisableGravity)
                {
                    return false;
                }

                // under the air model with no scripted buoyancy the weight trim and the air's buoyancy make the gravity factor, which may be 0 or less (a balloon): gravity stays on
                if (UsesPhysicalBuoyancy)
                {
                    return true;
                }

                float DG = -_properties.Buoyancy + _properties.Material.GravityMultiplier;
                return DG != 0.0;
            }
        }

        private CollisionGroupFlag _collisionGroup;
        internal CollisionGroupFlag CollisionGrp
        {
            get
            {
                return _collisionGroup;
            }
        }

        /// <summary>
        /// Returns the total physics complexity of this actor
        /// </summary>
        public int TotalComplexity
        {
            get
            {
                return _totalComplexity;
            }
        }

        public bool IsVolumeDetect
        {
            get
            {
                return _hasBody && _isSensor;
            }
        }

        public IMaterial PrimMaterial
        {
            get
            {
                lock (_properties)
                {
                    return _properties.Material;
                }
            }
        }

        /// <summary>
        /// Half the size of the world-space bounding box of this prim's object
        /// </summary>
        internal LibreMetaverse.Vector3 WorldExtents
        {
            get
            {
                if (HasActor)
                {
                    return GetWorldBounds().Extents;
                }
                else
                {
                    return _parentPrim.GetWorldBounds().Extents;
                }
            }
        }

        /// <summary>
        /// The world-space bounding box of our body, as PhysX's WorldBounds
        /// </summary>
        internal WorldBounds GetWorldBounds()
        {
            BoundingBox bounds = default(BoundingBox);

            BodyLockInterface locks = _scene.World.System.BodyLockInterface;
            BodyLockRead bodyLock;
            locks.LockRead(_body, out bodyLock);
            try
            {
                if (bodyLock.Succeeded)
                    bounds = bodyLock.Body.WorldSpaceBounds;
            }
            finally
            {
                locks.UnlockRead(bodyLock);
            }

            return new WorldBounds
            {
                Center = PhysUtil.JoltVectorToOmv((bounds.Min + bounds.Max) * 0.5f),
                Extents = PhysUtil.JoltVectorToOmv((bounds.Max - bounds.Min) * 0.5f),
            };
        }

        /// <summary>
        /// An axis-aligned box in the world: PhysX's Bounds3
        /// </summary>
        internal struct WorldBounds
        {
            public LibreMetaverse.Vector3 Center;

            /// <summary>Half the size on each axis</summary>
            public LibreMetaverse.Vector3 Extents;
        }

        /// <summary>
        /// Called when this prim is deleted
        /// </summary>
        public event Action<JoltPrim> OnDeleted;


        internal JoltPrim(JoltScene scene, PrimitiveBaseShape baseShape, LibreMetaverse.Vector3 pos,
            LibreMetaverse.Quaternion rotation, PhysicsShape myShape, JoltActor myActor,
            bool isPhysical, IPhysicsProperties properties, CollisionGroupFlag collisionGroup)
            : this(null, scene, baseShape, pos, rotation, myShape, myActor, isPhysical, properties, collisionGroup)
        {
            
        }

        internal JoltPrim(JoltPrim parent, JoltScene scene, PrimitiveBaseShape baseShape, LibreMetaverse.Vector3 pos,
            LibreMetaverse.Quaternion rotation, PhysicsShape myShape, JoltActor myActor,
            bool isPhysical, IPhysicsProperties properties, CollisionGroupFlag collisionGroup)
        {
            _parentPrim = parent;
            _scene = scene;
            _pbs = baseShape;
            _position = pos;
            _rotation = rotation;
            _isPhysical = isPhysical;
            _properties = (PhysicsProperties)properties;
            _collisionGroup = collisionGroup;

            this.AssignActor(myActor, myShape, _isPhysical, DeleteActorFlags.None);

            if (_properties.VehicleProps != null && _properties.VehicleProps.Type != VehicleType.None)
            {
                //init dynamics
                CheckCreateVehicleDynamics();
            }
        }

        private void AssignActor(JoltActor myActor, PhysicsShape newShape, bool isPhysical, DeleteActorFlags flags)
        {
            bool hadBody = _hasBody;
            BodyID oldBody = _body;
            MutableCompoundShape oldCompound = _compound;
            Shape oldBodyShape = _bodyShape;
            PhysicsShape oldShape = null;
            
            if (newShape != null)
            {
                oldShape = _myShape;
                _myShape = newShape;
            }

            bool wasPhysical = _isPhysical;
            _isPhysical = isPhysical;

            if (myActor != null)
            {
                //our own shape goes into a new compound; children are combined into it afterwards
                _compound = CreateCompound();
                AddPartShape(_compound, this, _myShape, LibreMetaverse.Vector3.Zero, LibreMetaverse.Quaternion.Identity);

                _bodyShape = new OffsetCenterOfMassShape(System.Numerics.Vector3.Zero, _compound);
                _motionType = myActor.MotionType;
                _body = JoltActorFactory.CreateBody(_scene, myActor, _bodyShape, PartId);   //add to jolt world
                _hasBody = true;
                _isSensor = false;
                _dampingOff = false;   // a new body has Jolt's defaults
                _scene.RegisterBody(this);
            }
            else
            {
                _hasBody = false;
                _compound = null;
                _bodyShape = null;
            }

            this.DeleteActor(hadBody, oldBody, oldCompound, oldBodyShape, oldShape, wasPhysical, flags);

            if (_hasBody)
            {
                this.IndexAndConfigurePrimaryShapes();

                if (HasDynActor) UpdateMassAndInertia();
            }

            ClearForcesAndSendUpdate();
            ChangeGravityIfNeeded();
        }

        private static MutableCompoundShape CreateCompound()
        {
            using (MutableCompoundShapeSettings settings = new MutableCompoundShapeSettings())
            {
                return new MutableCompoundShape(settings);
            }
        }

        /// <summary>
        /// Adds a prim's shape to a compound at the prim's pose relative to the root, tagged with
        /// the prim's part id. A null shape adds nothing, as PhysX attached no shapes for it.
        /// </summary>
        /// <returns>Whether a sub-shape was added</returns>
        private static bool AddPartShape(MutableCompoundShape compound, JoltPrim prim, PhysicsShape shape,
            LibreMetaverse.Vector3 localPos, LibreMetaverse.Quaternion localRot)
        {
            if (shape == null || shape.JoltShape == null) return false;

            compound.AddShape(PhysUtil.OmvVectorToJolt(localPos), PhysUtil.OmvRotationToJolt(localRot), shape.JoltShape, prim.PartId);
            return true;
        }

        /// <summary>
        /// The index of a part's sub-shape in our compound, or -1. Indexes shift when a sub-shape
        /// is removed, so they are looked up, never kept.
        /// </summary>
        private int FindPartIndex(JoltPrim prim)
        {
            uint count = JoltWorld.GetCompoundSubShapeCount(_compound);
            for (uint i = 0; i < count; i++)
            {
                if (JoltWorld.GetCompoundSubShapeUserData(_compound, i) == prim.PartId)
                    return (int)i;
            }

            return -1;
        }

        private void ClearForces()
        {
            _velocity = LibreMetaverse.Vector3.Zero;
            _angularVelocity = LibreMetaverse.Vector3.Zero;
            _acceleration = LibreMetaverse.Vector3.Zero;
        }

        private void ClearForcesAndSendUpdate()
        {
            ClearForces();
            RequestPhysicsTerseUpdate();
        }

        private void IndexAndConfigurePrimaryShapes()
        {
            _shapeToPrimIndex.Add(PartId, this);
            _totalComplexity = _myShape == null ? 0 : _myShape.Complexity;

            // The collision group is applied by the contact callback from the parts' groups,
            // not written into each shape.
        }

        private void ReassignActors(PhysicsShape shape, JoltActor actor, Dictionary<JoltPrim, RelatedShapes> newChildShapes, bool isPhysical)
        {
            OBBobject = null;

            //all bets are off for collision data, our actor has changed. Reset.
            ClearTrackedTouches();

            DeleteActorFlags flags = DeleteActorFlags.None;
            bool wasVd = IsVolumeDetect;

            if (newChildShapes != null)
            {
                //we are reassigning our children, so existing materials are still valid, but
                //the old shapes are not
                flags |= DeleteActorFlags.UnrefChildShapes;
            }
            else
            {
                newChildShapes = _childShapes;
                _childShapes = new Dictionary<JoltPrim, RelatedShapes>();
            }

            this.AssignActor(actor, shape, isPhysical, flags);     //reassign member vars and remove old actor if exists
            
            if (newChildShapes != null)
            {
                foreach (KeyValuePair<JoltPrim, RelatedShapes> kvp in newChildShapes)
                {
                    this.CombineChildShape(kvp.Value.ChildShape, kvp.Key, kvp.Key.Position, kvp.Key.Rotation, true);
                }

                UpdateMassAndInertia();
                ReportLeftOutChildren();
            }

            //make sure this is the last step so that all of our child shapes have been registered
            if (_properties.WantsCollisionNotification) this.EnableCollisionEventsSync();

            this.DynamicsPostcheck();

            if (wasVd)
            {
                SetVolumeDetectSync(wasVd);
            }
        }

        private void ClearTrackedTouches()
        {
            if (_touchCounts.IsValueCreated)
            {
                List<KeyValuePair<JoltPrim, int>> touches = new List<KeyValuePair<JoltPrim, int>>(_touchCounts.Value.Count);
                
                //we need to make a copy because ProcessContactChange will modify the touchCounts collection
                //which would break iteration
                foreach (var touchKvp in _touchCounts.Value)
                {
                    touches.Add(touchKvp);
                }

                foreach (var touchKvp in touches)
                {
                    this.ProcessContactChange(-touchKvp.Value, this, touchKvp.Key);
                }

                _touchCounts.Value.Clear();
            }

            if (_avatarTouchCounts.IsValueCreated)
            {
                List<KeyValuePair<JoltCharacter, HashSet<JoltPrim>>> touches = new List<KeyValuePair<JoltCharacter, HashSet<JoltPrim>>>(_avatarTouchCounts.Value.Count);
                
                //we need to make a copy because ProcessContactChange will modify the touchCounts collection
                //which would break iteration
                foreach (var touchKvp in _avatarTouchCounts.Value)
                {
                    touches.Add(touchKvp);
                }

                foreach (var avTouch in touches)
                {
                    this.TerminateAvatarContacts(avTouch.Key);
                }

                _avatarTouchCounts.Value.Clear();
            }

            foreach (var childPrim in _childShapes.Keys)
            {
                childPrim.ClearTrackedTouches();
            }
        }

        private void DeleteActor(bool hadBody, BodyID oldBody, MutableCompoundShape oldCompound, Shape oldBodyShape,
            PhysicsShape oldShape, bool wasPhysical, DeleteActorFlags flags)
        {
            if (hadBody)
            {
                if (_touchCounts.IsValueCreated)
                {
                    SendCollisionEndToContactedObjects();
                    _touchCounts.Value.Clear();
                }

                // PhysX invalidated the cache of every controller touching this prim here, to work
                // around PhysX bugs; a Jolt controller finds its contacts afresh on every move.

                //a replacement body has already been registered under our id
                if (!_hasBody) _scene.UnregisterBody(this);
                Bodies.RemoveAndDestroyBody(oldBody);
                _scene.ForgetContactsOf(oldBody);

                // The body held its own references to these.
                oldBodyShape.Dispose();
                oldCompound.Dispose();

                // DestroyPrimaryMaterial and DestroyChildMaterials freed PhysX materials; a
                // Material is plain data now.

                //unref our old shape
                if (oldShape != null)
                {
                    _scene.MeshingStageImpl.UnrefShape(oldShape, wasPhysical);

                    if ((flags & DeleteActorFlags.UnrefChildShapes) != 0)
                    {
                        //unref child shapes
                        foreach (RelatedShapes childShapes in _childShapes.Values)
                        {
                            _scene.MeshingStageImpl.UnrefShape(childShapes.ChildShape, wasPhysical);
                        }
                    }
                }

                //everyone watching us for delete should be informed
                Action<JoltPrim> onDel = this.OnDeleted;
                if (onDel != null)
                {
                    onDel(this);
                    foreach (Action<JoltPrim> act in onDel.GetInvocationList())
                    {
                        onDel -= act;
                    }
                }

                if (_primsBeingWatchedForDeletes.IsValueCreated)
                {
                    foreach (var prim in _primsBeingWatchedForDeletes.Value)
                    {
                        prim.OnDeleted -= new Action<JoltPrim>(other_OnDeleted);
                    }

                    _primsBeingWatchedForDeletes = new Lazy<List<JoltPrim>>();
                }

                //no matter if we're unreffing or not, the actual child shape list is now invalid becase
                //these shapes were part of our old actor
                _childShapes.Clear();
                _shapeToPrimIndex.Clear();
                _totalComplexity = 0;
            }
        }

        private void SendCollisionEndToContactedObjects()
        {
            if (_touchCounts.IsValueCreated)
            {
                foreach (JoltPrim prim in _touchCounts.Value.Keys)
                {
                    prim.ContactedActorDeleted(this);
                }
            }
        }

        private void ContactedActorDeleted(JoltPrim deletedActor)
        {
            if (_disposed) return;

            if (this.HasActor)
            {
                this.ContactedActorDeleted(deletedActor, this);
            }
            else
            {
                _parentPrim.ContactedActorDeleted(deletedActor, this);
            }
        }

        private void ContactedActorDeleted(JoltPrim deletedActor, JoltPrim ourActor)
        {
            if (!_touchCounts.IsValueCreated) return;

            int touchCount;
            if (_touchCounts.Value.TryGetValue(deletedActor, out touchCount))
            {
                ProcessContactChange(-touchCount, ourActor, deletedActor);
            }
        }

        public LibreMetaverse.Vector3 Size
        {
            get
            {
                return _pbs.Scale;
            }
            set
            {
                throw new NotSupportedException("You can not set the size of a prim physactor directly. Instead, change the size of the parent prim");
            }
        }

        public Halcyon.Framework.PrimitiveBaseShape Shape
        {
            set 
            {
                _pbs = value;
                _scene.AddPhysicsActorTaint(this, TaintType.ChangedShape);
            }
            get 
            { 
                return _pbs; 
            }
        }

        public override uint LocalID
        {
            set { _localId = value; }
            get { return _localId; }
        }

        public override LibreMetaverse.UUID Uuid
        {
            set { _uuid = value; }
            get { return _uuid; }
        }

        public bool Selected
        {
            set 
            {
                if (value)
                {
                    if (Interlocked.Increment(ref _selectCount) == 1 && _isPhysical)
                    {
                        if (this.HasActor) _scene.QueueCommand(new Commands.SetKinematicCmd(this, true));
                    }
                }
                else
                {
                    int resultCount = Interlocked.Decrement(ref _selectCount);
                    if (resultCount == -1)
                    {
                        //this can happen when you delink a child part from a group,
                        //we need to reset to zero
                        resultCount = Interlocked.Increment(ref _selectCount);
                    }

                    if (resultCount == 0 && _isPhysical)
                    {
                        if (this.HasActor) _scene.QueueCommand(new Commands.SetKinematicCmd(this, false));
                    }
                }
            }

            get
            {
                return _selectCount > 0;
            }
        }

        public void CrossingFailure()
        {
            CrossingFailure(null);
        }

        /// <summary>
        /// A crossing that did not happen (ADR 0050 point 7): the object is put back inside the region, as <see cref="CrossingFailure()"/> does, and the characters that ride it are moved by the same displacement in the same command,
        /// so that they stay on its deck.
        /// </summary>
        public void CrossingFailure(IReadOnlyList<JoltCharacter> riders)
        {
           _scene.QueueCommand(
               new Commands.GenericSyncCmd(this,
                   (JoltScene scene) => 
                       {
                           if (!HasActor) return;

                           LibreMetaverse.Vector3 newPos = _position;
                           LibreMetaverse.Vector3 extents = GetWorldBounds().Extents;
                           //place this object back into the region
                           if (_position.X > Constants.RegionSize - 1)
                           {
                               newPos = newPos.WithX(Constants.RegionSize - 1 - extents.X);
                           }
                           else if (_position.X <= 0f)
                           {
                               newPos = newPos.WithX(extents.X);
                           }

                           if (_position.Y > Constants.RegionSize - 1)
                           {
                               newPos = newPos.WithY(Constants.RegionSize - 1 - extents.Y);
                           }
                           else if (_position.Y <= 0f)
                           {
                               newPos = newPos.WithY(extents.Y);
                           }

                           //also make sure Z is above ground
                           float groundHeight = _scene.TerrainChannel.CalculateHeightAt(newPos.X, newPos.Y);
                           if (newPos.Z - extents.Z < groundHeight)
                           {
                               newPos = newPos.WithZ(groundHeight + extents.Z + 0.1f);
                           }

                           // The riders go by the same displacement, in this same command
                           if (riders != null)
                           {
                               // From where the body is now, not from the cached position: a second call (the object put back twice for two reasons) moves the riders by nothing more
                               LibreMetaverse.Vector3 displacement = newPos - (HasDynActor ? PhysUtil.JoltVectorToOmv(Bodies.GetPosition(_body)) : _position);
                               foreach (JoltCharacter rider in riders) rider.DisplaceSync(displacement);
                           }

                           if (HasDynActor)
                           {
                               bool wasKinematic = IsKinematic;

                               Bodies.SetPositionAndRotation(_body, PhysUtil.OmvVectorToJolt(newPos), PhysUtil.OmvRotationToJolt(_rotation), Activation.DontActivate);
                               _velocity = LibreMetaverse.Vector3.Zero;
                               _angularVelocity = LibreMetaverse.Vector3.Zero;

                               if (!wasKinematic)
                               {
                                   Bodies.SetLinearAndAngularVelocity(_body, System.Numerics.Vector3.Zero, System.Numerics.Vector3.Zero);
                                   Bodies.DeactivateBody(_body);
                               }
                           }
                       }
            ));
        }

        public void ForceAboveParcel(float height)
        {
            _scene.QueueCommand(
                new Commands.GenericSyncCmd(this,
                    (JoltScene scene) =>
                    {
                        LibreMetaverse.Vector3 newPos = _position;
                        //place this object back above the parcel
                        newPos = newPos.WithZ(height);

                        if (HasDynActor)
                        {
                            Bodies.SetPositionAndRotation(_body, PhysUtil.OmvVectorToJolt(newPos), PhysUtil.OmvRotationToJolt(_rotation), Activation.Activate);
                        }
                    }
             ));
        }

        public IMaterial GetMaterial()
        {
            lock (_properties)
            {
                return _properties.Material;
            }
        }
        public void SetMaterial(LibreMetaverse.Material materialEnum, bool applyToObject)
        {
            Material material = (Material)Material.FindImpl(materialEnum);
            _scene.QueueCommand(new Commands.SetMaterialCmd(this, material, applyToObject, MaterialChanges.All));
        }

        public void SetMaterial(IMaterial materialDesc, bool applyToObject, MaterialChanges changes)
        {
            _scene.QueueCommand(new Commands.SetMaterialCmd(this, materialDesc, applyToObject, changes));
        }

        //public void SetMaterial(IMaterial 

        public void LinkToNewParent(PhysicsActor obj, LibreMetaverse.Vector3 localPos, LibreMetaverse.Quaternion localRot)
        {
            lock (_terseConsistencyLock)
            {
                _position = localPos;
                _rotation = localRot;
            }

            _scene.QueueCommand(CreateLinkCommand((JoltPrim)obj, localPos, localRot));
        }

        /// <summary>Whether a link to a new parent has been asked for and is not done (or failed) yet.</summary>
        internal bool IsBeingLinked
        {
            get { return Volatile.Read(ref _pendingLink) != null; }
        }

        /// <summary>
        /// The command that links this prim to a parent; marks the prim as being linked until the command is done.
        /// Not queued: <see cref="LinkToNewParent"/> queues it.
        /// </summary>
        internal Commands.PrepChildPrimAndLinkCmd CreateLinkCommand(JoltPrim parent, LibreMetaverse.Vector3 localPos, LibreMetaverse.Quaternion localRot)
        {
            LinkRequest request = new LinkRequest(parent);
            Volatile.Write(ref _pendingLink, request);

            // the root holds its mass back until the request is done (the command releases it, whatever comes of it)
            parent.AddLinkHold();
            return new Commands.PrepChildPrimAndLinkCmd(parent, this, localPos, localRot, request);
        }

        /// <summary>
        /// The command for <paramref name="request"/> is done, whatever came of it: if it is still the latest request its
        /// marker is cleared, and if a later request has replaced it that one's stays.
        /// </summary>
        internal void EndLinkRequest(LinkRequest request)
        {
            Interlocked.CompareExchange(ref _pendingLink, null, request);
        }

        public void DelinkFromParent(LibreMetaverse.Vector3 newWorldPosition, LibreMetaverse.Quaternion newWorldRotation)
        {
            lock (_terseConsistencyLock)
            {
                _position = newWorldPosition;
                _rotation = newWorldRotation;
            }

            // A prim that is being linked is a child already as far as the caller can tell (see UpdateOffsetPosition): its parent is the root it was asked to be linked to, until the link
            // is done, and the unlink waits behind the link like every command for the prim. (Reading only _parentPrim, which the link sets when it runs on the simulation thread, threw
            // for an unlink made a moment after the link.)
            LinkRequest request = Volatile.Read(ref _pendingLink);
            JoltPrim parent = request != null ? request.Parent : _parentPrim;
            if (parent == null)
                return;   // not a child of anything: nothing to undo

            _scene.QueueCommand(new Commands.UnlinkFromParentCmd(this, parent, newWorldPosition, newWorldRotation));
        }

        public LibreMetaverse.Vector3 GetLockedAngularMotion()
        {
            lock (_properties)
            {
                return _properties.LockedAxes;
            }
        }

        public void LockAngularMotion(LibreMetaverse.Vector3 axis)
        {
            lock (_properties)
            {
                _properties.LockedAxes = axis;
            }

            _scene.QueueCommand(new Commands.GenericSyncCmd(this, scene => ApplyAxisLockSync()));
        }

        /// <summary>
        /// Applies the axis lock as it now is: the scene keeps this prim's locked axes clear of turn
        /// from here on, and what turn it had about them is taken away at once.
        /// </summary>
        private void ApplyAxisLockSync()
        {
            LibreMetaverse.Vector3 locked;
            lock (_properties)
            {
                locked = _properties.LockedAxes;
            }

            _scene.AxisLockChanged(this, locked.X != 0f || locked.Y != 0f || locked.Z != 0f);

            if (IsFreeDynamic) DoAxisLock(0f, 0);
        }

        public override LibreMetaverse.Vector3 Position
        {
            get
            {
                lock (_terseConsistencyLock)
                {
                    return _position;
                }
            }
            set
            {
                if (!AcceptPosition(ref value)) return;

                lock (_terseConsistencyLock)
                {
                    _position = value;
                }

                if (HasActor)
                {
                    _scene.QueueCommand(new Commands.SetPositionCmd(this, value));
                }
                else
                {
                    this.UpdateOffsetPosition(_position, _rotation);
                }
            }
        }

        public float Mass
        {
            get 
            { 
                if (HasDynActor)
                {
                    return _mass;
                }
                else
                {
                    return float.PositiveInfinity;
                }
            }
        }

        public LibreMetaverse.Vector3 Force
        {
            get
            {
                LibreMetaverse.Vector3 force = LibreMetaverse.Vector3.Zero;
                bool isLocal = false;

                lock (_properties)
                {
                    force = _properties.Force;
                    isLocal = _properties.ForceIsLocal;
                }

                if (!isLocal)
                {
                    return force;
                }
                else
                {
                    return force * _rotation;
                }
            }
        }

        public LibreMetaverse.Vector3 ConstantForce
        {
            get
            {
                LibreMetaverse.Vector3 force = LibreMetaverse.Vector3.Zero;

                lock (_properties)
                {
                    force = _properties.Force;
                }

                return force;
            }
        }

        public bool ConstantForceIsLocal
        {
            get
            {
                bool isLocal = false;

                lock (_properties)
                {
                    isLocal = _properties.ForceIsLocal;
                }

                return isLocal;
            }
        }

        public Halcyon.Framework.Geom.Box OBBobject
        {
            get
            {
                lock (_terseConsistencyLock)
                {
                    return _OBBobject;
                }
            }
            set
            {
                lock (_terseConsistencyLock)
                {
                    _OBBobject = value;
                }
            }
        }

        public void SetVolumeDetect(bool volumeDetect)
        {
            lock (_properties)
            {
                _properties.VolumeDetectActive = volumeDetect;
            }

            _scene.QueueCommand(new Commands.ChangeVolumeDetectCmd(this, volumeDetect));
        }

        public LibreMetaverse.Vector3 CenterOfMass
        {
            get 
            {
                return _centerOfMassLocalPose.Position; 
            }
        }

        public override LibreMetaverse.Vector3 Velocity
        {
            get
            {
                lock (_terseConsistencyLock)
                {
                    return _velocity;
                }
            }
            set
            {
            }
        }

        private LibreMetaverse.Vector3 GroupVelocity
        {
            get
            {
                if (HasActor)
                {
                    return _velocity;
                }
                else
                {
                    if (_parentPrim != null)
                    {
                        return _parentPrim._velocity;
                    }
                }

                return LibreMetaverse.Vector3.Zero;
            }
        }

        public LibreMetaverse.Vector3 Torque
        {
            get
            {
                lock (_properties)
                {
                    return _properties.Torque;
                }
            }
            set
            {
                // llSetTorque: acts every step until it is set to zero, as the constant force does (Second Life, check 72: a hovering cube given a torque turned faster and faster).
                _scene.QueueCommand(new Commands.AddForceCmd(this, value, ForceType.ConstantGlobalAngularForce));
            }
        }

        public LibreMetaverse.Vector3 Acceleration
        {
            get { return _acceleration; }
        }

        public override LibreMetaverse.Quaternion Rotation
        {
            get
            {
                lock (_terseConsistencyLock)
                {
                    return _rotation;
                }
            }
            set
            {
                if (!AcceptRotation(ref value)) return;

                lock (_terseConsistencyLock)
                {
                    _rotation = value;
                }

                if (HasActor)
                {
                    _scene.QueueCommand(new Commands.SetRotationCmd(this, value));
                }
                else
                {
                    this.UpdateOffsetPosition(_position, _rotation);
                }
            }
        }

        internal LibreMetaverse.Quaternion RotationUnsafe
        {
            get
            {
                return _rotation;
            }
        }

        public override ActorType PhysicsActorType
        {
            get
            {
                return ActorType.Prim;
            }
        }

        public override bool IsPhysical
        {
            get
            {
                return _isPhysical;
            }
        }

        public bool FloatOnWater
        {
            set {  }
        }

        public LibreMetaverse.Vector3 AngularVelocity
        {
            get
            {
                return _angularVelocity;
            }
            set
            {
                _angularVelocity = value;
                _scene.QueueCommand(new Commands.AddForceCmd(this, value, ForceType.AngularVelocityTarget));
            }
        }

        public LibreMetaverse.Vector3 AngularVelocityTarget
        {
            get
            {
                lock (_properties)
                {
                    return _properties.AngularVelocityTarget;
                }
            }
            set
            {
                lock (_properties)
                {
                    _properties.AngularVelocityTarget = value;
                }

                _scene.QueueCommand(new Commands.AddForceCmd(this, value, ForceType.AngularVelocityTarget));
            }
        }

        public float Buoyancy
        {
            get
            {
                lock (_properties)
                {
                    return _properties.Buoyancy; 
                }
            }
            set
            {
                _scene.QueueCommand(new Commands.SetBuoyancyCmd(this, value));
            }
        }

        /// <summary>
        /// Returns whether or not we have a dynamic actor and that actor is not currently kinematic
        /// </summary>
        /// <returns></returns>
        private bool IsFreeDynamic
        {
            get
            {
                return _hasBody && _motionType == MotionType.Dynamic;
            }
        }

        public void AddForce(LibreMetaverse.Vector3 force, ForceType ftype)
        {
            _scene.QueueCommand(new Commands.AddForceCmd(this, force, ftype));
        }

        public void AddAngularForce(LibreMetaverse.Vector3 force, ForceType ftype)
        {
            _scene.QueueCommand(new Commands.AddForceCmd(this, force, ftype));
        }

        public void SubscribeCollisionEvents(int ms)
        {
            _scene.QueueCommand(new Commands.EnableCollisionEventsCmd(this, true));
        }

        public void UnSubscribeEvents()
        {
            _scene.QueueCommand(new Commands.EnableCollisionEventsCmd(this, false));
        }

        public bool SubscribedEvents()
        {
            return _properties.WantsCollisionNotification;
        }

        public void DoCollisionRepeats(float timeStep, uint ticksSinceLastSimulate, uint frameNum)
        {
            //repeat collision notifications every 4 frames (7.5 fps nominal)
            if (_properties.WantsCollisionNotification)
            {
                ReportContinuingCollisions();
            }
        }

        public void SyncWithPhysics(float timeStep, uint ticksSinceLastSimulate, uint frameNum)
        {

            if (HasDynActor && _parentPrim == null)
            {
                
                if (frameNum != 0)
                {
                    if (_contactsKilledFor != 0 && IsFreeDynamic)
                    {
                        if (_contactsKilledFor == CONTACTS_STAY_DEAD_FRAMES)
                        {
                            //this is the first kill contact frame, try to depenetrate
                            AddDepenetrationForce();
                        }

                        if (--_contactsKilledFor == 1)
                        {
                            //1 indicates that this is the last frame and we need to restore processing
                            RestoreContactProcessing();
                        }
                    }

                    if (_ccdSuspendedFor != 0 && IsFreeDynamic)
                    {
                        if (--_ccdSuspendedFor == 1)
                        {
                            //1 indicates that this is the last frame and we need to restore processing
                            EnableCCD();
                        }
                        
                    }
                }

                bool isSleeping = !Bodies.IsActive(_body);
                if (isSleeping && (KeepFloatingBodyAwake() || WakeIfTheWindPushesHarderThanWhatHolds())) isSleeping = false;
                if ((isSleeping && _wasSleeping) || _suspended)
                {
                    //actor is still asleep, ignore
                    return;
                }

                if (IsFreeDynamic && KeepOutOfTheGround()) isSleeping = false;

                _wasSleeping = isSleeping;

                VelocityStatus velChanged;
                LibreMetaverse.Vector3 posDiff;
                lock (_terseConsistencyLock)
                {
                    posDiff = CheckSyncPosition();
                    CheckSyncRotation();
                    RecordPace(timeStep);

                    if (isSleeping)
                    {
                        ClearForces();
                        velChanged = VelocityStatus.Changed;
                    }
                    else
                    {
                        velChanged = CheckSyncVelocity(posDiff);
                    }
                }

                if (WantsATerseUpdate(velChanged, isSleeping, timeStep))
                {
                    //Console.Out.WriteLine("Pos {0}, Rot {1}, Vel {2}", posChanged, rotChanged, velChanged);
                    RequestPhysicsTerseUpdate();
                }

                if (timeStep > 0.0f)
                {
                    UpdateDynamicForVelocityTargets(timeStep);
                    ApplyRollingResistance(timeStep);
                    if (!isSleeping) ApplyAir(timeStep);   // a body that has just fallen asleep is held against the wind and the current (the sleep rule has looked): their push would wake it again
                    UpdateDynamicForPIDTargets(timeStep, frameNum);   //inside JoltPrim.pid.cs
                    UpdateDynamicForVehicleDynamics(timeStep, frameNum);
                }

                if (frameNum % (int)NOMINAL_FPS == 0)
                {
                    RequestPhysicsNeedsPersistence();
                }

                if (frameNum % 4 == 0 && posDiff != LibreMetaverse.Vector3.Zero)
                {
                    RequestPhysicsPositionUpdate();
                }
            }
        }

        private void UpdateDynamicForVehicleDynamics(float timeStep, uint frameNum)
        {
            if (_vehicleDynamics != null && IsFreeDynamic)
                _vehicleDynamics.Simulate(timeStep, frameNum);
        }

        /// <summary>
        /// Where the random kick that frees a prim whose contacts were killed comes from: the shared generator in production; a test gives a seeded one (<c>JoltPrimTests</c>), so that a stuck prim is freed the same
        /// way in every run of the same test. The kick is the one thing in a step that is random.
        /// </summary>
        internal static Random DepenetrationRandom = Random.Shared;

        private void AddDepenetrationForce()
        {
            const float MIN_DEPEN_MULTIPLIER = -10.0f;
            const float MAX_DEPEN_MULTIPLIER = 10.0f;

            if (IsFreeDynamic)
            {
                LibreMetaverse.Vector3 bb = GetWorldBounds().Extents * 2.0f;

                float fx = (float)DepenetrationRandom.NextDouble() * (bb.X * MAX_DEPEN_MULTIPLIER - bb.X * MIN_DEPEN_MULTIPLIER) + bb.X * MIN_DEPEN_MULTIPLIER;
                float fy = (float)DepenetrationRandom.NextDouble() * (bb.Y * MAX_DEPEN_MULTIPLIER - bb.Y * MIN_DEPEN_MULTIPLIER) + bb.Y * MIN_DEPEN_MULTIPLIER;
                float fz = (float)DepenetrationRandom.NextDouble() * (bb.Z * MAX_DEPEN_MULTIPLIER - bb.Z) + bb.Z;

                System.Numerics.Vector3 f2 = new System.Numerics.Vector3(fx,fy,fz);

                _scene.PendingImpulses.AddLinearVelocity(_body, f2);    //PhysX ForceMode.VelocityChange
            }
        }

        public void GatherTerseUpdate(out LibreMetaverse.Vector3 position, out LibreMetaverse.Quaternion rotation,
            out LibreMetaverse.Vector3 velocity, out LibreMetaverse.Vector3 acceleration, out LibreMetaverse.Vector3 angularVelocity)
        {
            lock (_terseConsistencyLock)
            {
                position = _position;
                rotation = _rotation;
                velocity = _velocity;

                //if this is a child prim, or it is not physical, report angular velocity 
                //as whatever our target is (targetomega)
                //this is necessary because changing this physical and back again will
                //change the angular velocity and currently TargetOmega is implemented
                //as an overwrite to angular velocity which is wrong.
                if (IsChild || !_isPhysical) angularVelocity = _properties.AngularVelocityTarget;
                else if (_useAngularVelocity) angularVelocity = _angularVelocity;
                else angularVelocity = LibreMetaverse.Vector3.Zero;

                acceleration = _acceleration;
            }
        }

        private void ReportContinuingCollisions()
        {
            if (_touchCounts.IsValueCreated && _touchCounts.Value.Count > 0)
            {
                List<uint> continuingList = new List<uint>(_touchCounts.Value.Count);
                foreach (JoltPrim prim in _touchCounts.Value.Keys)
                {
                    if (this.GroupVelocity != LibreMetaverse.Vector3.Zero || prim._velocity != LibreMetaverse.Vector3.Zero)
                    {
                        continuingList.Add(prim._localId);
                    }
                }

                if (continuingList.Count > 0)
                {
                    CollisionEventUpdate upd = new CollisionEventUpdate { Type = CollisionEventUpdateType.BulkCollisionsContinue, BulkCollisionData = continuingList };
                    SendCollisionUpdate(upd);
                }
            }

            if (_groundTouchCounts > 0 && this.GroupVelocity != LibreMetaverse.Vector3.Zero)
            {
                LibreMetaverse.Vector3 currentLoc = DecomposeGroupPosition();

                SendCollisionUpdate(new CollisionEventUpdate { Type = CollisionEventUpdateType.LandCollisionContinues,
                    CollisionLocation = currentLoc});
            }

            if (_avatarTouchCounts.IsValueCreated && _avatarTouchCounts.Value.Count > 0)
            {
                List<uint> continuingList = new List<uint>(_avatarTouchCounts.Value.Count);
                foreach (JoltCharacter avatar in _avatarTouchCounts.Value.Keys)
                {
                    continuingList.Add(avatar.LocalID);
                }

                if (continuingList.Count > 0)
                {
                    CollisionEventUpdate upd = new CollisionEventUpdate { Type = CollisionEventUpdateType.BulkAvatarCollisionsContinue, BulkCollisionData = continuingList };
                    SendCollisionUpdate(upd);
                }
            }
        }

        private LibreMetaverse.Vector3 DecomposeGroupPosition()
        {
            if (HasActor)
            {
                return PhysUtil.JoltVectorToOmv(Bodies.GetPosition(_body));
            }
            else
            {
                return PhysUtil.JoltVectorToOmv(Bodies.GetPosition(_parentPrim._body));
            }
        }

        // ---- rolling resistance (ADR physics/0007 item 5) ----

        /// <summary>Whether this body rolls: a free body of one round shape (a linkset is not a ball). Read by the contact callbacks.</summary>
        internal bool RollsOnContacts
        {
            get { return IsFreeDynamic && _childShapes.Count == 0 && _myShape != null && _myShape.IsRound; }
        }

        private readonly object _rollingLock = new object();
        private System.Numerics.Vector3 _supportNormal;
        private float _supportReach, _supportResistance;
        private int _supportStep = -1;

        /// <summary>Called from Jolt's threads during the step: the contact that carries most of this body's weight, with the pair's rolling resistance.</summary>
        internal void NoteRollingSupport(System.Numerics.Vector3 normalIntoBody, float reach, float rollingResistance, int step)
        {
            lock (_rollingLock)
            {
                if (_supportStep != step || normalIntoBody.Z > _supportNormal.Z)
                {
                    _supportNormal = normalIntoBody;
                    _supportReach = reach;
                    _supportResistance = rollingResistance;
                    _supportStep = step;
                }
            }
        }

        /// <summary>
        /// A torque of C_rr N r against the body's rolling, N the contact's normal force (the weight, less the sea's lift, times the normal's share against gravity) and r the distance from the centre of mass to the contact, as an
        /// angular impulse for the next step, about the axes the body rolls on (its spin without the part about the contact's normal) and never more than the spin there is (a body stops rolling; it
        /// does not roll back). A ball that rolls stops in (1 + I / (m r^2)) v^2 / (2 C_rr g).
        /// </summary>
        private void ApplyRollingResistance(float timeStep)
        {
            if (!RollsOnContacts) return;

            System.Numerics.Vector3 normal;
            float reach, resistance;
            lock (_rollingLock)
            {
                if (_supportStep != _scene.StepSerial) return;   // not touching anything it rolls on this step
                normal = _supportNormal;
                reach = _supportReach;
                resistance = _supportResistance;
            }

            // the script's own C_rr, if it set one, takes the pair's place (ADR physics/0007 item 6)
            lock (_properties) resistance = _properties.RollingResistance ?? resistance;

            float share = normal.Z;   // the normal's component against gravity (it points up into the body)
            if (share <= 0f || _mass <= 0f) return;

            System.Numerics.Vector3 spin = Bodies.GetAngularVelocity(_body);
            System.Numerics.Vector3 rolling = spin - System.Numerics.Vector3.Dot(spin, normal) * normal;
            float rate = rolling.Length();
            if (rate < 1e-3f) return;

            float weightFactor = Math.Abs(_properties.Material.GravityMultiplier - _properties.Buoyancy);
            float weight = _mass * Math.Abs(Settings.Instance.Gravity) * weightFactor;
            float normalForce = Math.Max(0f, weight - SeaLift()) * share;   // a body the sea lifts off does not press on what it touches
            float inertia = (_massSpaceInertiaTensor.X + _massSpaceInertiaTensor.Y + _massSpaceInertiaTensor.Z) / 3f;
            if (!(inertia > 0f)) return;

            float impulse = RollingImpulse(resistance, normalForce, reach, timeStep, inertia, rate);
            _scene.PendingImpulses.AddAngularImpulse(_body, rolling * (-impulse / rate));
        }

        /// <summary>The angular impulse of rolling resistance for one step: the torque C_rr N r over the step, at most the angular momentum there is about the rolling axes (inertia times spin).</summary>
        internal static float RollingImpulse(float resistance, float normalForce, float reach, float timeStep, float inertia, float rate)
        {
            return Math.Min(resistance * normalForce * reach * timeStep, inertia * rate);
        }

        private void UpdateDynamicForVelocityTargets(float timeStep)
        {
            _compensationStep = 0f;   // what this step's compensating impulse (below) adds; none queued yet

            if (IsFreeDynamic)
            {
                LibreMetaverse.Vector3 angularVelocityTarget;

                lock (_properties)
                {
                    angularVelocityTarget = _properties.AngularVelocityTarget;
                }

                if (angularVelocityTarget != LibreMetaverse.Vector3.Zero)
                {
                    //physical omegas should be relative to the object
                    angularVelocityTarget *= _rotation;

                    if (_centerOfMassLocalPose == Pose.Identity)
                    {
                        //subtract the target velocity from our current to get the difference that needs to be applied
                        LibreMetaverse.Vector3 currAngVel = PhysUtil.JoltVectorToOmv(Bodies.GetAngularVelocity(_body));

                        AddAngularVelocityChange(angularVelocityTarget - currAngVel);
                    }
                    else
                    {
                        LibreMetaverse.Quaternion comRot = _centerOfMassLocalPose.Rotation;
                        LibreMetaverse.Quaternion q = GetRotationFromActor() * comRot;
                        LibreMetaverse.Vector3 tensor = _massSpaceInertiaTensor;

                        LibreMetaverse.Vector3 t = (tensor * (angularVelocityTarget * LibreMetaverse.Quaternion.Inverse(q))) * q;

                        //subtract the target velocity from our current to get the difference that needs to be applied
                        LibreMetaverse.Vector3 currAngVel = PhysUtil.JoltVectorToOmv(Bodies.GetAngularVelocity(_body));

                        AddAngularVelocityChange(t - currAngVel);
                    }
                }

                if (_properties.Force != LibreMetaverse.Vector3.Zero)
                {
                    if (_properties.ForceIsLocal)
                    {
                        //a local impulse at the centre of mass
                        _scene.PendingImpulses.AddImpulse(_body, PhysUtil.OmvVectorToJolt((_properties.Force * timeStep) * _rotation));
                    }
                    else
                    {
                        _scene.PendingImpulses.AddImpulse(_body, PhysUtil.OmvVectorToJolt(_properties.Force * timeStep));
                    }
                }

                if (_properties.Torque != LibreMetaverse.Vector3.Zero)
                {
                    // the torque is in the world's frame (the scripting layer turns a local one before it gets here); a constant one, as a force is
                    _scene.PendingImpulses.AddAngularImpulse(_body, PhysUtil.OmvVectorToJolt(_properties.Torque * timeStep));
                }

                if (this.WantsGravity && !UsesPhysicalBuoyancy)
                {
                    // Buoyancy is bascially a negative gravity multiplier where B=1.0 exerts -1G. The Delta G is then
                    // the sum of negative bouyancy plus the gravity multiplier.
                    float DG = -_properties.Buoyancy + _properties.Material.GravityMultiplier;

                    // The compensating force to exert (since gravity is enabled) is the delta G minus 1G
                    float force = (DG - 1.0f) * Settings.Instance.Gravity * _mass;

                    // If a compensating force is to be exerted, do so only while the object has very little Z-velocity or 
                    // some positional movement. Using velocity alone fails because with PhysX a high GM object jitters intensely
                    // when stopped by terrain or another static prim, and so its velocity is very high.
                    if (force != 0)
                    {
                        // Compute short term smoothed position delta.
                        _positiondeltaz = _positiondeltaz * 0.8f + (_position.Z - _lastposition.Z) * 0.2f;

                        // A higher velocity may be indicative of PhysX jitter.
                        if (Math.Abs(Bodies.GetLinearVelocity(_body).Z) > THRESHOLD_JITTER_DETECT)
                        {
                            // If the positional jitter induced by PhysX is below a threshold, then the
                            // object is beig stopped by stationary object or terrain. Lower the force
                            // to eliminate the jitter altogether, but permits movement should the obstruction
                            // move aside.
                            if (Math.Abs(_positiondeltaz) < THRESHOLD_JITTER_DETECT * timeStep)
                                force = Util.Clamp(Math.Sign(DG - 1.0f) * Settings.Instance.Gravity * _mass * 2.0f, -force, force);
                        }

                        // m_log.DebugFormat("[Buoyancy] f={0} zvel={1} dp={2} at {3} b={4} gm={5}", force, _dynActor.LinearVelocity.Z, _positiondeltaz, _position, _properties.Buoyancy, _properties.Material.GravityMultiplier);
                        _scene.PendingImpulses.AddImpulse(_body, new System.Numerics.Vector3(0.0f, 0.0f, force * timeStep));
                        if (_mass > 0f) _compensationStep = force * timeStep / _mass;
                        _lastposition = _position;
                    }
                }
            }


        }

        private VelocityStatus CheckSyncVelocity(LibreMetaverse.Vector3 posDiff)
        {
            VelocityStatus status = VelocityStatus.NoChange;

            //check my angular and linear velocity
            LibreMetaverse.Vector3 newVel = PhysUtil.JoltVectorToOmv(Bodies.GetLinearVelocity(_body));

            if (newVel != _velocity)
            {
                if (newVel == LibreMetaverse.Vector3.Zero)
                {
                    // we need to assume there is no acceleration acting on the prim anymore
                    // or our objects will float away instead of coming to rest in their final movement
                    _acceleration = LibreMetaverse.Vector3.Zero;
                    _velocity = LibreMetaverse.Vector3.Zero;
                    _lastAccelVelUpdate = 0;
                    status |= VelocityStatus.Zeroed;
                }
                else
                {
                    //try to get a semi-accurate FPS to send the viewer the correct acceleration
                    ulong tickCountNow = Util.GetLongTickCount();
                    ulong timeDiff = tickCountNow - _lastAccelVelUpdate;

                    float fps;
                    if (_lastAccelVelUpdate == 0 || timeDiff <= 0)
                    {
                        fps = NOMINAL_FPS;
                    }
                    else
                    {
                        fps = 1.0f / (timeDiff * 0.001f);
                    }

                    var lastAccel = _acceleration;
                    var newAccel = (newVel - _velocity) * fps;

                    _velocity = newVel;

                    if (!lastAccel.ApproxEquals(newAccel, ACCEL_COMPARISON_TOLERANCE * _velocity.Length()))
                    {
                        //m_log.DebugFormat("Vel: {0} Accel: {1} Fps: {2}", _velocity, newAccel, fps);
                        _acceleration = newAccel;
                        status |= VelocityStatus.Changed;
                    }
                    
                    
                    _lastAccelVelUpdate = tickCountNow;
                }

                
            }
            else
            {
                if (_velocity != LibreMetaverse.Vector3.Zero)
                {
                    _acceleration = LibreMetaverse.Vector3.Zero;
                    _lastAccelVelUpdate = Util.GetLongTickCount();
                    status |= VelocityStatus.Changed;
                }
            }

            if (status != VelocityStatus.NoChange)
            {
                _angularVelocity = PhysUtil.JoltVectorToOmv(Bodies.GetAngularVelocity(_body));
            }
            else
            {
                LibreMetaverse.Vector3 newAngVel = PhysUtil.JoltVectorToOmv(Bodies.GetAngularVelocity(_body));
                //m_log.DebugFormat("AngVel: {0}, NewAngVel: {1}", _angularVelocity, newAngVel);

                if (newAngVel == LibreMetaverse.Vector3.Zero)
                {
                    if (newAngVel != _angularVelocity)
                    {
                        _angularVelocity = LibreMetaverse.Vector3.Zero;
                        status |= VelocityStatus.AngularChanged;
                    }
                }
                else if (!newAngVel.ApproxEquals(_angularVelocity, ANGULAR_VELOCITY_COMPARISON_TOLERANCE * _angularVelocity.Length()))
                {
                    //Console.Out.WriteLine("Ang: {0}", _angularVelocity);
                    _angularVelocity = newAngVel;
                    status |= VelocityStatus.AngularChanged;
                }
                else
                {
                    //Angular velocity hasnt changed or zeroed. BUT if angular velocity is set and
                    //the center of mass isnt at 0,0,0 and POS has changed we need to send an update
                    if (!_centerOfMassNearlyZero && !posDiff.ApproxEquals(LibreMetaverse.Vector3.Zero, POS_ANGULAR_VEL_TOLERANCE))
                    {
                        _angularVelocity = newAngVel;

                        status |= VelocityStatus.AngularPosChanged;
                        _useAngularVelocity = false;
                    }
                    else
                    {
                        if (_useAngularVelocity == false)
                        {
                            status |= VelocityStatus.AngularPosChanged;
                            _useAngularVelocity = true;
                        }
                    }
                }
            }

            return status;
        }

        private void CheckSyncRotation()
        {
            //check my rotation
            _rotation = GetRotationFromActor();
        }

        private LibreMetaverse.Quaternion GetRotationFromActor()
        {
            return PhysUtil.JoltRotationToOmv(Bodies.GetRotation(_body));
        }

        private LibreMetaverse.Vector3 CheckSyncPosition()
        {
            //check my position
            LibreMetaverse.Vector3 oldPos = _position;
            _position = PhysUtil.JoltVectorToOmv(Bodies.GetPosition(_body));

            return oldPos - _position;
        }

        /// <summary>
        /// Called in sync by the physics engine to adjust the position of this actor after it has been moved by 
        /// a non- simulation event such as a position adjustment call
        /// </summary>
        /// <param name="newPosition"></param>
        internal void SyncSetPos(LibreMetaverse.Vector3 newPosition)
        {
            if (!this.HasActor) return;

            if (IsFreeDynamic)
            {
                PutFreeDynamicAt(newPosition, null);
            }
            else
            {
                SyncSetPositionAndRotation();
            }
        }

        /// <summary>
        /// A placement of a physical object that nobody has selected (which would make it kinematic) by the viewer's edit
        /// tools or the region, not by a script: no script setter comes here, the scripting layer does nothing for a free
        /// physical object (measured; ADR physics/0005, Amendments 2026-11-23 and 2026-11-24): the body is put where it was told to be, at once, and woken. It keeps the
        /// velocity it had and goes on from there. A prim that is not physical, and a selected physical
        /// one, are placed there too, by a kinematic target (<see cref="SyncSetPositionAndRotation"/>):
        /// no body sweeps through what lies between the two poses (ADR physics/0005, Amendment
        /// 2026-11-18, which records the informal observation of Second Life behind this). A body put
        /// inside something is pushed out of it by the engine. The pose to set comes with the command, not from the
        /// fields, which the step's sync may have overwritten with the old pose since the call.
        /// </summary>
        private void PutFreeDynamicAt(LibreMetaverse.Vector3? position, LibreMetaverse.Quaternion? rotation)
        {
            // The setters have already refused a pose that is not one; this is for any other caller.
            LibreMetaverse.Vector3 newPosition = position.GetValueOrDefault();
            LibreMetaverse.Quaternion newRotation = rotation.GetValueOrDefault();
            bool setPosition = position.HasValue && AcceptPosition(ref newPosition);
            bool setRotation = rotation.HasValue && AcceptRotation(ref newRotation);

            lock (_terseConsistencyLock)
            {
                if (setPosition) _position = newPosition;
                if (setRotation) _rotation = newRotation;
            }

            Bodies.SetPositionAndRotation(_body, PhysUtil.OmvVectorToJolt(_position), PhysUtil.OmvRotationToJolt(_rotation), Activation.Activate);
            _scene.WatchPlacement(this);
            RequestPhysicsTerseUpdate();
        }

        /// <summary>
        /// What this body overlaps where it is now (a hit per overlapping pair of shapes, this body's own
        /// included). For a prim without a compound shape, nothing.
        /// </summary>
        internal void CollectBodiesOverlapped(ICollection<CollideShapeResult> results)
        {
            if (!HasActor || _compound == null) return;

            System.Numerics.Quaternion rotation = Bodies.GetRotation(_body);
            System.Numerics.Vector3 centerOfMass = Bodies.GetPosition(_body) + System.Numerics.Vector3.Transform(_compound.CenterOfMass, rotation);
            _scene.World.Overlap(_compound, centerOfMass, rotation, results);
        }

        private bool _loggedRefusedPose;

        /// <summary>
        /// Whether a placement may use this position (<see cref="PhysUtil.IsSanePosition"/>). When not, the
        /// prim keeps its pose; the first one refused is logged, at debug.
        /// </summary>
        private bool AcceptPosition(ref LibreMetaverse.Vector3 position)
        {
            if (PhysUtil.IsSanePosition(position)) return true;

            LogRefusedPose("position", position.ToString());
            return false;
        }

        /// <summary>
        /// The rotation to place the prim at: normalised, the identity for one of no length; false (the
        /// prim keeps its rotation) when it has a NaN or an infinity in it.
        /// </summary>
        private bool AcceptRotation(ref LibreMetaverse.Quaternion rotation)
        {
            if (PhysUtil.TryNormalise(rotation, out LibreMetaverse.Quaternion normalised))
            {
                rotation = normalised;
                return true;
            }

            LogRefusedPose("rotation", rotation.ToString());
            return false;
        }

        private void LogRefusedPose(string what, string value)
        {
            if (_loggedRefusedPose) return;

            _loggedRefusedPose = true;
            m_log.DebugFormat("[Halcyon.Physics] Refused a {0} of {1} for a prim ({2}): it keeps its pose. Further refusals for it are not logged.", what, value, SOPName);
        }

        private void SyncSetPositionAndRotation()
        {
            if (!HasDynActor)
            {
                //We have no dynamic actor.. we have to delete this actor and re-add it to move it,
                //as a kinematic, and perform all susequent moves on that actor
                JoltActor kinematic = JoltActorFactory.CreateRigidDynamic(_scene, _myShape, _position, _rotation, _isPhysical, true, _properties.MaterialImpl);

                this.ReassignActors(null, kinematic, null, _isPhysical);
                _scene.PrimMadeStaticKinematic(this);
            }
            else
            {
                bool isKinematic = IsKinematic;

                if (isKinematic)
                {
                    //it is only safe to move a dynamic if it is kinematic. This should be set by selection
                    _scene.SetKinematicTarget(this, _position, _rotation);

                    //prevent spamming of kinematic updates
                    InformSceneOfKinematicUpdate();
                }
            }

            RequestPhysicsTerseUpdate();
        }

        /// <summary>
        /// Tells the scene that this kinematic has been changed and is not a
        /// good candidate to be migrated to static geometry at this time
        /// </summary>
        internal void InformSceneOfKinematicUpdate()
        {
            ulong tickCount = Util.GetLongTickCount();
            if (tickCount - _lastKinematicUpdate >= MIN_KINEMATIC_UPDATE_FREQ)
            {
                _lastKinematicUpdate = tickCount;
                _scene.UpdateKinematic(this);
            }
        }

        /// <summary>
        /// Should only be called from the KinematicManager
        /// </summary>
        internal void MakeStatic()
        {
            JoltActor staticActor = JoltActorFactory.CreateRigidStatic(_scene, _myShape, _position, _rotation, _properties.MaterialImpl);

            this.ReassignActors(null, staticActor, null, _isPhysical);
        }

        internal void SyncSetRotation(LibreMetaverse.Quaternion newRotation)
        {
            if (!this.HasActor) return;

            if (IsFreeDynamic)
            {
                PutFreeDynamicAt(null, newRotation);
            }
            else
            {
                SyncSetPositionAndRotation();
            }
        }

        public override void AddForceSync(LibreMetaverse.Vector3 force, LibreMetaverse.Vector3 forceOffset, ForceType type)
        {
            System.Numerics.Vector3 pforce  = PhysUtil.OmvVectorToJolt(force);
            System.Numerics.Vector3 poffset = PhysUtil.OmvVectorToJolt(forceOffset);

            //these property setter force types need to be set and assigned regardless
            //of if the object is currently a free dynamic
            switch (type)
            {
                case ForceType.AngularVelocityTarget:
                    lock (_properties)
                    {
                        _properties.AngularVelocityTarget = force;
                    }
                    RequestPhysicsNeedsPersistence();
                    break;

                case ForceType.ConstantGlobalLinearForce:
                    lock (_properties)
                    {
                        _properties.ForceIsLocal = false;
                        _properties.Force = force;
                    }
                    RequestPhysicsNeedsPersistence();
                    break;

                case ForceType.ConstantLocalLinearForce:
                    lock (_properties)
                    {
                        _properties.ForceIsLocal = true;
                        _properties.Force = force;
                    }
                    RequestPhysicsNeedsPersistence();
                    break;

                case ForceType.ConstantGlobalAngularForce:
                    lock (_properties)
                    {
                        _properties.TorqueIsLocal = false;
                        _properties.Torque = force;
                    }
                    RequestPhysicsNeedsPersistence();
                    break;
            }

            if (IsFreeDynamic)
            {
                switch (type)
                {
                    case ForceType.LocalAngularImpulse:
                        _scene.PendingImpulses.AddAngularImpulse(_body, PhysUtil.OmvVectorToJolt(force * _rotation));
                        break;

                    case ForceType.GlobalAngularImpulse:  // this really means GlobalAngularImpulse
                        _scene.PendingImpulses.AddAngularImpulse(_body, pforce);
                        break;

                    case ForceType.LocalLinearImpulse:
                        //a local impulse at the centre of mass
                        _scene.PendingImpulses.AddImpulse(_body, PhysUtil.OmvVectorToJolt(force * _rotation));
                        break;

                    case ForceType.GlobalLinearImpulse:
                        if (poffset == System.Numerics.Vector3.Zero)
                            _scene.PendingImpulses.AddImpulse(_body, pforce);
                        else
                            //the offset is in the body's frame, from its origin (the root prim)
                            _scene.PendingImpulses.AddImpulse(_body, pforce, PhysUtil.OmvVectorToJolt(_position + forceOffset * _rotation));
                        break;

                    case ForceType.ReplaceGlobalAngularVelocity:
                        this.ReplaceAngularVelocity(force, false);
                        break;

                    case ForceType.ReplaceLocalAngularVelocity:
                        this.ReplaceAngularVelocity(force, true);
                        break;

                    case ForceType.ReplaceLocalLinearVelocity:
                        this.ReplaceLinearVelocity(force, true);
                        break;

                    case ForceType.ReplaceGlobalLinearVelocity:
                        this.ReplaceLinearVelocity(force, false);
                        break;
                }
            }

            //in all cases, wake up
            this.WakeUp();
        }

        /// <summary>
        /// An avatar's shove (<see cref="JoltCharacter"/>): an impulse at the height of the body's
        /// centre of mass, and at the given fraction of the sideways distance from there to the
        /// place it was touched, so that a hit off to one side turns it a little. Nothing is done
        /// for a prim that is not a free dynamic body. Simulation thread only.
        /// </summary>
        internal void Shove(LibreMetaverse.Vector3 impulse, LibreMetaverse.Vector3 touchedAt, float leverFraction)
        {
            if (!IsFreeDynamic) return;

            System.Numerics.Vector3 centre = Bodies.GetCenterOfMassPosition(_body);
            System.Numerics.Vector3 touched = PhysUtil.OmvVectorToJolt(touchedAt);
            System.Numerics.Vector3 lever = touched - centre;

            // Up is Z.
            lever.Z = 0f;
            _scene.PendingImpulses.AddImpulse(_body, PhysUtil.OmvVectorToJolt(impulse), centre + lever * leverFraction);
            WakeUp();
        }

        private void ReplaceLinearVelocity(LibreMetaverse.Vector3 force, bool local)
        {
            LibreMetaverse.Vector3 currLinearVel = PhysUtil.JoltVectorToOmv(Bodies.GetLinearVelocity(_body));

            if (local)
            {
                force = force * _rotation;
            }

            //PhysX applied two velocity changes for the local case, -current then +force: the same
            _scene.PendingImpulses.AddLinearVelocity(_body, PhysUtil.OmvVectorToJolt(force - currLinearVel));
        }

        private void ReplaceAngularVelocity(LibreMetaverse.Vector3 force, bool local)
        {
            LibreMetaverse.Vector3 currentAngVel = PhysUtil.JoltVectorToOmv(Bodies.GetAngularVelocity(_body));

            if (local)
            {
                force = force * _rotation;
                AddAngularVelocityChange(force - currentAngVel);
            }
            else
            {
                AddAngularVelocityChange(force - currentAngVel);
            }
        }

        /// <summary>
        /// PhysX's AddTorque in ForceMode.VelocityChange: changes the angular velocity by the
        /// given amount, whatever the inertia
        /// </summary>
        private void AddAngularVelocityChange(LibreMetaverse.Vector3 change)
        {
            _scene.PendingImpulses.AddLinearAndAngularVelocity(_body, System.Numerics.Vector3.Zero, PhysUtil.OmvVectorToJolt(change));
        }

        /// <summary>
        /// PhysX's AddForce in ForceMode.VelocityChange
        /// </summary>
        private void AddLinearVelocityChange(LibreMetaverse.Vector3 change)
        {
            _scene.PendingImpulses.AddLinearVelocity(_body, PhysUtil.OmvVectorToJolt(change));
        }

        private void ChangeToChild(JoltPrim parent, LibreMetaverse.Vector3 localPos, LibreMetaverse.Quaternion localRot)
        {
            _parentPrim = parent;

            //this prim no longer has its old shape or its actor
            _scene.PrimBecameChild(this);

            //if we have children, we need to unref their shapes here, as our new parent (ours and our children)
            //may require different shape types and will be rebuilt
            bool hadBody = _hasBody;
            _hasBody = false;
            this.DeleteActor(hadBody, _body, _compound, _bodyShape, _myShape, _isPhysical, DeleteActorFlags.UnrefChildShapes);

            _compound = null;
            _bodyShape = null;
            _myShape = null;

            _position = localPos;
            _rotation = localRot;
        }

        /// <summary>How many times <see cref="UpdateMassAndInertia"/> has worked the body's mass out: a count for the tests, which check that a batch of links does it once.</summary>
        internal int InertiaRecalculations;

        /// <summary>
        /// The link requests toward this root that are not done, and the batches open on it (<see cref="BeginLinkBatch"/>): while there are any, a child that joins leaves the mass,
        /// centre of mass and inertia to be worked out once, when the last is done. Touched from the caller's thread (a request is counted when it is asked for) and from the simulation
        /// thread (when it is done).
        /// </summary>
        private int _linkHolds;

        /// <summary>The compound has changed since the body's mass, centre of mass and inertia were last worked out. Simulation thread only.</summary>
        private bool _inertiaStale;

        /// <summary>
        /// The children that were refused (too many hulls) after the last child that joined the body, and so have not met a recalculation since: each keeps the share of mass it had as a prim of
        /// its own until the next one, as when the mass was worked out after every child that joined and a refusal worked out nothing. A batch of links works the mass out once, and this keeps
        /// what a script reads of such a child (<see cref="OwnMass"/>) what it was.
        /// </summary>
        private HashSet<JoltPrim> _refusedSinceRecalc;

        internal bool InertiaStale
        {
            get { return _inertiaStale; }
        }

        /// <summary>
        /// A caller that links many prims to this root, one request after another, opens a batch before the first and ends it after the last: the mass is worked out once, when the last
        /// child is in and the batch is ended, however the requests and the meshing interleave (without a batch, a request counts as the batch's end whenever none other is waiting, and
        /// the mass is worked out then). The result is the one the per-child recalculation gave. A step never runs on a mass that is waiting.
        /// </summary>
        public void BeginLinkBatch()
        {
            AddLinkHold();
        }

        /// <summary>Ends the batch <see cref="BeginLinkBatch"/> opened; the mass is worked out as soon as the link requests still waiting are done.</summary>
        public void EndLinkBatch()
        {
            _scene.QueueCommand(new Commands.GenericSyncCmd(scene => ReleaseLinkHold()));
        }

        internal void AddLinkHold()
        {
            Interlocked.Increment(ref _linkHolds);
        }

        /// <summary>One hold is over (a link is done or given up, a batch has ended); the last one works the mass out if a child has joined since it was. Simulation thread.</summary>
        internal void ReleaseLinkHold()
        {
            if (Interlocked.Decrement(ref _linkHolds) > 0) return;

            if (_inertiaStale && !_disposed) UpdateMassAndInertia();
            _inertiaStale = false;
            if (!_disposed) ReportLeftOutChildren();
        }

        /// <summary>The body's mass is out of date until <see cref="UpdateMassAndInertia"/> or the scene's next step, whichever comes first.</summary>
        private void MarkInertiaStale()
        {
            if (!_hasBody) return;

            _inertiaStale = true;
            _scene.InertiaStale(this);
        }

        internal void LinkPrimAsChildSync(PhysicsShape childShape, JoltPrim newChild, LibreMetaverse.Vector3 localPos, LibreMetaverse.Quaternion localRot, 
            bool delayInertiaRecalc)
        {
            newChild.ChangeToChild(this, localPos, localRot);

            this.CombineChildShape(childShape, newChild, localPos, localRot, delayInertiaRecalc);
        }

        private void CombineChildShape(PhysicsShape childShape, JoltPrim newChild, LibreMetaverse.Vector3 localPos, LibreMetaverse.Quaternion localRot, 
            bool delayInertiaRecalc)
        {
            if (!_isPhysical || this.CheckComplexityLimitsWithNewChild(childShape))
            {
                bool attached = AddPartShape(_compound, newChild, childShape, localPos, localRot);

                _childShapes.Add(newChild, new RelatedShapes { ChildShape = childShape, Attached = attached });
                if (attached)
                {
                    _shapeToPrimIndex.Add(newChild.PartId, newChild);
                    _totalComplexity += childShape.Complexity;
                }

                if (!delayInertiaRecalc) UpdateMassAndInertia();
                else MarkInertiaStale();
                _refusedSinceRecalc = null;

                if (newChild.Properties.WantsCollisionNotification)
                {
                    this.EnableChildCollisionEventsSync(newChild, true);
                }

                newChild._isPhysical = _isPhysical;
            }
            else
            {
                //too complex, free the child shape: the child is in the link set and not in the body. The owner is told once for the operation (ReportLeftOutChildren), not once for each child.
                _childShapes.Add(newChild, new RelatedShapes { ChildShape = childShape, Attached = false });
                (_refusedSinceRecalc ??= new HashSet<JoltPrim>()).Add(newChild);
                _leftOutChildren++;

                childShape.DecRef();
            }
        }

        /// <summary>
        /// Checks whether or not this new child shape would put us over our complexity limit
        /// </summary>
        /// <param name="childShape">The shape to test</param>
        /// <returns>True if this actor is still under the limit with the shape installed, false if not</returns>
        private bool CheckComplexityLimitsWithNewChild(PhysicsShape childShape)
        {
            return childShape.Complexity + this.TotalComplexity <= MAX_DYNAMIC_COMPLEXITY;
        }

        /// <summary>The children refused (too many hulls for the body) since the owner was last told. Simulation thread only.</summary>
        private int _leftOutChildren;

        /// <summary>
        /// The end of an operation that put children into the set (a link, a batch of links, the rez of an object, a recombination of the body): if any were left out of the body, the owner's
        /// side is told once, with the number. The object stays physical, with those children linked and out of the body.
        /// </summary>
        internal void ReportLeftOutChildren()
        {
            if (_leftOutChildren == 0) return;

            int count = _leftOutChildren;
            _leftOutChildren = 0;
            TriggerChildrenLeftOut(count);
        }

        /// <summary>
        /// The mass of this prim's own shape at its own density: the root's alone, without its children's (<see cref="Mass"/> is the whole object's), and for a child prim, which has no body
        /// of its own, the part it adds to its root's. 0 for a part that is not in the body (a shape too complex to join it, no shape). Kept up to date with <see cref="Mass"/>; safe to read
        /// from any thread.
        /// </summary>
        public float OwnMass
        {
            get { return _ownMass; }
        }

        /// <summary>
        /// Gives the body our compound as it now is, and, for a physical object, the mass,
        /// centre of mass and inertia of its parts at their own densities. Called after every
        /// change to the compound, as PhysX needed UpdateMassAndInertia after one.
        /// </summary>
        internal void UpdateMassAndInertia()
        {
            if (!_hasBody) return;

            InertiaRecalculations++;
            _inertiaStale = false;

            bool physical = HasDynActor && IsPhysical;

            MassProperties massProperties = default(MassProperties);
            System.Numerics.Vector3 centerOfMass = System.Numerics.Vector3.Zero;
            bool haveMass = physical && ComputeMassProperties(out massProperties, out centerOfMass);

            // Jolt puts a compound's centre of mass where uniform density would; the offset moves
            // it to the density-weighted one. The compound's own centre is never adjusted, so the
            // body keeps its origin (the root prim) through every SetShape.
            System.Numerics.Vector3 offset = haveMass ? centerOfMass - _compound.CenterOfMass : System.Numerics.Vector3.Zero;

            Shape newBodyShape = new OffsetCenterOfMassShape(offset, _compound);
            Bodies.SetShape(_body, newBodyShape, false, IsFreeDynamic ? Activation.Activate : Activation.DontActivate);
            _bodyShape.Dispose();
            _bodyShape = newBodyShape;

            if (haveMass)
            {
                BodyLockInterface locks = _scene.World.System.BodyLockInterface;
                BodyLockWrite bodyLock;
                locks.LockWrite(_body, out bodyLock);
                try
                {
                    if (bodyLock.Succeeded)
                        bodyLock.Body.MotionProperties.SetMassProperties(AllowedDOFs.All, massProperties);
                }
                finally
                {
                    locks.UnlockWrite(bodyLock);
                }
            }

            if (HasDynActor)
            {
                CacheMassData();
                RebuildAirFaces();
                ChangeGravityIfNeeded();   // the weight trim over the displaced volume is part of the factor

                // A prim that is not physical has a kinematic body, which keeps Jolt's own mass (the shape at its default density). What a script reads is the mass the prim
                // would have, at the density of its material: in Second Life the mass of a cube that is not physical follows llSetPhysicsMaterial's density as a physical one's does
                // (measured). The body itself is left alone: it takes this mass and inertia when it becomes physical.
                MassProperties wouldHave;
                System.Numerics.Vector3 wouldHaveCentre;
                if (!physical && ComputeMassProperties(out wouldHave, out wouldHaveCentre, true))
                    _mass = wouldHave.Mass;
            }

            _refusedSinceRecalc = null;
        }

        /// <summary>
        /// The mass properties of our parts, each at its prim's density, about their common
        /// centre of mass; what PhysX's UpdateMassAndInertia(densities) computed.
        /// </summary>
        /// <param name="centerOfMass">The centre of mass in the body's frame (the root prim's)</param>
        /// <param name="meshesToo">Count a triangle mesh by its volume: only for the mass a script reads of a prim that is not physical (a physical body is never a mesh; the inertia of a mesh is not wanted)</param>
        /// <returns>False if no part has a volume (no shape, or only meshes unless <paramref name="meshesToo"/>)</returns>
        private bool ComputeMassProperties(out MassProperties result, out System.Numerics.Vector3 centerOfMass, bool meshesToo = false)
        {
            List<MassPart> parts = new List<MassPart>(_childShapes.Count + 1);

            _ownMass = AddMassPart(parts, _myShape, LibreMetaverse.Vector3.Zero, LibreMetaverse.Quaternion.Identity, _properties.Material.Density, meshesToo);
            foreach (KeyValuePair<JoltPrim, RelatedShapes> kvp in _childShapes)
            {
                // each part keeps its own share, which a script reads of a child prim (llGetMass from a child, llGetObjectMass of a child's key)
                if (kvp.Value.Attached)
                    kvp.Key._ownMass = AddMassPart(parts, kvp.Value.ChildShape, kvp.Key._position, kvp.Key._rotation, kvp.Key._properties.Material.Density, meshesToo);
                else if (_refusedSinceRecalc == null || !_refusedSinceRecalc.Contains(kvp.Key))
                    kvp.Key._ownMass = 0f;
            }

            float volume = 0f;
            if (_properties.Material.Density > 0f) volume += _ownMass / _properties.Material.Density;
            foreach (KeyValuePair<JoltPrim, RelatedShapes> kvp in _childShapes)
            {
                if (kvp.Value.Attached && kvp.Key._properties.Material.Density > 0f) volume += kvp.Key._ownMass / kvp.Key._properties.Material.Density;
            }

            if (!meshesToo) _displacedVolume = volume;

            return CombineMassParts(parts, out result, out centerOfMass);
        }

        internal struct MassPart
        {
            public float Mass;

            /// <summary>Centre of mass in the body's frame</summary>
            public System.Numerics.Vector3 Center;

            /// <summary>Inertia about the part's own centre of mass, in the body's frame (3x3)</summary>
            public double[,] Inertia;
        }

        /// <returns>The mass the part adds (0 when it adds none)</returns>
        private static float AddMassPart(List<MassPart> parts, PhysicsShape shape, LibreMetaverse.Vector3 localPos,
            LibreMetaverse.Quaternion localRot, float density, bool meshesToo = false)
        {
            if (shape == null || shape.JoltShape == null) return 0f;

            if (shape.Type == Halcyon.Physics.Manager.ShapeType.TriMesh)
            {
                // A mesh has no mass properties in Jolt. Its mass is the volume it encloses at the prim's density; its centre and inertia are not used (see ComputeMassProperties).
                float volume = meshesToo ? shape.TriMeshVolume() : 0f;
                if (volume <= 0f) return 0f;
                parts.Add(new MassPart { Mass = volume * density, Center = PhysUtil.OmvVectorToJolt(localPos), Inertia = new double[3, 3] });
                return volume * density;
            }

            Shape joltShape = shape.JoltShape;
            MassProperties mp = joltShape.MassProperties;
            if (mp.Mass <= 0.0f) return 0f;

            // A hollow prim's hulls enclose its hollow: its mass, centre and inertia are those of the volume it has (its own mesh, ADR physics/0007 reading j), not of the hulls.
            if (shape.MassVolume > 0f && shape.MassInertia != null)
                return AddMeshMassPart(parts, shape, localPos, localRot, density);

            // Jolt computes convex shapes at its default density; scale to the prim's.
            float scale = density / PhysicsShape.JOLT_DEFAULT_DENSITY;

            System.Numerics.Quaternion rot = PhysUtil.OmvRotationToJolt(localRot);
            double[,] r = RotationMatrix(rot);
            double[,] local = new double[3, 3]
            {
                { mp.Inertia.M11, mp.Inertia.M12, mp.Inertia.M13 },
                { mp.Inertia.M21, mp.Inertia.M22, mp.Inertia.M23 },
                { mp.Inertia.M31, mp.Inertia.M32, mp.Inertia.M33 },
            };

            // R I R^T, scaled to the density
            double[,] inertia = new double[3, 3];
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                {
                    double sum = 0;
                    for (int k = 0; k < 3; k++)
                        for (int l = 0; l < 3; l++)
                            sum += r[i, k] * local[k, l] * r[j, l];
                    inertia[i, j] = sum * scale;
                }

            parts.Add(new MassPart
            {
                Mass = mp.Mass * scale,
                Center = PhysUtil.OmvVectorToJolt(localPos) + System.Numerics.Vector3.Transform(joltShape.CenterOfMass, rot),
                Inertia = inertia,
            });
            return mp.Mass * scale;
        }

        /// <summary>A part whose volume is measured from its mesh (a hollow prim): mass, centre and inertia of that volume at the prim's density.</summary>
        private static float AddMeshMassPart(List<MassPart> parts, PhysicsShape shape, LibreMetaverse.Vector3 localPos, LibreMetaverse.Quaternion localRot, float density)
        {
            System.Numerics.Quaternion rot = PhysUtil.OmvRotationToJolt(localRot);
            double[,] r = RotationMatrix(rot);
            double[,] inertia = new double[3, 3];
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                {
                    double sum = 0;
                    for (int k = 0; k < 3; k++)
                        for (int l = 0; l < 3; l++)
                            sum += r[i, k] * shape.MassInertia[k, l] * r[j, l];
                    inertia[i, j] = sum * density;
                }

            float mass = shape.MassVolume * density;
            parts.Add(new MassPart
            {
                Mass = mass,
                Center = PhysUtil.OmvVectorToJolt(localPos) + System.Numerics.Vector3.Transform(shape.MassCentre, rot),
                Inertia = inertia,
            });
            return mass;
        }

        /// <summary>
        /// Sums parts into one body's mass properties with the parallel axis theorem.
        /// </summary>
        internal static bool CombineMassParts(List<MassPart> parts, out MassProperties result, out System.Numerics.Vector3 centerOfMass)
        {
            result = default(MassProperties);
            centerOfMass = System.Numerics.Vector3.Zero;

            double mass = 0;
            System.Numerics.Vector3 weighted = System.Numerics.Vector3.Zero;
            foreach (MassPart part in parts)
            {
                mass += part.Mass;
                weighted += part.Center * part.Mass;
            }

            if (mass <= 0) return false;

            centerOfMass = weighted / (float)mass;

            double[,] total = new double[3, 3];
            foreach (MassPart part in parts)
            {
                System.Numerics.Vector3 d = part.Center - centerOfMass;
                double[] dv = { d.X, d.Y, d.Z };
                double dd = d.LengthSquared();

                for (int i = 0; i < 3; i++)
                    for (int j = 0; j < 3; j++)
                        total[i, j] += part.Inertia[i, j] + part.Mass * ((i == j ? dd : 0.0) - dv[i] * dv[j]);
            }

            result.Mass = (float)mass;

            // Symmetric, so row- and column-major layouts agree.
            result.Inertia = new System.Numerics.Matrix4x4(
                (float)total[0, 0], (float)total[0, 1], (float)total[0, 2], 0f,
                (float)total[1, 0], (float)total[1, 1], (float)total[1, 2], 0f,
                (float)total[2, 0], (float)total[2, 1], (float)total[2, 2], 0f,
                0f, 0f, 0f, 1f);
            return true;
        }

        /// <summary>
        /// The rotation matrix of a unit quaternion, acting on column vectors
        /// </summary>
        private static double[,] RotationMatrix(System.Numerics.Quaternion q)
        {
            double x = q.X, y = q.Y, z = q.Z, w = q.W;
            return new double[3, 3]
            {
                { 1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w) },
                { 2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w) },
                { 2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y) },
            };
        }

        private void CacheMassData()
        {
            float inverseMass = 0.0f;
            System.Numerics.Vector3 inverseInertia = System.Numerics.Vector3.Zero;
            System.Numerics.Quaternion inertiaRotation = System.Numerics.Quaternion.Identity;

            BodyLockInterface locks = _scene.World.System.BodyLockInterface;
            BodyLockRead bodyLock;
            locks.LockRead(_body, out bodyLock);
            try
            {
                if (bodyLock.Succeeded)
                {
                    MotionProperties motion = bodyLock.Body.MotionProperties;
                    inverseMass = motion.InverseMassUnchecked;
                    inverseInertia = motion.InverseInertiaDiagonal;
                    inertiaRotation = motion.InertiaRotation;
                }
            }
            finally
            {
                locks.UnlockRead(bodyLock);
            }

            _mass = inverseMass > 0.0f ? 1.0f / inverseMass : 0.0f;

            // PhysX's centre of mass pose: the centre in the actor's frame, rotated to the
            // principal axes of inertia; Jolt keeps the same two things.
            LibreMetaverse.Quaternion comRotation = PhysUtil.JoltRotationToOmv(inertiaRotation);
            if (comRotation.ApproxEquals(LibreMetaverse.Quaternion.Identity, 1e-6f)) comRotation = LibreMetaverse.Quaternion.Identity;
            _centerOfMassLocalPose = new Pose { Position = PhysUtil.JoltVectorToOmv(_bodyShape.CenterOfMass), Rotation = comRotation };
            _massSpaceInertiaTensor = new LibreMetaverse.Vector3(
                inverseInertia.X > 0.0f ? 1.0f / inverseInertia.X : 0.0f,
                inverseInertia.Y > 0.0f ? 1.0f / inverseInertia.Y : 0.0f,
                inverseInertia.Z > 0.0f ? 1.0f / inverseInertia.Z : 0.0f);

            LibreMetaverse.Vector3 bbExtents = GetWorldBounds().Extents;

            float bbLen = bbExtents.Length() * 2;
            if (_centerOfMassLocalPose.Position.Length() / bbLen > CENTER_OF_MASS_POS_TOLERANCE)    //check if the center of mass is too far off in general
            {
                _centerOfMassNearlyZero = false;
                return;
            }
            else if (Math.Abs(_centerOfMassLocalPose.Position.X / bbExtents.X) > CENTER_OF_MASS_POS_TOLERANCE)  //check if X is too far off
            {
                _centerOfMassNearlyZero = false;
                return;
            }
            else if (Math.Abs(_centerOfMassLocalPose.Position.Y / bbExtents.Y) > CENTER_OF_MASS_POS_TOLERANCE)  //same with Y
            {
                _centerOfMassNearlyZero = false;
                return;
            }
            else if (Math.Abs(_centerOfMassLocalPose.Position.Z / bbExtents.Z) > CENTER_OF_MASS_POS_TOLERANCE)  //and Z
            {
                _centerOfMassNearlyZero = false;
                return;
            }

            _centerOfMassNearlyZero = true;
        }

        public void UpdateOffsetPosition(LibreMetaverse.Vector3 newOffset, LibreMetaverse.Quaternion rotOffset)
        {
            //Offset updates are only handled for child prims. Upstream a non child move is 
            //handled by setting our position directly. A prim that is being linked is a child
            //already as far as the caller can tell: the update waits behind the link, like every
            //command for the prim, and is applied once the link is done.
            LinkRequest request = Volatile.Read(ref _pendingLink);
            JoltPrim parent = request != null ? request.Parent : null;
            if (parent == null && IsChild) parent = _parentPrim;

            if (parent != null)
            {
                _position = newOffset;
                _rotation = rotOffset;

                parent.ChildPrimOffsetChanged(this, newOffset, rotOffset);
            }
        }

        private void ChildPrimOffsetChanged(JoltPrim child, LibreMetaverse.Vector3 newOffset, LibreMetaverse.Quaternion rotOffset)
        {
            _scene.QueueCommand(new Commands.ChangeChildPrimOffsetCmd(this, child, newOffset, rotOffset));
        }

        internal void ChildPrimOffsetChangedSync(JoltPrim child, LibreMetaverse.Vector3 newOffset, LibreMetaverse.Quaternion rotOffset)
        {
            RelatedShapes childShapes;
            if (_childShapes.TryGetValue(child, out childShapes))
            {
                int index = childShapes.Attached ? FindPartIndex(child) : -1;

                //reset to match the physical representation (before the mass is computed from it)
                child._position = newOffset;
                child._rotation = rotOffset;

                if (index >= 0)
                {
                    _compound.ModifyShape((uint)index, PhysUtil.OmvVectorToJolt(newOffset), PhysUtil.OmvRotationToJolt(rotOffset));
                    UpdateMassAndInertia();
                }
            }
        }

        /// <summary>
        /// Rebuilds this actor given a new shape and child shapes
        /// </summary>
        /// <param name="newShape"></param>
        /// <param name="childShapes"></param>
        /// <param name="physical"></param>
        internal void RebuildActorWithNewShape(PhysicsShape newShape, Dictionary<JoltPrim, RelatedShapes> newChildShapes, bool physical,
            bool isChildUnlink)
        {
            if (HasActor || isChildUnlink)
            {
                JoltActor physActor;
                if (physical)
                {
                    physActor = JoltActorFactory.CreateRigidDynamic(_scene, newShape, _position, _rotation, physical, this.Selected, _properties.MaterialImpl);
                    if (isChildUnlink) _scene.AddPrimSync(this, physical, false);
                    _scene.PrimMadeDynamic(this);
                }
                else
                {
                    physActor = JoltActorFactory.CreateRigidDynamic(_scene, newShape, _position, _rotation, physical, true, _properties.MaterialImpl);
                    if (isChildUnlink) _scene.AddPrimSync(this, physical, true);
                    _scene.PrimMadeStaticKinematic(this);
                }

                this.ReassignActors(newShape, physActor, newChildShapes, physical);

                if (!physical)
                {
                    this.ClearForcesAndSendUpdate();
                }
            }
            else
            {
                //we are a child prim and part of another group, let our parent know that our shape changed
                _parentPrim.ChildShapeChanged(this, newShape);
            }
        }

        /// <summary>
        /// Called by a child prim of this group when its shape has changed
        /// </summary>
        /// <param name="physxPrim"></param>
        /// <param name="newShape"></param>
        private void ChildShapeChanged(JoltPrim physxPrim, PhysicsShape newShape)
        {
            PhysicsShape oldShape = this.RemoveChildShape(physxPrim);

            if (oldShape != null)
            {
                _scene.MeshingStageImpl.UnrefShape(oldShape, _isPhysical);
            }

            this.CombineChildShape(newShape, physxPrim, physxPrim.Position, physxPrim.Rotation, false);
            ReportLeftOutChildren();
        }

        #region IDisposable Members

        public void Dispose()
        {
            if (!_disposed)
            {
                List<JoltPrim> childPrims = new List<JoltPrim>(_childShapes.Keys);
                bool hadBody = _hasBody;
                _hasBody = false;
                this.DeleteActor(hadBody, _body, _compound, _bodyShape, _myShape, _isPhysical, DeleteActorFlags.DestroyAll);

                _disposed = true;

                //also marked all child prims as disposed. this prevents
                //late references to children by commands from going through
                foreach (var childPrim in childPrims)
                {
                    childPrim._disposed = true;
                    _scene.ChildPrimDeleted(childPrim);
                }
            }
        }

        #endregion

        private List<JoltPrim> _childPrimsDelayedByMe = new List<JoltPrim>();
        private bool _contactDebug;

        /// <summary>
        /// Begins delaying commands for this actor and all of its child prims. This
        /// command should be used whenever the state of this entire object is changing
        /// in a way that may be incompatible with future and pending commands
        /// </summary>
        /// <param name="initiator"></param>
        internal void BeginDelayCommands(Commands.ICommand initiator)
        {
            _scene.BeginDelayCommands(this, initiator);
            foreach (JoltPrim prim in _childShapes.Keys)
            {
                _childPrimsDelayedByMe.Add(prim);
                _scene.BeginDelayCommands(prim, initiator);
            }
        }

        /// <summary>
        /// Stops delaying commands for this actor and all of its child prims
        /// </summary>
        internal void EndDelayCommands()
        {
            _scene.EndDelayCommands(this);
            foreach (JoltPrim prim in _childPrimsDelayedByMe)
            {
                _scene.EndDelayCommands(prim);
            }

            _childPrimsDelayedByMe.Clear();
        }

        /// <summary>
        /// Unlinks this prim from its parent
        /// </summary>
        /// <param name="newWorldPosition">The new position for the new physics actor</param>
        /// <param name="newWorldRotation">The new rotation for the new physics actor</param>
        internal void UnlinkFromParent(LibreMetaverse.Vector3 newWorldPosition,
            LibreMetaverse.Quaternion newWorldRotation)
        {
            if (_parentPrim == null) return;

            bool physical = _parentPrim.IsPhysical;

            _position = newWorldPosition;
            _rotation = newWorldRotation;

            PhysicsShape childShape = _parentPrim.UnlinkChild(this);
            _parentPrim = null;

            if (childShape != null)
            {
                this.RebuildActorWithNewShape(childShape, null, physical, true);
            }
        }

        

        /// <summary>
        /// Unlinks the given child from this prim and returns the child's shape
        /// </summary>
        /// <param name="physxPrim"></param>
        /// <returns></returns>
        private PhysicsShape UnlinkChild(JoltPrim physxPrim)
        {
            PhysicsShape retShape = RemoveChildShape(physxPrim);
            
            this.UpdateMassAndInertia();
            return retShape;
        }

        /// <summary>
        /// Removes and returns the old child shape associated with the given prim
        /// </summary>
        /// <param name="physxPrim">The child prim</param>
        /// <returns>The old shape</returns>
        private PhysicsShape RemoveChildShape(JoltPrim physxPrim)
        {
            PhysicsShape retShape = null;
            RelatedShapes childShapes;
            if (_childShapes.TryGetValue(physxPrim, out childShapes))
            {
                physxPrim.ClearTrackedTouches();

                // PhysX invalidated the cache of every controller touching this prim here, to work
                // around PhysX bugs; a Jolt controller finds its contacts afresh on every move.

                retShape = childShapes.ChildShape;

                if (childShapes.Attached)
                {
                    int index = FindPartIndex(physxPrim);
                    if (index >= 0) _compound.RemoveShape((uint)index);

                    _shapeToPrimIndex.Remove(physxPrim.PartId);
                    _totalComplexity -= childShapes.ChildShape.Complexity;
                }

                _childShapes.Remove(physxPrim);

                //collision accounting
                if (physxPrim._properties.WantsCollisionNotification)
                {
                    if (--_numChildPrimsWantingCollisionNotification == 0)
                    {
                        _properties.ChildrenWantCollisionNotification = false;
                    }
                }
            }

            return retShape;
        }

        // PhysX delivered contact notifications only for shapes whose filter data asked for them,
        // so the methods below rewrote the flags on every shape. Jolt's contact callback asks the
        // prims instead (WantsCollisionNotification, ChildrenWantCollisionNotification and
        // ContactDebug), so they keep only the bookkeeping.

        /// <summary>
        /// Begins a debug of dynamic objects when the physics frame time has gone too high.
        /// All collisions are redirected to the debug manager and it is then up to the debug manager to resolve the situation
        /// </summary>
        internal void DebugCollisionContactsSync()
        {
            if (HasActor)   //We only want to do this directly if we're a parent
            {
                _contactDebug = true;
            }
        }

        /// <summary>
        /// Ends a debug of dynamic objects started by <see cref="DebugCollisionContactsSync"/>
        /// </summary>
        internal void StopDebuggingCollisionContactsSync()
        {
            if (HasActor)   //We only want to do this directly if we're a parent
            {
                _contactDebug = false;
            }
        }

        /// <summary>
        /// Whether contacts of this object are being collected by the contact debugger
        /// </summary>
        internal bool ContactDebugActive
        {
            get { return _contactDebug; }
        }

        /// <summary>
        /// Begins passing collision notifications to this object
        /// </summary>
        internal void EnableCollisionEventsSync()
        {
            bool alreadyWanted = _properties.WantsCollisionNotification;

            if (HasActor)   //We only want to do this directly if we're a parent
            {
                _properties.WantsCollisionNotification = true;
                _scene.PrimWantsCollisionRepeat(this);
                RequestPhysicsNeedsPersistence();
            }
            else    //otherwise, we want to tell our parent to do it for us
            {
                _parentPrim.EnableChildCollisionEventsSync(this, true);
                _properties.WantsCollisionNotification = true;
                _scene.PrimWantsCollisionRepeat(this);
                RequestPhysicsNeedsPersistence();
            }

            // PhysX found this object's pairs again once their notification flags were set, so
            // what it was already touching was reported as new touches.
            if (!alreadyWanted) _scene.ReplayContactsSync(this);
        }

        /// <summary>
        /// Accounts for a child prim that wants collision notification
        /// </summary>
        /// <param name="physxPrim">The child prim</param>
        private void EnableChildCollisionEventsSync(JoltPrim physxPrim, bool enable)
        {
            // As the PhysX engine had it, disabling also counts up, so the root keeps asking for
            // its children's contacts until the child is unlinked.
            _numChildPrimsWantingCollisionNotification++;
            _properties.ChildrenWantCollisionNotification = true;
            RequestPhysicsNeedsPersistence();
        }

        /// <summary>
        /// Stops passing collision notifications to this object
        /// </summary>
        internal void DisableCollisionEventsSync()
        {
            if (_properties.WantsCollisionNotification) ForgetTrackedTouchesSilently();

            if (HasActor)   
            {
                _properties.WantsCollisionNotification = false;
                _scene.PrimDisabledCollisionRepeat(this);
            }
            else    //We need to tell our parent that we no longer need notification
            {
                _parentPrim.EnableChildCollisionEventsSync(this, false);
                _properties.WantsCollisionNotification = false;
                _scene.PrimDisabledCollisionRepeat(this);
            }

            RequestPhysicsNeedsPersistence();
        }

        /// <summary>
        /// The part of this object (this root prim or one of its children) that a sub-shape id
        /// of its body is in. Called from Jolt's contact callbacks during the step.
        /// </summary>
        internal JoltPrim PartForSubShape(uint subShapeId)
        {
            MutableCompoundShape compound = _compound;
            if (compound == null) return this;

            uint count = JoltWorld.GetCompoundSubShapeCount(compound);
            uint index = JoltWorld.GetCompoundSubShapeIndex(compound, subShapeId);
            if (index >= count) return this;

            JoltPrim part;
            if (_shapeToPrimIndex.TryGetValue(JoltWorld.GetCompoundSubShapeUserData(compound, index), out part))
            {
                return part;
            }

            return this;
        }

        /// <summary>
        /// Whether this prim's shape is in the given body now: false once the body has been
        /// destroyed or rebuilt, or the prim unlinked or deleted. PhysX's deleted shape and
        /// deleted actor flags on a lost touch.
        /// </summary>
        internal bool IsPartOfBody(BodyID body)
        {
            if (_disposed) return false;

            if (_parentPrim == null)
            {
                return _hasBody && _body == body;
            }

            return _parentPrim._hasBody && _parentPrim._body == body && _parentPrim._shapeToPrimIndex.ContainsKey(PartId);
        }

        /// <summary>
        /// The filter data PhysX kept on every shape of this object: its group (Trigger while it
        /// is volume detect, which PhysX wrote into the shapes without changing
        /// <see cref="CollisionGrp"/>) and whether its contacts other than the ground are being
        /// killed. Read by the contact callbacks.
        /// </summary>
        internal CollisionFilter ContactFilter
        {
            get
            {
                return new CollisionFilter(ContactNotify.None,
                    _contactsKilledFor != 0 ? ShapeCommand.KillNonGroundContacts : ShapeCommand.None,
                    IsVolumeDetect ? CollisionGroupFlag.Trigger : _collisionGroup);
            }
        }

        /// <summary>
        /// A touch between one of our parts and the ground began (change &gt; 0) or ended. Called on the
        /// root by the scene: the PhysX engine's HandleContactChangeWithGround.
        /// </summary>
        internal void OnGroundContactChangeSync(int change, JoltPrim part)
        {
            LibreMetaverse.Vector3 currentLoc = PhysUtil.JoltVectorToOmv(Bodies.GetPosition(_body));
            if (part._properties.WantsCollisionNotification)
            {
                part.ProcessGroundCollisionLocally(change, currentLoc);
            }
            else if (this._properties.WantsCollisionNotification)
            {
                this.ProcessGroundCollisionLocally(change, currentLoc);
            }
        }

        /// <summary>
        /// Takes back, without an event, a ground touch whose contact belonged to a body that is
        /// gone (see JoltScene.ForgetGroundContact). Called on the root the contact was found for.
        /// </summary>
        internal void ForgetGroundContactSync(JoltPrim part)
        {
            if (part._properties.WantsCollisionNotification)
            {
                if (part._groundTouchCounts > 0) part._groundTouchCounts--;
            }
            else if (this._properties.WantsCollisionNotification)
            {
                if (_groundTouchCounts > 0) _groundTouchCounts--;
            }
        }

        private void ProcessGroundCollisionLocally(int change, LibreMetaverse.Vector3 currentLoc)
        {
            if (change > 0)
            {
                _groundTouchCounts++;
            }
            else
            {
                if (_groundTouchCounts > 0) _groundTouchCounts--;
            }

            //count a ground collision only if the object is registering its first touch here.
            if (_groundTouchCounts == 1 && change > 0)
            {
                SendCollisionUpdate(new CollisionEventUpdate
                {
                    Type = CollisionEventUpdateType.LandCollisionBegan,
                    CollisionLocation = currentLoc
                });
            }
            else if (_groundTouchCounts == 0)
            {
                SendCollisionUpdate(new CollisionEventUpdate
                {
                    Type = CollisionEventUpdateType.LandCollisionEnded,
                    CollisionLocation = currentLoc
                });
            }
        }

        /// <summary>
        /// A touch between one of our parts and another object began (change &gt; 0) or ended.
        /// Called on the root by the scene: the PhysX engine's HandleContactChangeWithOtherPrim,
        /// for one contact (the scene passes them one at a time, so there is nothing to sum).
        /// </summary>
        /// <remarks>
        /// As under PhysX, the other object is its root prim, whichever of its parts touched.
        /// </remarks>
        internal void OnPrimContactChangeSync(int change, JoltPrim ourPart, JoltPrim otherRoot)
        {
            //if this prim is a phantom, drop the contact change
            if (_collisionGroup == CollisionGroupFlag.PhysicalPhantom)
            {
                return;
            }

            //if the other prim is phantom, drop the contact change
            if (otherRoot.CollisionGrp == CollisionGroupFlag.PhysicalPhantom)
            {
                return;
            }

            ourPart.ProcessContactChange(change, ourPart, otherRoot);
        }

        /// <summary>
        /// Something entered (change &gt; 0) or left this volume-detect object. The PhysX engine's
        /// OnTrigger: the other side is its root prim.
        /// </summary>
        internal void OnTriggerChangeSync(int change, JoltPrim otherRoot)
        {
            if (otherRoot != null)
            {
                this.ProcessContactChange(change, this, otherRoot);
            }

            // The terrain never meets a sensor, which is never dynamic.
        }

        /// <summary>
        /// An avatar entered (change &gt; 0) or left this volume-detect object, touching the given
        /// part of it. The PhysX engine's OnTrigger for a controller.
        /// </summary>
        internal void OnTriggerChangeSync(int change, JoltPrim part, JoltCharacter character)
        {
            this.ProcessCharacterContactChange(change, this, part, character);
        }

        /// <summary>
        /// Counts an avatar's touch that existed before this prim asked for collision events
        /// (see <see cref="ReplayContactSync"/>).
        /// </summary>
        internal void ReplayCharacterContactSync(JoltPrim part, JoltCharacter character, bool isTrigger)
        {
            if (_collisionGroup == CollisionGroupFlag.PhysicalPhantom) return;

            if (isTrigger)
            {
                if (!IsChild && IsVolumeDetect)
                {
                    HandleTrackedCharacterContactChange(1, this, part, character);
                }

                return;
            }

            if (IsChild && part != this) return;

            // A part that asks for events itself counts its own touches.
            if (part == this || !part._properties.WantsCollisionNotification)
            {
                HandleTrackedCharacterContactChange(1, part, part, character);
            }
        }

        /// <summary>
        /// Counts a touch that existed before this prim asked for collision events. Called by
        /// <see cref="JoltScene.ReplayContactsSync"/> for each contact of our object's body.
        /// </summary>
        /// <param name="part">The part of our object in the contact</param>
        /// <param name="otherRoot">The other object's root prim, or null for the terrain</param>
        internal void ReplayContactSync(JoltPrim part, JoltPrim otherRoot, bool otherIsTerrain, bool isTrigger)
        {
            JoltPrim root = IsChild ? _parentPrim : this;

            if (isTrigger)
            {
                // Trigger pairs went to the volume-detect root only, counted as the root's.
                if (!IsChild && root.IsVolumeDetect && otherRoot != null && otherRoot != this)
                {
                    ProcessContactChangeLocally(1, this, otherRoot);
                }

                return;
            }

            if (IsChild && part != this) return;

            if (otherIsTerrain)
            {
                // A part that asks for events itself counts its own ground touches.
                if (part == this || !part._properties.WantsCollisionNotification)
                {
                    ProcessGroundCollisionLocally(1, PhysUtil.JoltVectorToOmv(Bodies.GetPosition(root._body)));
                }

                return;
            }

            if (otherRoot == null) return;

            if (root._collisionGroup == CollisionGroupFlag.PhysicalPhantom || otherRoot.CollisionGrp == CollisionGroupFlag.PhysicalPhantom)
            {
                return;
            }

            ProcessContactChangeLocally(1, part, otherRoot);
        }

        /// <summary>
        /// Forgets, without events, the touches this prim counted for its own collision events.
        /// Called when it stops asking for them.
        /// </summary>
        /// <remarks>
        /// PhysX cleared the shapes' notification flags and found the pairs again with no
        /// notification, so their lost touches never arrived and the counts stayed as they were.
        /// Asking again while still touching then counted those touches twice, and collision_end
        /// never came. The counts start again from what <see cref="JoltScene.ReplayContactsSync"/>
        /// reports.
        /// </remarks>
        private void ForgetTrackedTouchesSilently()
        {
            if (_touchCounts.IsValueCreated)
            {
                _touchCounts.Value.Clear();
            }

            if (_primsBeingWatchedForDeletes.IsValueCreated)
            {
                foreach (var prim in _primsBeingWatchedForDeletes.Value)
                {
                    prim.OnDeleted -= new Action<JoltPrim>(other_OnDeleted);
                }

                _primsBeingWatchedForDeletes.Value.Clear();
            }

            _groundTouchCounts = 0;

            if (_avatarTouchCounts.IsValueCreated)
            {
                _avatarTouchCounts.Value.Clear();
            }
        }

        /// <summary>
        /// Called when a change has been posted for touches between objects
        /// </summary>
        /// <param name="change"></param>
        /// <param name="other"></param>
        private void ProcessContactChange(int change, JoltPrim ourPrim, JoltPrim other)
        {
            //track this collision here if we're interested in getting notifications
            if (_properties.WantsCollisionNotification)
            {
                ProcessContactChangeLocally(change, ourPrim, other);
            }

            //tell the parent about the collision if it wants to know
            if (IsChild && _parentPrim.JoltProperties.WantsCollisionNotification)
            {
                _parentPrim.ProcessContactChange(change, ourPrim, other);
            }
        }

        private void ProcessContactChangeLocally(int change, JoltPrim ourPrim, JoltPrim other)
        {
            int current;
            if (!_touchCounts.Value.TryGetValue(other, out current))
            {
                current = 0;
            }

            int newTotal = Math.Max(current + change, 0);

            if (newTotal == 0 && current == 0)
            {
                //no change
                return;
            }

            //m_log.DebugFormat("Contact Change: This: {0}, Other: {1}, Chg: {2}, Tot: {3}", this.SOPName, other.SOPName, change, newTotal);

            if (newTotal == 0 && change < 0)
            {
                //we've lost all contact with this prim, notify of collision_end
                //NOTE: We supply the other collider's UUID here just in case the prim has been deleted
                ourPrim.SendCollisionUpdate(new CollisionEventUpdate { OtherColliderLocalId = other._localId, OtherColliderUUID = other._uuid, Type = CollisionEventUpdateType.CollisionEnded });
                _touchCounts.Value.Remove(other);
                other.OnDeleted -= new Action<JoltPrim>(other_OnDeleted);
                _primsBeingWatchedForDeletes.Value.Remove(other);

                return;
            }

            if (newTotal == 1 && change > 0)
            {
                //we have begun colliding with a new object
                ourPrim.SendCollisionUpdate(new CollisionEventUpdate { OtherColliderLocalId = other._localId, Type = CollisionEventUpdateType.CollisionBegan });
                other.OnDeleted += new Action<JoltPrim>(other_OnDeleted);
                _primsBeingWatchedForDeletes.Value.Add(other);
            }

            _touchCounts.Value[other] = newTotal;

            return;
        }

        /// <summary>
        /// Called by a prim when it has been deleted so that we can clean up our internal state
        /// </summary>
        /// <param name="obj"></param>
        void other_OnDeleted(JoltPrim other)
        {
            int count;
            if (_touchCounts.Value.TryGetValue(other, out count))
            {
                ProcessContactChangeLocally(-count, this, other);
            }
        }

        /// <summary>
        /// A part of ours began (change &gt; 0) or ended touching an avatar's inner body in the
        /// physics step: the PhysX engine's HandleContactChangeWithCharacter, for one part (the
        /// scene passes each part's first and last contact only). Called on the root.
        /// </summary>
        internal void OnCharacterBodyContactChangeSync(int change, JoltPrim part, JoltCharacter other)
        {
            if (_collisionGroup == CollisionGroupFlag.PhysicalPhantom)
            {
                //no collision processing for phantoms
                return;
            }

            part.ProcessCharacterContactChange(change, part, part, other);
        }

        /// <summary>
        /// This message is sent by the character controller when a character "touches" us by its movement
        /// </summary>
        /// <param name="part">The part of ours touched</param>
        /// <param name="character"></param>
        /// <param name="collisionEventUpdateType"></param>
        internal void OnCharacterContactChangeSync(JoltPrim part, JoltCharacter character, CollisionEventUpdateType collisionEventUpdateType)
        {
            if (_collisionGroup == CollisionGroupFlag.PhysicalPhantom)
            {
                //no collision processing for phantoms
                return;
            }

            if (IsOurPart(part))
            {
                part.ProcessCharacterContactChange(collisionEventUpdateType == CollisionEventUpdateType.CollisionBegan ? 1 : -1, part, part, character);
            }
        }

        /// <summary>
        /// Whether a part is this root prim or a child in its compound (PhysX's lookup of a shape
        /// in _shapeToPrimIndex).
        /// </summary>
        private bool IsOurPart(JoltPrim part)
        {
            JoltPrim indexed;
            return part == this || (_shapeToPrimIndex.TryGetValue(part.PartId, out indexed) && indexed == part);
        }

        /// <summary>
        /// Called when a change has been posted for touches between one of our prims and an avatar. We must track
        /// these touches by part because the collision detection is sometimes one sided in the case of an avatar
        /// touching a prim
        /// </summary>
        /// <param name="change"></param>
        /// <param name="primShape">The part touched, which stands for PhysX's shape</param>
        /// <param name="other"></param>
        private void ProcessCharacterContactChange(int change, JoltPrim ourPrim, JoltPrim primShape, JoltCharacter other)
        {
            if (IsChild && _properties.WantsCollisionNotification)
            {
                HandleTrackedCharacterContactChange(change, ourPrim, primShape, other);
            }
            else if (IsChild && !_properties.WantsCollisionNotification)
            {
                _parentPrim.ProcessCharacterContactChange(change, ourPrim, primShape, other);
            }
            else if (HasActor && (_properties.WantsCollisionNotification || _properties.ChildrenWantCollisionNotification))
            {
                HandleTrackedCharacterContactChange(change, ourPrim, primShape, other);
            }
        }

        private void HandleTrackedCharacterContactChange(int change, JoltPrim ourPrim, JoltPrim primShape, JoltCharacter other)
        {
            HashSet<JoltPrim> collidingShapes;
            if (!_avatarTouchCounts.Value.TryGetValue(other, out collidingShapes))
            {
                if (change < 0)
                {
                    //we have no record of colliding with this object. therefore removing a 
                    //collision leaves no change to state
                    return;
                }

                collidingShapes = new HashSet<JoltPrim>();
                _avatarTouchCounts.Value[other] = collidingShapes;
            }

            if (change > 0 && !collidingShapes.Add(primShape))
            {
                //we're already colliding with this object. no change in state
                return;
            }
            else if (change < 0 && !collidingShapes.Remove(primShape))
            {
                //we weren't colliding with this object. no change in state
                return;
            }

            int newTotal = collidingShapes.Count;

            //m_log.DebugFormat("Char Contact Change: This: {0}, Other: {1}, Chg: {2}, Tot: {3}", this.SOPName, other.SOPName, change, collidingShapes.Count);

            if (newTotal == 0 && change < 0)
            {
                //we've lost all contact with this prim, notify of collision_end
                ourPrim.SendCollisionUpdate(new CollisionEventUpdate { OtherColliderLocalId = other.LocalID, Type = CollisionEventUpdateType.CharacterCollisionEnded });
                _avatarTouchCounts.Value.Remove(other);

                return;
            }

            if (newTotal == 1 && change > 0)
            {
                //we have begun colliding with a new object
                ourPrim.SendCollisionUpdate(new CollisionEventUpdate { OtherColliderLocalId = other.LocalID, Type = CollisionEventUpdateType.CharacterCollisionBegan });
            }

            return;
        }

        internal void ContactedCharacterDeleted(JoltCharacter physxCharacter)
        {
            TerminateAvatarContacts(physxCharacter);
        }

        private void TerminateAvatarContacts(JoltCharacter physxCharacter)
        {
            if (_avatarTouchCounts.IsValueCreated)
            {
                HashSet<JoltPrim> contactedShapeSet;
                if (_avatarTouchCounts.Value.TryGetValue(physxCharacter, out contactedShapeSet))
                {
                    //we need to make a copy here, because ProcessCharacterContactChange() can 
                    //result in _avatarTouchCounts being modified while we're iterating
                    JoltPrim[] contactedShapes = contactedShapeSet.ToArray();

                    foreach (var shape in contactedShapes)
                    {
                        if (IsOurPart(shape))
                        {
                            shape.ProcessCharacterContactChange(-1, shape, shape, physxCharacter);
                        }
                    }
                }
            }
        }

        internal void WakeUp()
        {
            if (IsFreeDynamic)
            {
                Bodies.ActivateBody(_body);
            }
        }

        /// <summary>
        /// Called when an object becomes kinematic because for some reason if
        /// you have a prim on the ground and then lift it up kinematically, the
        /// TouchLost report is never fired 
        /// </summary>
        internal void InvalidateCollisionData()
        {
            /*_groundTouchCounts = 0;
            if (_touchCounts.IsValueCreated)
            {
                _touchCounts.Value.Clear();
            }*/

            //PhysX's ResetFiltering: forget the cached contacts so they are found again
            if (HasActor) Bodies.InvalidateContactCache(_body);
        }

        internal void SetBuoyancy(float buoyancy)
        {
            // Always set the propertybecause the object might be made physical later.
            lock (_properties)
            {
                // Legacy grid hack.
                if ((buoyancy >= 0.977f) && (buoyancy < 1.0f))
                    buoyancy = 1.0f;

                _properties.Buoyancy = buoyancy;
            }

            if (_isPhysical)
            {
                ChangeGravityIfNeeded();
                RequestPhysicsNeedsPersistence();
            }
        }

        private void ChangeGravityIfNeeded()
        {
            if (HasDynActor)
            {
                //PhysX's DisableGravity flag; buoyancy and the gravity multiplier are forces
                //applied in UpdateDynamicForVelocityTargets, as before
                float factor = 0.0f;
                if (this.WantsGravity) factor = UsesPhysicalBuoyancy ? PhysicalGravityFactor(_position.Z) : 1.0f;
                SetBodyGravityFactor(factor);
                UpdateDamping();
            }
        }

        private volatile float _gravityFactor = 1.0f;

        /// <summary>The factor the body's gravity has now (what <see cref="SetBodyGravityFactor"/> last set; 1 for a new body). Read by the contact callbacks, which cannot ask Jolt's locking interface.</summary>
        internal float GravityFactor
        {
            get { return _gravityFactor; }
        }

        private volatile float _compensationStep;

        /// <summary>
        /// The vertical velocity change, in m/s, that the compensating force of the old vertical rule (a scripted buoyancy, a vehicle's, a gravity multiplier with the air's buoyancy off: (DG - 1) g m)
        /// adds in the step about to be simulated, as the same step's gravity does through the gravity factor. Zero for a body that is on the physical rule and while nothing is queued. Read by the contact
        /// callbacks, so that the static friction's slip test does not take the compensation for sliding.
        /// </summary>
        internal float CompensationStep
        {
            get { return _compensationStep; }
        }

        private void SetBodyGravityFactor(float factor)
        {
            _gravityFactor = factor;
            Bodies.SetGravityFactor(_body, factor);
        }

        /// <summary>
        /// Sets our root prim or one of our children to the given material
        /// </summary>
        /// <param name="material">The material to set</param>
        /// <param name="applyToObject">Whether the material applies to the entire object or just this prim</param>
        /// <param name="onlyChanged">With <paramref name="applyToObject"/>: what a script asked to change (llSetPhysicsMaterial's mask). The values asked for go to the prims of the object,
        /// except the density, which is this prim's own (in Second Life a density set from the root script is the root's and the children keep theirs, measured); every value not
        /// asked for stays as each prim has it. Null: the whole material replaces every prim's.</param>
        internal void SetMaterialSync(Material material, bool applyToObject, MaterialChanges? onlyChanged = null)
        {
            if (HasActor)
            {
                SetMaterialSync(material, this, applyToObject, onlyChanged);
            }
            else
            {
                _parentPrim.SetMaterialSync(material, this, applyToObject, onlyChanged);
            }
        }

        /// <summary>
        /// Sets the given prim in our linkset to the given material
        /// </summary>
        /// <param name="material"></param>
        /// <param name="affectedPrim"></param>
        private void SetMaterialSync(Material material, JoltPrim affectedPrim, bool applyToObject, MaterialChanges? onlyChanged)
        {
            if (applyToObject)
            {
                ReplaceMaterialOnAllShapes(material, affectedPrim, onlyChanged);
                return;
            }

            
            if (affectedPrim != this && !_childShapes.ContainsKey(affectedPrim))
            {
                m_log.ErrorFormat("[Halcyon.Physics] Asked to set material for unknown child shape");
                return;
            }

            ReplaceMaterialOnShapes(material, affectedPrim);
        }

        /// <param name="affectedPrim">The prim the call was made for</param>
        /// <param name="onlyChanged">Null: every prim takes the whole material. Else every prim takes only the values asked for, and the density only if it is the affected prim.</param>
        private void ReplaceMaterialOnAllShapes(Material material, JoltPrim affectedPrim, MaterialChanges? onlyChanged)
        {
            //place the primary copy of this material on the root prim
            ReplaceMaterialOnShapes(onlyChanged == null ? material : MergeMaterial(this, material, affectedPrim, onlyChanged.Value), this);

            //duplicate the material for each child prim shape
            foreach (var childShape in _childShapes)
            {
                ReplaceMaterialOnShapes(onlyChanged == null ? material.Duplicate() : MergeMaterial(childShape.Key, material, affectedPrim, onlyChanged.Value), childShape.Key);
            }
        }

        /// <summary>The prim's own material with the values asked for taken from <paramref name="asked"/> (the density only when the prim is the one the call was made for).</summary>
        private static Material MergeMaterial(JoltPrim prim, Material asked, JoltPrim affectedPrim, MaterialChanges changes)
        {
            Material own = prim.JoltProperties.MaterialImpl;
            bool friction = (changes & MaterialChanges.Friction) != 0;
            return new Material(
                friction ? asked.StaticFriction : own.StaticFriction,
                friction ? asked.DynamicFriction : own.DynamicFriction,
                (changes & MaterialChanges.Restitution) != 0 ? asked.Restitution : own.Restitution,
                (changes & MaterialChanges.Density) != 0 && prim == affectedPrim ? asked.Density : own.Density,
                (changes & MaterialChanges.GravityMultiplier) != 0 ? asked.GravityMultiplier : own.GravityMultiplier);
        }

        private void ReplaceMaterialOnShapes(Material material, JoltPrim affectedPrim)
        {
            Material oldMaterial = affectedPrim.JoltProperties.MaterialImpl;
            affectedPrim.JoltProperties.MaterialImpl = material;

            // Parts' materials are combined per contact by the contact callback; the
            // body's own values are the root's.
            if (affectedPrim == this)
            {
                Bodies.SetFriction(_body, material.DynamicFriction);
                Bodies.SetRestitution(_body, material.Restitution);
            }

            if (oldMaterial.Density != material.Density) UpdateMassAndInertia();
            else if (oldMaterial.GravityMultiplier != material.GravityMultiplier && affectedPrim == this) ChangeGravityIfNeeded();
        }

        /// <summary>
        /// Returns a list of the root and child prims that make up this object
        /// </summary>
        /// <returns></returns>
        internal IEnumerable<JoltPrim> GetComposingPrims()
        {
            yield return this;

            foreach (JoltPrim child in _childShapes.Keys)
            {
                yield return child;
            }
        }

        public void SetAngularVelocity(LibreMetaverse.Vector3 force, bool local)
        {
            _scene.QueueCommand(new Commands.AddForceCmd(this, force, local ? ForceType.ReplaceLocalAngularVelocity : ForceType.ReplaceGlobalAngularVelocity));
        }

        public void SetVelocity(LibreMetaverse.Vector3 force, bool local)
        {
            _scene.QueueCommand(new Commands.AddForceCmd(this, force, local ? ForceType.ReplaceLocalLinearVelocity : ForceType.ReplaceGlobalLinearVelocity));
        }

        public byte[] GetSerializedPhysicsProperties()
        {
            using (System.IO.MemoryStream ms = new System.IO.MemoryStream())
            {
                lock (_properties)
                {
                    ProtoBuf.Serializer.Serialize<PhysicsProperties>(ms, _properties);
                    return ms.ToArray();
                }
            }
        }

        internal void SetInitialVelocities(LibreMetaverse.Vector3 rootVelocity, LibreMetaverse.Vector3 rootAngularVelocity)
        {
            if (IsFreeDynamic || _suspended)
            {
                _velocity = rootVelocity;
                _angularVelocity = rootAngularVelocity;

                if (IsFreeDynamic)
                {
                    Bodies.SetLinearAndAngularVelocity(_body, PhysUtil.OmvVectorToJolt(rootVelocity), PhysUtil.OmvVectorToJolt(rootAngularVelocity));
                }
            }
        }

        /// <summary>
        /// Stops this object cold in its tracks by making it kinematic. Used during region crossings
        /// </summary>
        internal void SuspendPhysicsSync()
        {
            this.SuspendPhysicsSync(Halcyon.Framework.Util.GetLongTickCount());
        }

        internal void SuspendPhysicsSync(ulong suspendTime)
        {
            if (!_suspended)
            {
                _suspended = true;

                if (_isPhysical)
                {
                    ReportThePaceWhileSuspended();   // before the body's own velocity is taken away
                    SetKinematicFlag(true);
                    if (_vehicleDynamics != null)
                    {
                        _vehicleDynamics.OnPhysicsSuspended();
                    }
                }

                lock (_properties)
                {
                    // Adjust the move target if it is set. What it was is kept: a crossing that is refused resumes the object in this region, and the target is in this region's frame again (ResumePhysicsSync).
                    if (_properties.MoveTargetTau != 0.0)
                    {
                        if (!_moveTargetWrapped)   // a script's call that came in after _suspended was set has kept what it gave
                        {
                            _moveTargetBeforeWrap = _properties.MoveTarget;
                            _moveTargetWrapped = true;
                        }
                        _properties.MoveTarget = WrapIntoRegion(_properties.MoveTarget);
                    }

                    // Adjust the grab target if it is set.
                    if (_properties.GrabTargetTau != 0.0)
                    {
                        if (!_grabTargetWrapped)
                        {
                            _grabTargetBeforeWrap = _properties.GrabTarget;
                            _grabTargetWrapped = true;
                        }
                        _properties.GrabTarget = WrapIntoRegion(_properties.GrabTarget);
                    }
                }

                _suspendedOn = suspendTime;
            }
        }

        // The targets as they were before a crossing's suspend wrapped them into the region entered's frame, and whether they are wrapped. Under _properties.
        private LibreMetaverse.Vector3 _moveTargetBeforeWrap, _grabTargetBeforeWrap;
        private bool _moveTargetWrapped, _grabTargetWrapped;

        /// <summary>The crossing did not happen and the object is here again: a target the suspend (or a script's call after it) put in the region entered's frame is in this region's again, as the script gave it, and does not pull the object 256 m across the region. A target switched off meanwhile stays off.</summary>
        private void UnwrapTheTargets()
        {
            lock (_properties)
            {
                if (_moveTargetWrapped)
                {
                    _moveTargetWrapped = false;
                    if (_properties.MoveTargetTau != 0.0f)
                        _properties.MoveTarget = _moveTargetBeforeWrap;
                }
                if (_grabTargetWrapped)
                {
                    _grabTargetWrapped = false;
                    if (_properties.GrabTargetTau != 0.0f)
                        _properties.GrabTarget = _grabTargetBeforeWrap;
                }
            }
        }

        private static LibreMetaverse.Vector3 WrapIntoRegion(LibreMetaverse.Vector3 target)
        {
            if (target.X >= Constants.RegionSize) target = target.WithX(target.X - Constants.RegionSize);
            else if (target.X < 0) target = target.WithX(target.X + Constants.RegionSize);

            if (target.Y >= Constants.RegionSize) target = target.WithY(target.Y - Constants.RegionSize);
            else if (target.Y < 0) target = target.WithY(target.Y + Constants.RegionSize);

            return target;
        }

        /// <summary>
        /// PhysX's kinematic flag on a dynamic actor: a body made kinematic stops simulating and
        /// can be moved; made dynamic again it carries on from where it is
        /// </summary>
        internal void SetKinematicFlag(bool kinematic)
        {
            if (!HasDynActor) return;

            MotionType wanted = kinematic ? MotionType.Kinematic : MotionType.Dynamic;
            if (_motionType == wanted) return;

            _motionType = wanted;
            Bodies.SetMotionType(_body, wanted, kinematic ? Activation.DontActivate : Activation.Activate);
            if (kinematic) Bodies.SetLinearAndAngularVelocity(_body, System.Numerics.Vector3.Zero, System.Numerics.Vector3.Zero);
        }

        /// <summary>
        /// Resumes this object given its current velocity and angular velocity
        /// </summary>
        internal void ResumePhysicsSync(bool interpolate)
        {
            if (_suspended)
            {
                _suspended = false;
                UnwrapTheTargets();
                _paceCount = 0;   // the record of positions is of before the suspend: the body may have been put back somewhere else

                if (_isPhysical)
                {
                    if (interpolate)
                    {
                        DoResumeInterpolation();
                    }

                    SetKinematicFlag(false);

                    //kick the prim to resume its velocity
                    Bodies.SetLinearAndAngularVelocity(_body, PhysUtil.OmvVectorToJolt(_velocity), PhysUtil.OmvVectorToJolt(_angularVelocity));

                    if (_vehicleDynamics != null)
                    {
                        _vehicleDynamics.OnPhysicsResumed();
                    }

                    RequestPhysicsTerseUpdate();
                }
            }
        }

        /// <summary>
        /// The maximum amount of time we'll interpolate a moving object
        /// running longer than this runs the risk of interpenetrating objects
        /// on the sim
        /// </summary>
        const ulong MAX_INTERPOLATION_TIME = 3000;
        private void DoResumeInterpolation()
        {
            //indicates we're resuming without suspending
            if (_suspendedOn == 0) return;

            ulong elapsed = Math.Min(Halcyon.Framework.Util.GetLongTickCount() - _suspendedOn, MAX_INTERPOLATION_TIME);

            if (m_log.IsDebugEnabled)
            {
                // What the region entered moves the object on by (docs/crossings.md): the time from the receipt of the object to its physics resuming, which is all the interpolation counts.
                // The number only: the physics actor has no id yet when this runs (the part sets it after the actor is made), so the harness attributes the line by the region and the time.
                m_log.DebugFormat(System.Globalization.CultureInfo.InvariantCulture, "[CROSSING]: object interpolated for {0} ms from its receipt", elapsed);
            }

            //nothing to do
            if (elapsed == 0) return;

            //interpolate
            LibreMetaverse.Vector3 oldPos = _position;
            _position = _position + (_velocity * (elapsed / 1000.0f));
            SetBodyPose();

            PutArrivalOnTheGround();
            if (TryRezDepenetrate(false) != PenetrationStatus.Ok)
            {
                //back out we're slammed into something
                _position = oldPos;
                SetBodyPose();
            }
        }

        /// <summary>
        /// Teleports the body to _position and _rotation: PhysX's GlobalPose setter
        /// </summary>
        private void SetBodyPose()
        {
            Bodies.SetPositionAndRotation(_body, PhysUtil.OmvVectorToJolt(_position), PhysUtil.OmvRotationToJolt(_rotation),
                IsFreeDynamic ? Activation.Activate : Activation.DontActivate);
        }

        public void Suspend()
        {
            _scene.QueueCommand(new Commands.SuspendResumePhysicsCmd { Target = this, Type = Commands.SuspendResumePhysicsCmd.SRType.Suspend });
        }

        /// <summary>Suspends this object and the characters that ride it in one command, so that no step runs with one suspended and the other not (ADR 0050 point 6).</summary>
        public void Suspend(IReadOnlyList<JoltCharacter> riders)
        {
            if (riders == null || riders.Count == 0)
            {
                Suspend();
                return;
            }

            _scene.QueueCommand(new Commands.GenericSyncCmd(this, (JoltScene scene) =>
                {
                    if (Disposed) return;
                    SuspendPhysicsSync();
                    foreach (JoltCharacter rider in riders) rider.SuspendSync();
                }));
        }

        /// <summary>Resumes this object (not interpolated) and the characters that ride it in one command.</summary>
        public void Resume(IReadOnlyList<JoltCharacter> riders)
        {
            if (riders == null || riders.Count == 0)
            {
                Resume(false, null);
                return;
            }

            _scene.QueueCommand(new Commands.GenericSyncCmd(this, (JoltScene scene) =>
                {
                    if (!Disposed) ResumePhysicsSync(false);
                    foreach (JoltCharacter rider in riders) rider.ResumeSync();
                }));
        }

        public void Resume(bool interpolate, AfterResumeCallback callback)
        {
            _scene.QueueCommand(new Commands.SuspendResumePhysicsCmd { Target = this, Type = Commands.SuspendResumePhysicsCmd.SRType.Resume, Interpolate = interpolate, Callback = callback });
        }

        internal void SetCollisionGroup(CollisionGroupFlag group)
        {
            // The contact callback reads
            // _collisionGroup. Contacts already found keep their old answer until
            // they are looked for again.
            if (HasActor) Bodies.InvalidateContactCache(_body);
        }

        internal void UpdateCollisionGroup(CollisionGroupFlag group)
        {
            _collisionGroup = group;
            SetCollisionGroup(group);
        }

        public void SetPhantom(bool phantom)
        {
            _scene.QueueCommand(
                new Commands.GenericSyncCmd(this, 
                    (JoltScene scene) => 
                    {
                        if (phantom)
                        {
                            UpdateCollisionGroup(CollisionGroupFlag.PhysicalPhantom);
                        }
                        else
                        {
                            UpdateCollisionGroup(CollisionGroupFlag.Normal);
                        }
                    }
            ));
        }

        internal void SetVolumeDetectSync(bool vdActive)
        {
            if (vdActive)
            {
                if (IsPhysical)
                {
                    m_log.ErrorFormat("[Halcyon.Physics] Can not enable volumedetect while an object is still dynamic");
                    throw new JoltSdkException("Can not enable volumedetect while an object is still dynamic");
                }

                //PhysX's trigger shapes: report overlaps, do not collide
                _isSensor = true;
                Bodies.SetIsSensor(_body, true);

                SetCollisionGroup(CollisionGroupFlag.Trigger);
            }
            else
            {
                _isSensor = false;
                Bodies.SetIsSensor(_body, false);

                SetCollisionGroup(CollisionGroupFlag.Normal);
            }
        }

        public void SetVehicleType(VehicleType type)
        {
            _scene.QueueCommand(
                new Commands.GenericSyncCmd(this,
                       (JoltScene scene) =>
                       {
                           CheckCreateVehicleProperties();
                           _properties.VehicleProps.Type = type;

                           ChangeGravityIfNeeded();   // a vehicle is out of the air model: Jolt's damping, no physical buoyancy

                           CheckCreateVehicleDynamics();
                           Vehicle.VehicleDynamics.SetVehicleDefaults(_properties.VehicleProps);
                           _vehicleDynamics.VehicleTypeChanged(type);
                       }
                )
            );
        }

        /// <summary>Whether the vehicle's flags (stored with the body) hold <c>VEHICLE_FLAG_CAMERA_DECOUPLED</c>: the viewer is told, the physics does nothing with it.</summary>
        public bool VehicleCameraDecoupled
        {
            get
            {
                Vehicle.VehicleProperties vehicle = _properties?.VehicleProps;
                return vehicle != null && (vehicle.Flags & VehicleFlags.CameraDecoupled) != 0;
            }
        }

        /// <summary>Whether the vehicle's flags (stored with the body) hold <c>VEHICLE_FLAG_BLOCK_INTERFERENCE</c>: the region's push check reads it, the physics does nothing with it.</summary>
        public bool VehicleBlockInterference
        {
            get
            {
                Vehicle.VehicleProperties vehicle = _properties?.VehicleProps;
                return vehicle != null && (vehicle.Flags & VehicleFlags.BlockInterference) != 0;
            }
        }

        public void SetVehicleFlags(VehicleFlags flags)
        {
            _scene.QueueCommand(
                new Commands.GenericSyncCmd(this,
                       (JoltScene scene) =>
                       {
                           CheckCreateVehicleProperties();
                           _properties.VehicleProps.Flags = _properties.VehicleProps.Flags | flags;
                           CheckCreateVehicleDynamics();
                           _vehicleDynamics.VehicleFlagsChanged(_properties.VehicleProps.Flags);
                       }
                )
            );
        }

        public void RemoveVehicleFlags(VehicleFlags flags)
        {
            _scene.QueueCommand(
                new Commands.GenericSyncCmd(this,
                       (JoltScene scene) =>
                       {
                           CheckCreateVehicleProperties();
                           _properties.VehicleProps.Flags = _properties.VehicleProps.Flags & ~flags;

                           CheckCreateVehicleDynamics();
                           _vehicleDynamics.VehicleFlagsChanged(_properties.VehicleProps.Flags);
                       }
                )
            );
        }

        public void SetVehicleFloatParam(FloatParams param, float value)
        {
            _scene.QueueCommand(
                new Commands.GenericSyncCmd(this,
                       (JoltScene scene) =>
                       {
                           value = Vehicle.VehicleDynamics.ClampFloatParam(param, value);
                           CheckCreateVehicleProperties();
                           _properties.VehicleProps.ParamsFloat[param] = value;

                           CheckCreateVehicleDynamics();
                           _vehicleDynamics.FloatParamChanged(param, value);
                       }
                )
            );
        }

        public void SetVehicleRotationParam(RotationParams param, LibreMetaverse.Quaternion value)
        {
            _scene.QueueCommand(
                new Commands.GenericSyncCmd(this,
                       (JoltScene scene) =>
                       {
                           value = Vehicle.VehicleDynamics.ClampRotationParam(param, value);
                           CheckCreateVehicleProperties();
                           _properties.VehicleProps.ParamsRot[param] = value;

                           CheckCreateVehicleDynamics();
                           _vehicleDynamics.RotationParamChanged(param, value);
                       }
                )
            );
        }

        public void SetVehicleVectorParam(VectorParams param, LibreMetaverse.Vector3 value)
        {
            _scene.QueueCommand(
                new Commands.GenericSyncCmd(this,
                       (JoltScene scene) =>
                       {
                           value = Vehicle.VehicleDynamics.ClampVectorParam(param, value);
                           CheckCreateVehicleProperties();
                           _properties.VehicleProps.ParamsVec[param] = value;

                           CheckCreateVehicleDynamics();
                           _vehicleDynamics.VectorParamChanged(param, value);
                       }
                )
            );
        }

        private void CheckCreateVehicleDynamics()
        {
            if (_vehicleDynamics == null)
            {
                lock (_properties)
                {
                    if (_vehicleDynamics == null)
                        _vehicleDynamics = new Vehicle.VehicleDynamics(this, _properties.VehicleProps, _scene);
                }
            }
        }

        /// <summary>
        /// Checks and confirms that vehicle properties are constructed and initialized properly
        /// THIS MUST BE CALLED FROM WITHIN THE _properties lock
        /// </summary>
        private void CheckCreateVehicleProperties()
        {
            if (_properties.VehicleProps == null)
            {
                _properties.VehicleProps = new Vehicle.VehicleProperties();
            }

            // There is but one simulation dynamics working area.It is modified solely
            // within the vehicle dynamics class and a reference passed through to
            // the vehicle dynamics constructor.
            if (_properties.VehicleProps.Dynamics == null)
            {
                _properties.VehicleProps.Dynamics = new Vehicle.DynamicsSimulationData();
            }
        }


        public byte[] GetSerializedPhysicsShapes()
        {
            const int SHAPE_WAIT_TIMEOUT = 5000;
            byte[] outShapes = null;

            ManualResetEventSlim signalEvent = new ManualResetEventSlim();

            _scene.QueueCommand(new Commands.GenericSyncCmd(this, (scene) =>
            {
                PhysicsShape shape = null;

                if (HasActor)
                {
                    shape = _myShape;
                }
                else
                {
                    RelatedShapes childShapes;
                    if (_parentPrim._childShapes.TryGetValue(this, out childShapes) && childShapes.Attached)
                    {
                        shape = childShapes.ChildShape;
                    }
                }

                // PhysX serialized its cooked convex and triangle meshes; Jolt-era shapes are
                // their hull points or triangles (PhysicsShape.Serialize), null for boxes and
                // spheres, as PhysX's collection was empty for them.
                if (shape != null)
                {
                    outShapes = shape.Serialize();
                }

                signalEvent.Set();
            }));

            signalEvent.Wait(SHAPE_WAIT_TIMEOUT);

            if (signalEvent.IsSet)
            {
                //this is the normal case, safe to dispose now and not rely on the finalizer
                signalEvent.Dispose();
            }

            return outShapes;
        }
    }
}
