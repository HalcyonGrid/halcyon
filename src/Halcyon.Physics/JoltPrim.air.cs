//
// The air model (ADR physics/0007 item 3): every physical object that is not a vehicle feels the air through the faces of its convex hulls (drag, lift, the torque that
// turns an arrow point-first, spin decay), a spinning round body adds a Magnus force, the air's buoyancy is a change of the body's gravity factor, and Jolt's own damping is off
// for it so that the drag is not counted twice.
//

using System;
using System.Collections.Generic;
using JoltPhysicsSharp;
using Halcyon.Physics.Manager;
using Halcyon.Physics.Manager.Vehicle;

namespace Halcyon.Physics
{
    public partial class JoltPrim
    {
        /// <summary>The pressure coefficient of a face: a flat plate's drag coefficient, one coefficient for every shape (ADR physics/0007 item 1).</summary>
        internal const float AIR_CP = 1.17f;

        /// <summary>The skin friction coefficient of a face (turbulent flat plate, order of magnitude; unsourced, ADR physics/0007 item 1).</summary>
        internal const float AIR_CF = 0.005f;

        private const float DEFAULT_LINEAR_DAMPING = 0.02f;
        private const float DEFAULT_ANGULAR_DAMPING = 0.05f;

        private AirFace[] _airFaces = new AirFace[0];
        private float _airReach;
        private float _displacedVolume;
        private float _magnusRadius;
        private bool _dampingOff;

        /// <summary>Whether the body is a vehicle (any type but none): vehicles are exempt from the air model, from physical buoyancy and keep Jolt's damping (decision 8).</summary>
        internal bool IsVehicle
        {
            get
            {
                lock (_properties)
                {
                    return _properties.VehicleProps != null && _properties.VehicleProps.Type != VehicleType.None;
                }
            }
        }

        /// <summary>Whether the air model acts on this body: a physical dynamic body that is not a vehicle.</summary>
        internal bool UnderAirModel
        {
            get { return IsFreeDynamic && !IsVehicle; }
        }

        /// <summary>
        /// Whether gravity's factor is the body's own weight trim less the air's buoyancy (the physical buoyancy), and not the old compensating force of a scripted buoyancy: the body is under the
        /// model and no script has set a buoyancy (a scripted one is the object's whole buoyancy, reading f; 0 means none).
        /// </summary>
        private bool UsesPhysicalBuoyancy
        {
            get { return UnderAirModel && _properties.Buoyancy == 0f; }
        }

        /// <summary>The volume that displaces the air (and the sea): the volume that has mass (reading j), the sum of the parts' hollowed volumes. m^3.</summary>
        internal float DisplacedVolume
        {
            get { return _displacedVolume; }
        }

        /// <summary>The gravity factor the body has now, for tests.</summary>
        internal float CurrentGravityFactor
        {
            get { return _gravityFactor; }
        }

        private float WaterHeight
        {
            get { return _scene.RegionSettings != null ? (float)_scene.RegionSettings.WaterHeight : 0f; }
        }

        private float AirDensityAt(float z)
        {
            return Atmosphere.AirDensity(z - WaterHeight);
        }

        /// <summary>The gravity factor of a body under the model: its weight trim less rho_air V / m (the air's weight over its own).</summary>
        private float PhysicalGravityFactor(float z)
        {
            float trim = _properties.Material.GravityMultiplier;
            if (!(_mass > 0f)) return trim;
            return trim - AirDensityAt(z) * _displacedVolume / _mass;
        }

        /// <summary>
        /// Jolt's own damping is off for a body under the air model (the model's drag is its drag) and Jolt's defaults for every other body: vehicles, and a body that is not physical
        /// (ADR physics/0007 item 3).
        /// </summary>
        private void UpdateDamping()
        {
            if (!_hasBody) return;

            bool off = UnderAirModel;
            if (off == _dampingOff) return;

            BodyLockInterface locks = _scene.World.System.BodyLockInterface;
            BodyLockWrite bodyLock;
            locks.LockWrite(_body, out bodyLock);
            try
            {
                if (bodyLock.Succeeded)
                {
                    MotionProperties motion = bodyLock.Body.MotionProperties;
                    motion.LinearDamping = off ? 0f : DEFAULT_LINEAR_DAMPING;
                    motion.AngularDamping = off ? 0f : DEFAULT_ANGULAR_DAMPING;
                    _dampingOff = off;
                }
            }
            finally
            {
                locks.UnlockWrite(bodyLock);
            }
        }

