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
        private float _airMaxArea;

        // the sleep rule (ADR physics/0007 item 6): when the wind at a sleeping body was last looked at against what holds it
        private System.Numerics.Vector3 _windAtCheck = new System.Numerics.Vector3(float.NaN);
        private int _nextWindCheckStep;

        // the load cadence: calls until the air's forces are next applied, and the time those calls came to
        private int _airCountdown = int.MinValue;
        private float _airElapsed;

        /// <summary>The wind's change at a sleeping body that is looked at again at once, m/s; and the steps between looks otherwise (2 s at 15 ms).</summary>
        internal const float WIND_CHANGE_TO_RECHECK = 0.25f;
        internal const int WIND_RECHECK_STEPS = (int)(2.0f / JoltScene.TIMESTEP_IN_SECONDS);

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

        /// <summary>
        /// Whether the fluid model acts on this body at all (the air's and the liquid's bits, <see cref="FluidModel"/>): a physical dynamic body that is not a vehicle. Vehicles are the only bodies out of
        /// it whatever the bits say.
        /// </summary>
        internal bool UnderSeaModel
        {
            get { return IsFreeDynamic && !IsVehicle; }
        }

        /// <summary>
        /// Whether the air's drag acts on this body: it is under the model and <see cref="FluidBits.AirDrag"/> is set. Jolt's own damping is off exactly then (the model's drag is its drag, never counted
        /// twice and never missing), and on for every other body.
        /// </summary>
        internal bool UnderAirModel
        {
            get { return UnderSeaModel && Has(FluidBits.AirDrag); }
        }

        /// <summary>Whether a bit of the body's fluid model is set.</summary>
        private bool Has(int bit)
        {
            lock (_properties) return (FluidBits.OnBits(_properties.FluidOff) & bit) != 0;
        }

        /// <summary>
        /// Whether gravity's factor is the body's own weight trim less the air's buoyancy (the physical buoyancy), and not the old compensating force of a scripted buoyancy: the body is under the
        /// model, <see cref="FluidBits.AirBuoyancy"/> is set and no script has set a buoyancy (a scripted one is the object's whole buoyancy, reading f; 0 means none).
        /// </summary>
        private bool UsesPhysicalBuoyancy
        {
            get { return UnderSeaModel && _properties.Buoyancy == 0f && Has(FluidBits.AirBuoyancy); }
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
            _airMaxArea = LargestProjection(_airFaces, _magnusRadius);
        }

        /// <summary>
        /// The largest area the wind can meet, m^2: the most of the faces that face one of the body's six axis directions (each face counted by the square of its share of the direction, as the face model counts it), and a round body's frontal circle.
        /// It bounds the wind's largest push on a body (1/2 rho Cp A |w|^2), which the sleep rule weighs against what holds the body.
        /// </summary>
        internal static float LargestProjection(AirFace[] faces, float roundRadius)
        {
            float largest = roundRadius > 0f ? (float)Math.PI * roundRadius * roundRadius : 0f;
            System.Numerics.Vector3[] directions =
            {
                System.Numerics.Vector3.UnitX, -System.Numerics.Vector3.UnitX,
                System.Numerics.Vector3.UnitY, -System.Numerics.Vector3.UnitY,
                System.Numerics.Vector3.UnitZ, -System.Numerics.Vector3.UnitZ,
            };
            foreach (System.Numerics.Vector3 d in directions)
            {
                float sum = 0f;
                for (int i = 0; i < faces.Length; i++)
                {
                    float facing = System.Numerics.Vector3.Dot(faces[i].Normal, d);
                    if (facing > 0f) sum += facing * facing * faces[i].Area;
                }

                largest = Math.Max(largest, sum);
            }

            for (int i = 0; i < faces.Length; i++) largest = Math.Max(largest, faces[i].Area);
            return largest;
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
            if (!UnderSeaModel || !(_mass > 0f)) return;

            int fluid;
            lock (_properties) fluid = FluidBits.OnBits(_properties.FluidOff);
            System.Numerics.Vector3 position = Bodies.GetPosition(_body);
            System.Numerics.Quaternion rotation = Bodies.GetRotation(_body);
            System.Numerics.Vector3 centre = Bodies.GetCenterOfMassPosition(_body);
            System.Numerics.Vector3 velocity = Bodies.GetLinearVelocity(_body);
            System.Numerics.Vector3 spin = Bodies.GetAngularVelocity(_body);
            float rho = AirDensityAt(centre.Z);
            // the flow's own velocity is an input of the drag only while its bit is set: without it the air is still air and the sea still water
            System.Numerics.Vector3 wind = (fluid & FluidBits.AirWind) != 0 ? _scene.AirVelocityAt(centre) : System.Numerics.Vector3.Zero;
            Fluid sea = _scene.Sea;
            bool centreWet = sea.Contains(centre);
            System.Numerics.Vector3 flow = centreWet ? CurrentOf(fluid, sea, centre) : wind;

            // the load cadence (ADR physics/0007 item 6): the faces' forces are applied every 1, 2, 4 or 8 calls as an impulse of the time those calls came to; a body in the sea, whose drag is far
            // stronger, every step. The air's buoyancy and the sea are every step.
            int interval = _inSea ? 1 : _scene.AirCadence.Interval;
            // each body has its own phase (its first application comes after a few calls by its body's number) so that a thousand bodies made together do not all push in the same step
            if (_airCountdown == int.MinValue) _airCountdown = 1 + (int)(_body.ID % (uint)interval);
            if (_airCountdown > interval) _airCountdown = interval;
            _airElapsed += timeStep;
            if (--_airCountdown <= 0)
            {
                _airCountdown = interval;
                _scene.AirApplications++;
                float elapsed = _airElapsed;
                _airElapsed = 0f;

                // the faces' forces are the air's with AirDrag, the sea's with LiquidDrag, and the Magnus force is its own bit
                bool wetForces = (_inSea || centreWet) && (fluid & FluidBits.LiquidDrag) != 0;
                if ((fluid & (FluidBits.AirDrag | FluidBits.AirMagnus)) != 0 || wetForces) ApplyAirForces(elapsed, fluid, position, rotation, centre, velocity, spin, rho, wind, sea, flow, centreWet);
            }

            if (UsesPhysicalBuoyancy && WantsGravity)
            {
                float factor = PhysicalGravityFactor(centre.Z);
                if (Math.Abs(factor - _gravityFactor) > 0.001f) SetBodyGravityFactor(factor);
            }

            ApplySea(timeStep, fluid, sea, centre, velocity, spin);
        }

        /// <summary>The liquid's own velocity at a point: the sea's current while <see cref="FluidBits.LiquidCurrent"/> is set, still water otherwise.</summary>
        private static System.Numerics.Vector3 CurrentOf(int fluid, Fluid sea, System.Numerics.Vector3 at)
        {
            return (fluid & FluidBits.LiquidCurrent) != 0 ? sea.VelocityAt(at) : System.Numerics.Vector3.Zero;
        }

        /// <summary>The face model's forces and the Magnus force, as impulses of <paramref name="timeStep"/> (the time since the forces were last applied) for the next step, with the solver guards.</summary>
        private void ApplyAirForces(float timeStep, int fluid, System.Numerics.Vector3 position, System.Numerics.Quaternion rotation, System.Numerics.Vector3 centre, System.Numerics.Vector3 velocity,
            System.Numerics.Vector3 spin, float rho, System.Numerics.Vector3 wind, Fluid sea, System.Numerics.Vector3 flow, bool centreWet)
        {
            // the script's fine tuning: the multiples of Cp and Cf for a face in the air, and one multiple of both for a face in the sea
            float cp, cf, waterScale;
            lock (_properties)
            {
                cp = AIR_CP * (_properties.AirPressureScale ?? 1f);
                cf = AIR_CF * (_properties.AirSkinFrictionScale ?? 1f);
                waterScale = _properties.LiquidDragScale ?? 1f;
            }

            bool airDrag = (fluid & FluidBits.AirDrag) != 0, liquidDrag = (fluid & FluidBits.LiquidDrag) != 0, magnus = (fluid & FluidBits.AirMagnus) != 0;

            System.Numerics.Vector3 force = System.Numerics.Vector3.Zero, torque = System.Numerics.Vector3.Zero;
            AirFace[] faces = _airFaces;
            for (int i = 0; i < faces.Length; i++)
            {
                AirFace f = faces[i];
                System.Numerics.Vector3 r = System.Numerics.Vector3.Transform(f.Centre, rotation) + position - centre;
                System.Numerics.Vector3 n = System.Numerics.Vector3.Transform(f.Normal, rotation);

                // a face whose centre is under the sea feels seawater, against the water's own velocity there (both drags of the sea, Jolt's are in ApplySea)
                System.Numerics.Vector3 faceAt = centre + r;
                bool wet = sea.Contains(faceAt);
                if (wet ? !liquidDrag : !airDrag) continue;   // a face feels the medium it is in only while that medium's drag bit is set
                float fluidDensity = wet ? sea.Density : rho;
                float faceCp = wet ? AIR_CP * waterScale : cp;
                float faceCf = wet ? AIR_CF * waterScale : cf;
                System.Numerics.Vector3 u = velocity + System.Numerics.Vector3.Cross(spin, r) - (wet ? CurrentOf(fluid, sea, faceAt) : wind);
                float un = System.Numerics.Vector3.Dot(u, n);

                System.Numerics.Vector3 ff = System.Numerics.Vector3.Zero;
                if (un > 0f) ff -= 0.5f * fluidDensity * faceCp * f.Area * un * un * n;

                System.Numerics.Vector3 ut = u - un * n;
                ff -= 0.5f * fluidDensity * faceCf * f.Area * ut.Length() * ut;

                force += ff;
                torque += System.Numerics.Vector3.Cross(r, ff);
            }

            System.Numerics.Vector3 relative = velocity - flow;
            float relativeSpeed = relative.Length();
            if (magnus && _magnusRadius > 0f && !centreWet && relativeSpeed > 1e-3f && spin.LengthSquared() > 1e-6f)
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
        }

        // ---- the per-object controls (ADR physics/0007 item 6): the whole set of fine tuning a script has beside the density, llSetBuoyancy and the gravity multiplier ----

        /// <summary>The largest multiple of a coefficient a script may ask for (a tenfold drag is a parachute; the solver guards hold whatever it asks).</summary>
        internal const float MAX_COEFFICIENT_SCALE = 100f;

        /// <summary>The largest rolling resistance a script may ask for (a coefficient of 1 is a wheel in sand).</summary>
        internal const float MAX_ROLLING_RESISTANCE = 1f;

        /// <summary>Whether the body is out of Jolt's damping, which is what a body under the air model is; the other bodies have Jolt's own. For tests.</summary>
        internal bool DampingIsJolts
        {
            get { return !_dampingOff; }
        }

        /// <summary>
        /// Switches the named bits of <see cref="FluidBits"/> on or off and leaves every other bit as it was (as <c>llSetStatus</c> does). Every bit is on by default. A bit this code does not define is
        /// ignored. Jolt's own air damping applies exactly while <see cref="FluidBits.AirDrag"/> is off.
        /// </summary>
        public void SetFluidModel(int flags, bool on)
        {
            int named = FluidBits.Known(flags);
            if (named == 0) return;
            SetControl(() =>
            {
                int off = _properties.FluidOff ?? 0;
                off = on ? off & ~named : off | named;
                _properties.FluidOff = off == 0 ? (int?)null : off;
            }, true);
        }

        /// <summary>Whether every one of the named bits is on. False when none is named or when one is not a bit this code defines.</summary>
        public bool GetFluidModel(int flags)
        {
            if (flags == 0 || FluidBits.Known(flags) != flags) return false;
            lock (_properties) return (FluidBits.OnBits(_properties.FluidOff) & flags) == flags;
        }

        /// <summary>A multiple of the air's pressure coefficient Cp for this body: 1 by default, 0 to 100; a negative value (HAL_DEFAULT) returns it to 1.</summary>
        public float AirPressureScale
        {
            get { lock (_properties) return _properties.AirPressureScale ?? 1f; }
            set { SetControl(() => _properties.AirPressureScale = ScaleOrDefault(value, _properties.AirPressureScale), false); }
        }

        /// <summary>A multiple of the air's skin friction Cf for this body: 1 by default, 0 to 100; a negative value (HAL_DEFAULT) returns it to 1.</summary>
        public float AirSkinFrictionScale
        {
            get { lock (_properties) return _properties.AirSkinFrictionScale ?? 1f; }
            set { SetControl(() => _properties.AirSkinFrictionScale = ScaleOrDefault(value, _properties.AirSkinFrictionScale), false); }
        }

        /// <summary>A multiple of both of the liquid's drags (the faces' in seawater and Jolt's two terms) for this body: 1 by default, 0 to 100; a negative value (HAL_DEFAULT) returns it to 1.</summary>
        public float LiquidDragScale
        {
            get { lock (_properties) return _properties.LiquidDragScale ?? 1f; }
            set { SetControl(() => _properties.LiquidDragScale = ScaleOrDefault(value, _properties.LiquidDragScale), false); }
        }

        /// <summary>The rolling resistance C_rr this body rolls with in place of the pair's (0 to 1), or null while it has none; a negative value (HAL_DEFAULT) gives the override up.</summary>
        public float? RollingResistanceOverride
        {
            get { lock (_properties) return _properties.RollingResistance; }
            set
            {
                float v = value ?? -1f;
                SetControl(() => _properties.RollingResistance = float.IsFinite(v) ? (v < 0f ? (float?)null : Math.Min(v, MAX_ROLLING_RESISTANCE)) : _properties.RollingResistance, false);
            }
        }

        /// <summary>The value of a multiple a script asked for: held to 0 to 100, a negative one meaning "the default" (null: not stored, an absent field is the default), a value that is not a number changing nothing.</summary>
        private static float? ScaleOrDefault(float asked, float? current)
        {
            if (!float.IsFinite(asked)) return current;
            if (asked < 0f) return null;
            return Math.Min(asked, MAX_COEFFICIENT_SCALE);
        }

        /// <summary>
        /// Sets a control on the simulation thread, as every other property of the body is set. A control set while the body is not physical is kept for the day it is (as a scripted buoyancy is), and
        /// the object is asked to be saved either way, so that a restart before anything else saves the group does not lose it.
        /// </summary>
        private void SetControl(Action apply, bool refreshGravityAndDamping)
        {
            _scene.QueueCommand(new Commands.GenericSyncCmd(this, scene =>
            {
                lock (_properties)
                {
                    apply();
                }

                if (_isPhysical && refreshGravityAndDamping)
                {
                    ChangeGravityIfNeeded();
                }

                RequestPhysicsNeedsPersistence();
            }));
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
        private void ApplySea(float timeStep, int fluid, Fluid sea, System.Numerics.Vector3 centre, System.Numerics.Vector3 velocity, System.Numerics.Vector3 spin)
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

            // The two bits share Jolt's one call and are switched apart through its arguments: its buoyancy impulse is the density it is fed (a ratio of 0 is no buoyancy and leaves the drag terms as
            // they are) and its drag terms are its own arguments (0 is no drag and leaves the buoyancy as it is).
            bool buoyed = (fluid & FluidBits.LiquidBuoyancy) != 0, dragged = (fluid & FluidBits.LiquidDrag) != 0;
            if (!buoyed && !dragged) return;

            float waterScale;
            lock (_properties) waterScale = dragged ? (_properties.LiquidDragScale ?? 1f) : 0f;
            float ratio = buoyed ? sea.Density * _displacedVolume / _mass : 0f;
            System.Numerics.Vector3 surface = sea.SurfacePoint, normal = sea.SurfaceNormal, current = CurrentOf(fluid, sea, centre);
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
                        bodyLock.Body.ApplyBuoyancyImpulse(surface, normal, ratio, SEA_LINEAR_DRAG * waterScale, SEA_ANGULAR_DRAG * waterScale, current, gravity, timeStep);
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
        /// The force the sea lifts the body with, N: what <see cref="ApplySea"/>'s buoyancy comes to, rho_sea V_submerged g, and 0 where it applies none (out of the sea, a scripted buoyancy, the
        /// liquid's buoyancy off, not under the model). The part of the shape that is under the surface is Jolt's own answer: the velocity its buoyancy call gives the body at rest, for a neutral
        /// buoyancy, a gravity of 1 and a time of 1, is that part.
        /// </summary>
        internal float SeaLift()
        {
            if (!UnderSeaModel || _properties.Buoyancy != 0f || !(_displacedVolume > 0f) || !Has(FluidBits.LiquidBuoyancy)) return 0f;

            Fluid sea = _scene.Sea;
            WorldBounds bounds = GetWorldBounds();
            if (bounds.Center.Z - bounds.Extents.Z >= sea.SurfacePoint.Z) return 0f;

            System.Numerics.Vector3 gravity = _scene.World.System.Gravity;
            return sea.Density * _displacedVolume * gravity.Length() * SubmergedPart(sea);
        }

        /// <summary>The part of the body's shape that is under the fluid's surface, 0 to 1. The body is left as it was.</summary>
        private float SubmergedPart(Fluid sea)
        {
            System.Numerics.Vector3 surface = sea.SurfacePoint, normal = sea.SurfaceNormal, still = System.Numerics.Vector3.Zero, down = -System.Numerics.Vector3.UnitZ;
            float part = 0f;

            float factor = _gravityFactor;   // Jolt scales the call by the body's gravity factor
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
                    {
                        Body body = bodyLock.Body;
                        System.Numerics.Vector3 velocity = body.GetLinearVelocity(), spin = body.GetAngularVelocity();
                        body.SetLinearVelocity(still);
                        body.SetAngularVelocity(still);
                        body.ApplyBuoyancyImpulse(surface, normal, 1f, 0f, 0f, still, down, 1f);
                        part = body.GetLinearVelocity().Z;
                        body.SetLinearVelocity(velocity);
                        body.SetAngularVelocity(spin);
                    }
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

            return Math.Clamp(part, 0f, 1f);
        }

        /// <summary>Whether the body is asleep (not active in Jolt).</summary>
        internal bool IsSleeping
        {
            get { return HasActor && !Bodies.IsActive(_body); }
        }

        /// <summary>The weight this body presses on what it rests on, N: its own weight (the trim and the air's buoyancy in the gravity factor; a scripted buoyancy's whole vertical rule), less the sea's lift.</summary>
        private float RestingWeight()
        {
            float factor;
            if (!WantsGravity) factor = 0f;
            else if (UsesPhysicalBuoyancy) factor = Math.Max(_gravityFactor, 0f);
            else factor = Math.Abs(_properties.Material.GravityMultiplier - _properties.Buoyancy);

            float g = Math.Abs(Settings.Instance.Gravity);
            return Math.Max(0f, _mass * g * factor - SeaLift());
        }

        /// <summary>
        /// The sleep rule (ADR physics/0007 item 6, spike S6): a body at rest on something stays asleep while the wind's largest push on it, 1/2 rho Cp A_max |w|^2, is less than what holds it, mu_s m g
        /// (C_rr m g for a round body); mu is the pair with the ground (what a body rests on is not known without asking its contacts, and the terrain is what most things rest on). A body in the sea
        /// is weighed against the current and the sea's density with its weight less the sea's push. The rule is looked at again after 2 s, and at once when the wind at the body has changed by 0.25 m/s
        /// since it was last looked at. A body the rule wakes is in the model like any other until Jolt puts it to sleep again. Called for a sleeping body; returns whether it woke it.
        /// </summary>
        private bool WakeIfTheWindPushesHarderThanWhatHolds()
        {
            if (!UnderSeaModel || !(_mass > 0f) || !(_airMaxArea > 0f)) return false;

            // the flow pushes through the faces' drag: the wind needs AirWind and AirDrag, the current LiquidCurrent and LiquidDrag
            int fluid;
            lock (_properties) fluid = FluidBits.OnBits(_properties.FluidOff);
            int needed = _inSea ? FluidBits.LiquidCurrent | FluidBits.LiquidDrag : FluidBits.AirWind | FluidBits.AirDrag;
            if ((fluid & needed) != needed) return false;

            System.Numerics.Vector3 centre = Bodies.GetCenterOfMassPosition(_body);
            Fluid sea = _scene.Sea;
            System.Numerics.Vector3 flow = _inSea ? sea.VelocityAt(centre) : _scene.AirVelocityAt(centre);

            int step = _scene.StepSerial;
            bool changed = float.IsNaN(_windAtCheck.X) || (flow - _windAtCheck).Length() > WIND_CHANGE_TO_RECHECK;
            if (!changed && step < _nextWindCheckStep) return false;

            _windAtCheck = flow;
            _nextWindCheckStep = step + WIND_RECHECK_STEPS;

            float density = _inSea ? sea.Density : AirDensityAt(centre.Z);
            float cpScale;
            lock (_properties) cpScale = _inSea ? (_properties.LiquidDragScale ?? 1f) : (_properties.AirPressureScale ?? 1f);
            float push = 0.5f * density * AIR_CP * cpScale * _airMaxArea * flow.LengthSquared();
            if (!(push > 0f)) return false;

            Material material = _properties.MaterialImpl;
            float? own;
            lock (_properties) own = _properties.RollingResistance;
            float mu = RollsOnContacts ? (own ?? Material.CombineRollingResistance(material, Material.GROUND)) : Material.CombineStaticFriction(material, Material.GROUND);
            if (_scene.WindSleepRule && push <= mu * RestingWeight()) return false;

            Bodies.ActivateBody(_body);
            _windAtCheck = new System.Numerics.Vector3(float.NaN);   // looked at afresh when it sleeps again
            return true;
        }

        /// <summary>
        /// A body asleep in the sea that has not been still for <see cref="SEA_QUIET_STEPS"/> steps is woken: Jolt sleeps a body at 3 cm/s, which is above what a floating body settles at (spike S5's
        /// raft slept 3.6 mm high). Called for a sleeping body; returns whether it woke it.
        /// </summary>
        private bool KeepFloatingBodyAwake()
        {
            if (!_inSea || _seaQuietSteps >= SEA_QUIET_STEPS || !IsFreeDynamic || _properties.Buoyancy != 0f || IsVehicle || !Has(FluidBits.LiquidBuoyancy)) return false;

            Bodies.ActivateBody(_body);
            return true;
        }
    }
}