        /// <summary>
        /// The faces of this body's parts in the body's frame, within the body's budget (<see cref="AirFaceBuilder.MaxFacesPerBody"/>): each part's own faces (coplanar triangles merged) and, when
        /// they come to more, each part's share of the budget by its faces, the smallest dropped past it. Rebuilt with the compound.
        /// </summary>
        private void RebuildAirFaces()
        {
            List<(PhysicsShape Shape, LibreMetaverse.Vector3 Position, LibreMetaverse.Quaternion Rotation)> parts = new List<(PhysicsShape, LibreMetaverse.Vector3, LibreMetaverse.Quaternion)>();
            if (_myShape != null) parts.Add((_myShape, LibreMetaverse.Vector3.Zero, LibreMetaverse.Quaternion.Identity));
            foreach (KeyValuePair<JoltPrim, RelatedShapes> kvp in _childShapes)
            {
                if (kvp.Value.Attached && kvp.Value.ChildShape != null)
                    parts.Add((kvp.Value.ChildShape, kvp.Key._position, kvp.Key._rotation));
            }

            int natural = 0;
            foreach (var part in parts) natural += part.Shape.AirFaces(AirFaceBuilder.MaxFacesPerBody).Length;

            List<AirFace> faces = new List<AirFace>(Math.Min(natural, AirFaceBuilder.MaxFacesPerBody + 8));
            foreach (var part in parts)
            {
                int budget = natural <= AirFaceBuilder.MaxFacesPerBody
                    ? AirFaceBuilder.MaxFacesPerBody
                    : Math.Max(6, part.Shape.AirFaces(AirFaceBuilder.MaxFacesPerBody).Length * AirFaceBuilder.MaxFacesPerBody / natural);
                System.Numerics.Quaternion rotation = PhysUtil.OmvRotationToJolt(part.Rotation);
                System.Numerics.Vector3 position = PhysUtil.OmvVectorToJolt(part.Position);
                foreach (AirFace f in part.Shape.AirFaces(budget))
                {
                    faces.Add(new AirFace
                    {
                        Centre = position + System.Numerics.Vector3.Transform(f.Centre, rotation),
                        Normal = System.Numerics.Vector3.Transform(f.Normal, rotation),
                        Area = f.Area,
                    });
                }
            }

            if (faces.Count > AirFaceBuilder.MaxFacesPerBody)
            {
                faces.Sort((a, b) => b.Area.CompareTo(a.Area));
                faces.RemoveRange(AirFaceBuilder.MaxFacesPerBody, faces.Count - AirFaceBuilder.MaxFacesPerBody);
            }

            float reach = 0f;
            foreach (AirFace f in faces) reach = Math.Max(reach, f.Centre.Length());

            _magnusRadius = parts.Count == 1 && _myShape != null && _childShapes.Count == 0 ? _myShape.RoundRadius : 0f;
            _airFaces = faces.ToArray();
            _airReach = reach;
        }

        /// <summary>Number of faces the air model sees on this body.</summary>
        internal int AirFaceCount
        {
            get { return _airFaces.Length; }
        }

        /// <summary>
        /// The air's push on the body for one step, as impulses for the next: each face is a flat plate that feels 1/2 rho Cp A (u.n)^2 against its normal when its velocity into the air u (the body's
        /// velocity at the face, less the air's) is into it, and a skin friction 1/2 rho Cf A |u_t| u_t along it; the forces' sum is drag and lift and the sum of r x F the torque that turns an arrow
        /// point-first and slows a tumble. A spinning round body adds the Magnus force. Solver guards: in one step the force never removes more than the body's speed relative to the air, and the
        /// torque never turns the body faster than its own spin or the flow over its reach, whichever is more. The air's buoyancy is the gravity factor, set again only when it moves by more than 0.1%.
        /// </summary>
        private void ApplyAir(float timeStep)
        {
            if (!UnderAirModel || !(_mass > 0f)) return;

            System.Numerics.Vector3 position = Bodies.GetPosition(_body);
            System.Numerics.Quaternion rotation = Bodies.GetRotation(_body);
            System.Numerics.Vector3 centre = Bodies.GetCenterOfMassPosition(_body);
            System.Numerics.Vector3 velocity = Bodies.GetLinearVelocity(_body);
            System.Numerics.Vector3 spin = Bodies.GetAngularVelocity(_body);
            float rho = AirDensityAt(centre.Z);
            System.Numerics.Vector3 wind = _scene.AirVelocityAt(centre);
            Fluid sea = _scene.Sea;
            bool centreWet = sea.Contains(centre);
            System.Numerics.Vector3 flow = centreWet ? sea.VelocityAt(centre) : wind;

            System.Numerics.Vector3 force = System.Numerics.Vector3.Zero, torque = System.Numerics.Vector3.Zero;
            AirFace[] faces = _airFaces;
            for (int i = 0; i < faces.Length; i++)
            {
                AirFace f = faces[i];
                System.Numerics.Vector3 r = System.Numerics.Vector3.Transform(f.Centre, rotation) + position - centre;
                System.Numerics.Vector3 n = System.Numerics.Vector3.Transform(f.Normal, rotation);

                // a face whose centre is under the sea feels seawater, against the water's own velocity there (both drags of the sea, item 4; Jolt's are in ApplySea)
                System.Numerics.Vector3 faceAt = centre + r;
                bool wet = sea.Contains(faceAt);
                float fluidDensity = wet ? sea.Density : rho;
                System.Numerics.Vector3 u = velocity + System.Numerics.Vector3.Cross(spin, r) - (wet ? sea.VelocityAt(faceAt) : wind);
                float un = System.Numerics.Vector3.Dot(u, n);

                System.Numerics.Vector3 ff = System.Numerics.Vector3.Zero;
                if (un > 0f) ff -= 0.5f * fluidDensity * AIR_CP * f.Area * un * un * n;

                System.Numerics.Vector3 ut = u - un * n;
                ff -= 0.5f * fluidDensity * AIR_CF * f.Area * ut.Length() * ut;

                force += ff;
                torque += System.Numerics.Vector3.Cross(r, ff);
            }

            System.Numerics.Vector3 relative = velocity - flow;
            float relativeSpeed = relative.Length();
            if (_magnusRadius > 0f && !centreWet && relativeSpeed > 1e-3f && spin.LengthSquared() > 1e-6f)
            {
                // Sawicki, Hubbard and Stronge (2003): C_L = 1.5 S for S < 0.1, 0.09 + 0.6 S above, S = r w / v, w the spin across the velocity.
                System.Numerics.Vector3 axis = System.Numerics.Vector3.Cross(spin, relative);
                float across = axis.Length() / relativeSpeed;
                float s = _magnusRadius * across / relativeSpeed;
                float cl = s < 0.1f ? 1.5f * s : 0.09f + 0.6f * s;
                float area = (float)Math.PI * _magnusRadius * _magnusRadius;
                if (axis.LengthSquared() > 0f) force += 0.5f * rho * area * cl * relativeSpeed * relativeSpeed * System.Numerics.Vector3.Normalize(axis);
            }

            // the guards
            float dv = force.Length() * timeStep / _mass;
            if (dv > relativeSpeed && dv > 0f) force *= relativeSpeed / dv;

            System.Numerics.Matrix4x4 inverseInertia = Bodies.GetInverseInertia(_body);
            System.Numerics.Vector3 dw = System.Numerics.Vector3.Transform(torque * timeStep, inverseInertia);
            float wLimit = Math.Max(spin.Length(), _airReach > 0f ? relativeSpeed / _airReach : 0f);
            float dwl = dw.Length();
            if (dwl > wLimit && dwl > 0f) torque *= wLimit / dwl;

            if (force != System.Numerics.Vector3.Zero) _scene.PendingImpulses.AddImpulse(_body, force * timeStep);
            if (torque != System.Numerics.Vector3.Zero) _scene.PendingImpulses.AddAngularImpulse(_body, torque * timeStep);

            if (UsesPhysicalBuoyancy && WantsGravity)
            {
                float factor = PhysicalGravityFactor(centre.Z);
                if (Math.Abs(factor - _gravityFactor) > 0.001f) SetBodyGravityFactor(factor);
            }

            ApplySea(timeStep, sea, centre, velocity, spin);
        }

        // ---- the sea (ADR physics/0007 item 4) ----

        /// <summary>Jolt's own drag terms in its buoyancy call, at their documented values: they damp the heave the flat sea cannot radiate away (spike S5).</summary>
        private const float SEA_LINEAR_DRAG = 0.5f, SEA_ANGULAR_DRAG = 0.01f;

        /// <summary>Steps a body in the sea must be still for before it may sleep (1.5 s): a floating body does not sleep while its submerged volume is changing.</summary>
        private const int SEA_QUIET_STEPS = 100;

        private int _seaQuietSteps;
        private bool _inSea;

        /// <summary>
        /// The sea's buoyancy: for a body that touches or is under the sea's surface and has no scripted buoyancy (reading f), Jolt's buoyancy impulse, which clips the body's shape against the surface
        /// and gives it rho_sea V_submerged g with its two drag terms and the water's velocity: the density it is fed is rho_sea V_displacing / m (reading j: Jolt takes the fluid's density as that ratio
        /// times m / V_shape), so a hollow prim floats or sinks by its material alone. Called through the body's write lock: the BodyInterface form does nothing in this binding (spike S5).
        /// </summary>
        private void ApplySea(float timeStep, Fluid sea, System.Numerics.Vector3 centre, System.Numerics.Vector3 velocity, System.Numerics.Vector3 spin)
        {
            WorldBounds bounds = GetWorldBounds();
            float lowest = bounds.Center.Z - bounds.Extents.Z;
            _inSea = lowest < sea.SurfacePoint.Z;
            if (!_inSea)
            {
                _seaQuietSteps = 0;
                return;
            }

            _seaQuietSteps = velocity.LengthSquared() < 1e-6f && spin.LengthSquared() < 1e-6f ? _seaQuietSteps + 1 : 0;

            if (_properties.Buoyancy != 0f || !(_mass > 0f) || !(_displacedVolume > 0f)) return;

            float ratio = sea.Density * _displacedVolume / _mass;
            System.Numerics.Vector3 surface = sea.SurfacePoint, normal = sea.SurfaceNormal, current = sea.VelocityAt(centre);
            System.Numerics.Vector3 gravity = _scene.World.System.Gravity;

            // Jolt scales the buoyancy by the body's own gravity factor (the air's buoyancy and the weight trim are in it); the sea's does not depend on either (ADR item 2: an object with a trim of
            // 0 is pushed up by its displaced water's weight against none of its own), so the factor is 1 for the call.
            float factor = _gravityFactor;
            bool wrapped = Math.Abs(factor - 1f) > 1e-4f;
            if (wrapped) Bodies.SetGravityFactor(_body, 1f);
            try
            {
                BodyLockInterface locks = _scene.World.System.BodyLockInterface;
                BodyLockWrite bodyLock;
                locks.LockWrite(_body, out bodyLock);
                try
                {
                    if (bodyLock.Succeeded)
                        bodyLock.Body.ApplyBuoyancyImpulse(surface, normal, ratio, SEA_LINEAR_DRAG, SEA_ANGULAR_DRAG, current, gravity, timeStep);
                }
                finally
                {
                    locks.UnlockWrite(bodyLock);
                }
            }
            finally
            {
                if (wrapped) Bodies.SetGravityFactor(_body, factor);
            }
        }

        /// <summary>
        /// A body asleep in the sea that has not been still for <see cref="SEA_QUIET_STEPS"/> steps is woken: Jolt sleeps a body at 3 cm/s, which is above what a floating body settles at (spike S5's
        /// raft slept 3.6 mm high). Called for a sleeping body.
        /// </summary>
        private void KeepFloatingBodyAwake()
        {
            if (_inSea && _seaQuietSteps < SEA_QUIET_STEPS && IsFreeDynamic && _properties.Buoyancy == 0f && !IsVehicle)
            {
                Bodies.ActivateBody(_body);
            }
        }
    }
}
