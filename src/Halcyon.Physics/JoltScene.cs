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
using System.Collections.Generic;
using Halcyon.Physics.Manager;
using log4net;
using System.Reflection;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Region.Interfaces;

namespace Halcyon.Physics
{
    /// <summary>
    /// A region's physics: the Jolt world, the threads that drive it, and the command queue
    /// through which the rest of the simulator changes it.
    /// </summary>
    /// <remarks>
    /// Ported from the PhysX engine's PhysxScene with the threads, timing and command queue
    /// unchanged. Contacts are in JoltScene.Contacts.cs; avatars are <see cref="JoltCharacter"/>.
    /// </remarks>
    public partial class JoltScene : IDisposable
    {
        [Flags]
        public enum AddPrimShapeFlags
        {
            None = 0,
            Physical                    = (1 << 0),
            FromSceneStartup            = (1 << 1),
            Phantom                     = (1 << 2),
            WantsCollisionNotification  = (1 << 3),
            StartSuspended              = (1 << 4),
            Interpolate                 = (1 << 5),
            FromCrossing                = (1 << 6)
        }

        public const int TIMESTEP = 15;
        public const float TIMESTEP_IN_SECONDS = TIMESTEP / 1000.0f;
        public const float DILATED_TIMESTEP_IN_SECONDS = TIMESTEP_IN_SECONDS * 2.0f;

        /// <summary>
        /// The farthest from the origin, on any axis, that a body is placed (a script's move, an edit): <see cref="PhysUtil.MaxPlacementCoordinate"/>, 8192 m. A body rezzed higher falls as usual
        /// (tested at 10,000 and 100,000 m); a placement beyond it is refused by the physics layer, so llSetRegionPos holds its height to it and answers 0 (decision 2).
        /// </summary>
        public const float MaxPlacementCoordinate = PhysUtil.MaxPlacementCoordinate;

        /// <summary>
        /// The most speed, m/s, a placement (llSetPos or llSetRot of an object, the placement watch) may give the bodies it
        /// overlaps through the engine pushing them out of the way, over the next <see cref="PlacementWatchSteps"/> steps.
        /// A body that was already going faster keeps its speed. Two metres a second is a shove; ten steps of gravity (0.15 s)
        /// on a body at rest is 1.5 m/s, so what falls normally in those steps is not held back.
        /// </summary>
        public const float PlacementSpeedBound = 2.0f;

        /// <summary>How many steps after a placement the bodies it overlapped are held to <see cref="PlacementSpeedBound"/>.</summary>
        public const int PlacementWatchSteps = 10;

        /// <summary>A placed prim, and the speed limit of each body it has overlapped since: see <see cref="WatchPlacement"/>.</summary>
        private sealed class PlacementWatch
        {
            public JoltPrim Placed;
            public Dictionary<JoltPhysicsSharp.BodyID, KeyValuePair<float, float>> Limits = new Dictionary<JoltPhysicsSharp.BodyID, KeyValuePair<float, float>>();
            public int StepsLeft;
        }

        private readonly List<PlacementWatch> _placementWatches = new List<PlacementWatch>();
        public const int SIMULATE_DELAY_TO_BEGIN_DILATION = (int)(TIMESTEP * 1.9f);

        private const int UPDATE_WATCHDOG_FRAMES = 200;
        private const int CHECK_EXPIRED_KINEMATIC_FRAMES = (int) ((1.0f / TIMESTEP_IN_SECONDS) * 60.0f);
        private const int UPDATE_FPS_FRAMES = 30;

        /// <summary>The configuration section. The PhysX engine's name is not read any more (ADR 0039).</summary>
        public const string CONFIG_SECTION = "Jolt";

        private static readonly ILog m_log
            = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private JoltWorld _world;
        private JoltWorldLimits _limits;
        private Meshing.MeshingStage _meshingStage;

        private Thread HeartbeatThread;
        private Thread TimingThread;
        private ManualResetEventSlim _timingSignal = new ManualResetEventSlim(true);
        private uint _lastSimulate;
        private int _frameNum;

        private Halcyon.Framework.LocklessQueue<Commands.ICommand> _currentCommandQueue = new Halcyon.Framework.LocklessQueue<Commands.ICommand>();
        private Halcyon.Framework.LocklessQueue<Commands.ICommand> _waitingCommandQueue = new Halcyon.Framework.LocklessQueue<Commands.ICommand>();

        private HashSet<JoltPrim> _allPrims = new HashSet<JoltPrim>();
        private HashSet<JoltPrim> _dynPrims = new HashSet<JoltPrim>();
        private HashSet<JoltPrim> _collisionRepeatPrims = new HashSet<JoltPrim>();

        private delegate void TaintHandler(JoltPrim prim, TaintType taint);
        private readonly Dictionary<TaintType, TaintHandler> _taintHandlers;

        private KinematicManager _kinematicManager = new KinematicManager();

        private class DelayedCommandInfo
        {
            public Commands.ICommand Initiator;
            public Dictionary<Type, LinkedListNode<Commands.ICommand>> TopCullables;
            public LinkedList<Commands.ICommand> Commands;
        }

        /// <summary>
        /// Stores commands that are being delayed pending execution of an async operation on a prim (such as meshing)
        /// This ensures a proper order of execution for physics commands
        /// </summary>
        private Dictionary<JoltPrim, DelayedCommandInfo> _delayedCommands = new Dictionary<JoltPrim, DelayedCommandInfo>();

        /// <summary>
        /// Holds the avatar/character actors in the scene
        /// </summary>
        private HashSet<JoltCharacter> _charActors = new HashSet<JoltCharacter>();

        private volatile bool _stop = false;
        private bool _simulating = false;

        private uint _lastFpsCalc = (uint)Environment.TickCount;
        private short _framesSinceLastFpsCalc = 0;
        private volatile float _currFps = 60.0f;


        private uint _lastStepErrorLog;
        private int _assertFailuresSeen;

        private MovingIntegerAverage _frameTimeAvg = new MovingIntegerAverage(10);

        /// <summary>How often the air model's forces are applied: 1, 2, 4 or 8 steps, by how long the physics frames take (ADR physics/0007 item 6); the gauge <c>halcyon.physics.air.interval</c>.</summary>
        internal readonly AirCadence AirCadence = new AirCadence();

        /// <summary>
        /// The most probes of a climb the characters of a region make in one physics step (ADR physics/0009 section 3: a budget guard; a probe is 8 rays and 2 capsule sweeps and the budget is 0.2 ms
        /// a probe). A request over it waits for the avatar's next move.
        /// </summary>
        internal const int CLIMB_PROBES_PER_STEP = 8;

        /// <summary>The probes a step allows (a test lowers it; <see cref="CLIMB_PROBES_PER_STEP"/> otherwise).</summary>
        internal int ClimbProbeBudget = CLIMB_PROBES_PER_STEP;

        private long _climbsClimbed, _climbsAborted, _climbsRefused, _climbProbes;
        private int _climbProbesThisStep, _mostClimbProbes;

        /// <summary>Takes one of the step's probes: false when the step's budget is spent. Physics thread only.</summary>
        internal bool TryTakeClimbProbe()
        {
            if (_climbProbesThisStep >= ClimbProbeBudget) return false;

            _climbProbesThisStep++;
            if (_climbProbesThisStep > _mostClimbProbes) Volatile.Write(ref _mostClimbProbes, _climbProbesThisStep);
            Interlocked.Increment(ref _climbProbes);
            return true;
        }

        /// <summary>Counts one climb's outcome: the totals the metric <c>halcyon.physics.avatar.climbs</c> reads (ADR 0038 point 6: fields only).</summary>
        internal void NoteClimb(ClimbOutcome outcome)
        {
            switch (outcome)
            {
                case ClimbOutcome.Climbed: Interlocked.Increment(ref _climbsClimbed); break;
                case ClimbOutcome.Aborted: Interlocked.Increment(ref _climbsAborted); break;
                default: Interlocked.Increment(ref _climbsRefused); break;
            }
        }

        internal long ClimbCount(ClimbOutcome outcome)
        {
            switch (outcome)
            {
                case ClimbOutcome.Climbed: return Interlocked.Read(ref _climbsClimbed);
                case ClimbOutcome.Aborted: return Interlocked.Read(ref _climbsAborted);
                default: return Interlocked.Read(ref _climbsRefused);
            }
        }

        /// <summary>The probes made since the scene started (what the budget and the per-avatar guard let through).</summary>
        internal long ClimbProbesTotal { get { return Interlocked.Read(ref _climbProbes); } }

        /// <summary>The most probes made in any one step so far: never over <see cref="CLIMB_PROBES_PER_STEP"/>.</summary>
        internal int MostClimbProbesInAStep { get { return Volatile.Read(ref _mostClimbProbes); } }

        /// <summary>The interval the air forces are applied at now: 1, 2, 4 or 8 steps (the gauge's value).</summary>
        public int AirInterval
        {
            get { return AirCadence.Interval; }
        }

        /// <summary>Holds the air forces' interval at 1, 2, 4 or 8 steps and stops it changing with the load. For tests that compare two bodies' paths, which a different phase of the air's impulses would part.</summary>
        public void PinAirInterval(int interval)
        {
            AirCadence.Pin(interval);
        }

        /// <summary>
        /// How many times a body's air forces have been worked out since the scene started (what the load cadence thins out: one per body every 1, 2, 4 or 8 steps). Written on the simulation thread only. A
        /// test of what the cadence saves counts these, the work, where the time a step took says as much about the machine.
        /// </summary>
        internal long AirApplications;

        /// <summary>Whether a body asleep stays asleep while the wind's push is under what holds it (ADR physics/0007 item 6). On always; a test turns it off to measure what it saves.</summary>
        internal bool WindSleepRule = true;

        private LibreMetaverse.UUID _regionId;

        internal LibreMetaverse.UUID RegionID
        {
            get
            {
                return _regionId;
            }
        }

        private Queue<Commands.ICommand> _freedCommands = new Queue<Commands.ICommand>();

        /// <summary>
        /// Impulses and velocity changes for the next step. Give them here, not to the body
        /// interface, wherever the PhysX engine gave them to an actor (see <see cref="Physics.PendingImpulses"/>).
        /// </summary>
        internal readonly PendingImpulses PendingImpulses = new PendingImpulses();

        /// <summary>The prim or avatar of each body, by the body's user data</summary>
        private Dictionary<ulong, PhysicsActor> _bodyOwners = new Dictionary<ulong, PhysicsActor>();

        private Dictionary<JoltPrim, KeyValuePair<LibreMetaverse.Vector3, LibreMetaverse.Quaternion>> _kinematicTargets =
            new Dictionary<JoltPrim, KeyValuePair<LibreMetaverse.Vector3, LibreMetaverse.Quaternion>>();

        /// <summary>Where each avatar's inner body is to be moved in the next step.</summary>
        private Dictionary<JoltCharacter, System.Numerics.Vector3> _characterTargets = new Dictionary<JoltCharacter, System.Numerics.Vector3>();

        public float SimulationFPS
        {
            get
            {
                return _currFps;
            }
        }

        public bool Simulating
        {
            get
            {
                return _simulating;
            }
            set
            {
                _simulating = value;
            }
        }

        /// <summary>
        /// The Jolt world. Only the simulation (heartbeat) thread may touch it.
        /// </summary>
        internal JoltWorld World
        {
            get
            {
                return _world;
            }
        }

        internal Meshing.MeshingStage MeshingStageImpl
        {
            get
            {
                return _meshingStage;
            }
        }

        public int SimulationFrameTimeAvg
        {
            get 
            {
                return _frameTimeAvg.CalculateAverage();
            }
        }

        public uint CurrentFrameNum
        {
            get
            {
                return (uint)_frameNum;
            }
        }

        public Halcyon.Region.Interfaces.ITerrainChannel TerrainChannel { get; set; }

        public RegionSettings RegionSettings { get; set; }

        internal Debugging.ContactDebugManager ContactDebug { get; set; }

        internal IEnumerable<JoltPrim> DynamicPrims
        {
            get
            {
                return _dynPrims;
            }
        }

        Halcyon.Physics.Meshing.Meshmerizer _mesher;
        public Halcyon.Physics.Meshing.Meshmerizer Mesher 
        {
            get
            {
                return _mesher;
            }
        }

        internal LibreMetaverse.Vector2[] RegionWaterCurrents = null;
        internal LibreMetaverse.Vector2[] RegionWindGround = null;
        internal LibreMetaverse.Vector2[] RegionWindAloft = null;
        internal float[]                 RegionTerrainRanges = null;
        internal float[]                 RegionTerrainMaxHeights = null;

        public JoltScene()
        {
            _taintHandlers = new Dictionary<TaintType, TaintHandler>()
            {
                {TaintType.MadeDynamic, HandlePrimMadeDynamic},
                {TaintType.MadeStatic, HandlePrimMadeStatic},
                {TaintType.ChangedScale, HandlePrimChangedShape},
                {TaintType.ChangedShape, HandlePrimChangedShape}
            };

            ContactDebug = new Debugging.ContactDebugManager(this);
        }

        /// <summary>
        /// Reads the engine settings from the [Jolt] section. The PhysX engine's old section
        /// is not read (ADR 0039); <c>ObsoleteSettings</c> warns about it at start-up.
        /// </summary>
        internal static JoltWorldLimits ReadSettings(Halcyon.Configuration.IConfigSource config)
        {
            JoltWorldLimits limits = new JoltWorldLimits();

            Halcyon.Configuration.IConfig section = config == null ? null : config.Configs[CONFIG_SECTION];

            if (section != null)
            {
                Settings.Instance.UseCCD = section.GetBoolean("use_ccd", true);
                Settings.Instance.Gravity = section.GetFloat("gravity", -9.8f);
                Settings.Instance.ThrowOnSdkError = section.GetBoolean("throw_on_sdk_error", false);
                Settings.Instance.InstrumentMeshing = section.GetBoolean("instrument_meshing", false);

                limits.MaxBodies = section.GetInt("max_bodies", limits.MaxBodies);
                limits.MaxBodyPairs = section.GetInt("max_body_pairs", limits.MaxBodyPairs);
                limits.MaxContactConstraints = section.GetInt("max_contact_constraints", limits.MaxContactConstraints);
                limits.PenetrationSlop = section.GetFloat("penetration_slop", limits.PenetrationSlop);

                if (section.GetBoolean("use_visual_debugger", false))
                {
                    m_log.Warn("[Halcyon.Physics] use_visual_debugger is set, but the PhysX visual debugger is gone with PhysX; Jolt has no remote debugger. Ignored.");
                }
            }
            else
            {
                Settings.Instance.UseCCD = true;
                Settings.Instance.Gravity = -9.8f;
                Settings.Instance.ThrowOnSdkError = false;
                Settings.Instance.InstrumentMeshing = false;
            }

            limits.Gravity = Settings.Instance.Gravity;

            return limits;
        }

        /// <summary>
        /// Compiles the protobuf models of the stored physics data and has the JIT prepare
        /// every method of this assembly, once per process, so that the first prims and
        /// avatars of the first region do not stall the simulation thread. The PhysX plugin
        /// did this when the plugin selector loaded it.
        /// </summary>
        private static readonly Lazy<bool> s_preloaded = new Lazy<bool>(() =>
        {
            ProtoBuf.Meta.RuntimeTypeModel.Default[typeof(Material)].CompileInPlace();
            ProtoBuf.Meta.RuntimeTypeModel.Default[typeof(Meshing.ConvexHull)].CompileInPlace();
            ProtoBuf.Meta.RuntimeTypeModel.Default[typeof(PhysicsProperties)].CompileInPlace();
            ProtoBuf.Meta.RuntimeTypeModel.Default[typeof(Vehicle.DynamicsSimulationData)].CompileInPlace();
            ProtoBuf.Meta.RuntimeTypeModel.Default[typeof(Vehicle.VehicleProperties)].CompileInPlace();

            foreach (Type type in Assembly.GetExecutingAssembly().GetTypes())
            {
                foreach (MethodInfo method in type.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.NonPublic |
                    BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
                {
                    if (method.IsAbstract || method.ContainsGenericParameters || method.IsGenericMethod ||
                        method.IsGenericMethodDefinition || (method.Attributes & MethodAttributes.PinvokeImpl) > 0)
                        continue;

                    try
                    {
                        System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(method.MethodHandle);
                    }
                    catch
                    {
                    }
                }
            }

            return true;
        });

        public void Initialize(Halcyon.Configuration.IConfigSource config, LibreMetaverse.UUID regionId)
        {
            _ = s_preloaded.Value;

            _regionId = regionId;
            PhysicsMetrics.Register(this);
            _mesher = new Halcyon.Physics.Meshing.Meshmerizer();

            m_log.Info("[Halcyon.Physics] Creating Jolt scene");

            _limits = ReadSettings(config);

            _world = new JoltWorld(_limits);
            _assertFailuresSeen = JoltWorld.AssertFailures;
            SubscribeContactCallbacks();

            _meshingStage = new Meshing.MeshingStage(_mesher);
            _meshingStage.OnShapeNeedsFreeing += new Meshing.MeshingStage.ShapeNeedsFreeingDelegate(_meshingStage_OnShapeNeedsFreeing);

            _kinematicManager = new KinematicManager();

            //fire up our work loop
            HeartbeatThread = Watchdog.StartThread(new ThreadStart(Heartbeat), "Physics Heartbeat",
                ThreadPriority.Normal, false);

            // The PhysX engine raised this thread to TimeCritical through kernel32; the
            // managed priority is the portable equivalent (on Linux it takes effect only with
            // the right to raise priorities).
            TimingThread = Watchdog.StartThread(new ThreadStart(DoTiming), string.Format("Physics Timing"),
                ThreadPriority.Highest, false);
        }

        void _meshingStage_OnShapeNeedsFreeing(PhysicsShape shape)
        {
            this.QueueCommand(new Commands.DestroyShapeCmd { Shape = shape });
        }

        void DoTiming()
        {
            while (!_stop)
            {
                _timingSignal.Set();

                if (_frameNum % 100 == 0)
                {
                    Watchdog.UpdateThread();
                }

                Thread.Sleep(TIMESTEP);
                Interlocked.Increment(ref _frameNum);
            }
        }

        private void Heartbeat()
        {
            uint lastSimulateFrame = 0;
            while (!_stop)
            {
                uint startingFrame = (uint)Environment.TickCount;

                bool processedCommandsThisIteration = ProcessQueueCommands();
                uint uframe = (uint)_frameNum;

                if (_simulating && (uframe > lastSimulateFrame))
                {
                    uint tickCount = (uint)Environment.TickCount;
                    uint ticksSinceLastSimulate = Math.Max(tickCount - _lastSimulate, TIMESTEP);

                    _lastSimulate = (uint)Environment.TickCount;
                    lastSimulateFrame = uframe;

                    long simulateStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                    if (ticksSinceLastSimulate >= SIMULATE_DELAY_TO_BEGIN_DILATION)
                    {
                        Simulate(DILATED_TIMESTEP_IN_SECONDS, ticksSinceLastSimulate, uframe, true);
                        //m_log.DebugFormat("[PHYSICS]: Dilated simulate {0}", ticksSinceLastSimulate);
                    }
                    else
                    {
                        Simulate(ticksSinceLastSimulate * 0.001f, ticksSinceLastSimulate, uframe, false);
                    }

                    // how long the step took is what the air model's load cadence answers to
                    AirCadence.Observe(System.Diagnostics.Stopwatch.GetElapsedTime(simulateStarted).TotalMilliseconds);

                    ++_framesSinceLastFpsCalc;
                    if (uframe % UPDATE_WATCHDOG_FRAMES == 0)
                    {
                        Watchdog.UpdateThread();
                    }
                    if (uframe % CHECK_EXPIRED_KINEMATIC_FRAMES == 0)
                    {
                        this.CheckForExpiredKinematics();
                    }
                    if (uframe % UPDATE_FPS_FRAMES == 0)
                    {
                        this.UpdateFpsCalc();
                        //CheckForPhysicsLongFramesAndDebug();
                    }
                }

                _frameTimeAvg.AddValue((uint)Environment.TickCount - startingFrame);
                ContactDebug.OnFramePassed();
                _contactDebugCollecting = ContactDebug.Collecting;

                if (_currentCommandQueue.Count == 0)
                {
                    _timingSignal.Wait();
                }

                _timingSignal.Reset();
            }
        }

        public float Simulate(float timeStep, uint ticksSinceLastSimulate, uint frameNum, bool dilated)
        {
            _climbProbesThisStep = 0;
            WorkOutStaleInertia();
            PendingImpulses.Apply(_world.Bodies);
            StopLockedSpins();
            ApplyKinematicTargets();
            StepWorld(timeStep);
            LimitPlacementVelocities();
            UndoLockedTurns();

            // PhysX delivered contacts while fetching the step's results, before the prims synced.
            ProcessContactEvents(frameNum);

            ProcessDynamicPrimChanges(timeStep, ticksSinceLastSimulate, frameNum);
            ProcessCollisionRepeats(timeStep, ticksSinceLastSimulate, frameNum);

            //run avatar dynamics at 1/2 simulation speed (30fps nominal)
            if (frameNum % 2 == 0)
            {
                ProcessAvatarDynamics(timeStep, ticksSinceLastSimulate, frameNum);
            }
            else
            {
                // WORKAROUND (JoltCharacter, "carry a rider by the deck's displacement"): between its moves a rider is carried by the deck's step
                foreach (JoltCharacter character in _charActors)
                    character.CarryBetweenMoves();
            }

            // What the avatars met in the step moves them and corrects the prims (ADR physics/0008 item 1), after their own moves: the impulse is in the next one.
            ApplyAvatarHits();

            return 0.0f;
        }

        /// <summary>
        /// Before the step: whatever turn the commands have just given the objects with a locked axis, about
        /// that axis, is taken away, so the step cannot turn them about it.
        /// </summary>
        private void StopLockedSpins()
        {
            if (_axisLockedPrims.Count == 0) return;

            foreach (JoltPrim prim in _axisLockedPrims)
            {
                if (!prim.Disposed) prim.StopLockedSpinBeforeStep();
            }
        }

        /// <summary>
        /// After the step: what it turned the objects with a locked axis about that axis is put back, before
        /// anything reads their poses.
        /// </summary>
        private void UndoLockedTurns()
        {
            if (_axisLockedPrims.Count == 0) return;

            foreach (JoltPrim prim in _axisLockedPrims)
            {
                if (!prim.Disposed) prim.UndoLockedTurnAfterStep();
            }
        }

        /// <summary>The root prims that have taken a child while a batch of links was still going, and whose mass, centre of mass and inertia are not worked out yet.</summary>
        private readonly HashSet<JoltPrim> _staleInertiaPrims = new HashSet<JoltPrim>();

        internal void InertiaStale(JoltPrim prim)
        {
            _staleInertiaPrims.Add(prim);
        }

        /// <summary>Before a step: a body whose mass is waiting for the end of a batch of links gets it now, so a step never runs on a compound the body's mass and bounds do not match.</summary>
        private void WorkOutStaleInertia()
        {
            if (_staleInertiaPrims.Count == 0) return;

            foreach (JoltPrim prim in _staleInertiaPrims)
            {
                if (!prim.Disposed && prim.InertiaStale) prim.UpdateMassAndInertia();
            }

            _staleInertiaPrims.Clear();
        }

        /// <summary>The objects that have an axis locked, which the scene clears of spin about it before each step.</summary>
        private readonly HashSet<JoltPrim> _axisLockedPrims = new HashSet<JoltPrim>();

        internal void AxisLockChanged(JoltPrim prim, bool locked)
        {
            if (locked) _axisLockedPrims.Add(prim);
            else _axisLockedPrims.Remove(prim);
        }

        /// <summary>
        /// The air's velocity at a point, m/s: the input of the air model's wind (ADR physics/0007 item 6), the region's wind field as the vehicles read it
        /// (<c>VehicleDynamics.BuildWindData</c>): the ground field up to the water's height + the cell's highest terrain + its range (at least 15 m), the field aloft above it, each read
        /// bilinearly from the four cells round the point; no height profile. A point under the water's surface reads the ground field too (the sea's own flow is the currents, read through
        /// <see cref="Sea"/>). Zero while no field has been given: the air is still.
        /// </summary>
        internal System.Numerics.Vector3 AirVelocityAt(System.Numerics.Vector3 position)
        {
            LibreMetaverse.Vector2[] ground = RegionWindGround, aloft = RegionWindAloft;
            if (ground == null && aloft == null) return System.Numerics.Vector3.Zero;

            int cell = CellField.CellOf(position.Y) * CellField.Cells + CellField.CellOf(position.X);
            float[] ranges = RegionTerrainRanges, tops = RegionTerrainMaxHeights;
            float range = Math.Max(ranges != null && cell < ranges.Length ? ranges[cell] : 0f, 15f);
            float top = tops != null && cell < tops.Length ? tops[cell] : 0f;
            float water = RegionSettings != null ? (float)RegionSettings.WaterHeight : 0f;
            float boundary = water + top + range;

            return CellField.Sample(position.Z <= boundary ? ground : aloft, position);
        }

        /// <summary>The wind at a point of the region (region coordinates, m), m/s: what the air model's bodies feel there. For tests and the region's own checks; nothing in a script reads it.</summary>
        public LibreMetaverse.Vector3 WindVelocityAt(LibreMetaverse.Vector3 position)
        {
            System.Numerics.Vector3 v = AirVelocityAt(new System.Numerics.Vector3(position.X, position.Y, position.Z));
            return new LibreMetaverse.Vector3(v.X, v.Y, v.Z);
        }

        /// <summary>The region's sea as a fluid: salt water to the region's water height, moved by the region's currents (ADR physics/0007 item 4). The one place the sea is made.</summary>
        internal Fluid Sea
        {
            get
            {
                float height = RegionSettings != null ? (float)RegionSettings.WaterHeight : 0f;
                return Fluid.Seawater(height, RegionWaterCurrents);
            }
        }

        private int _stepSerial;

        /// <summary>Counts the steps taken: what the contact callbacks stamp their notes with, so that the simulation thread reads only the ones the step just taken made.</summary>
        internal int StepSerial
        {
            get { return System.Threading.Volatile.Read(ref _stepSerial); }
        }

        /// <summary>How many times a body has been put back on the ground it was in (a test reads that ordinary motion never needs it). Simulation thread only.</summary>
        internal int PutBackOnTheGround;

        private void StepWorld(float timeStep)
        {
            try
            {
                _stepSeconds = timeStep;
                System.Threading.Interlocked.Increment(ref _stepSerial);
                _world.Step(timeStep);
            }
            catch (InvalidOperationException e)
            {
                // A table sized by the limits is full. Jolt has dropped bodies or contacts this
                // step and carries on; the region keeps running with physics degraded, so say so
                // loudly, but not sixty times a second.
                uint now = (uint)Environment.TickCount;
                if (_lastStepErrorLog == 0 || now - _lastStepErrorLog > 10000)
                {
                    _lastStepErrorLog = now == 0 ? 1u : now;
                    m_log.ErrorFormat(
                        "[Halcyon.Physics] {0}. Contacts are being lost. Raise max_bodies ({1}), max_body_pairs ({2}) or max_contact_constraints ({3}) in [{4}].",
                        e.Message, _limits.MaxBodies, _limits.MaxBodyPairs, _limits.MaxContactConstraints, CONFIG_SECTION);
                }
            }

            int asserts = JoltWorld.AssertFailures;
            if (asserts != _assertFailuresSeen)
            {
                _assertFailuresSeen = asserts;

                if (Settings.Instance.ThrowOnSdkError)
                {
                    // Under PhysX the error callback threw. Jolt's handler runs inside native
                    // code, where a throw would end the process, so the failure is raised here
                    // on the simulation thread instead.
                    throw new JoltSdkException("Jolt reported an assertion failure (see the log) and throw_on_sdk_error is set");
                }
            }
        }

        private void UpdateFpsCalc()
        {
            uint msSinceLastCalc = (uint)Environment.TickCount - _lastFpsCalc;
            _currFps = _framesSinceLastFpsCalc / (msSinceLastCalc * 0.001f);

            _framesSinceLastFpsCalc = 0;
            _lastFpsCalc = (uint)Environment.TickCount;
            //Console.WriteLine("FPS: {0}", _currFps);

            //const float LOW_FPS_THRESHOLD = 54.0f;
            const float LOW_FPS_THRESHOLD = 25.0f;
            if (_currFps < LOW_FPS_THRESHOLD)
            {
                m_log.WarnFormat("[Halcyon.Physics] Low physics FPS {0}", _currFps);
            }
        }

        private void CheckForExpiredKinematics()
        {
            _kinematicManager.CheckForExipiredKinematics();
        }

        /// <summary>
        /// Adds an avatar. <paramref name="initialVelocity"/> is the command of its controls; <paramref name="ownVelocity"/> is its own velocity (everything the controls do not give it: a push, a fall, a jump's rise, a carried run, the
        /// speed of a floor it rode) and <paramref name="floorVelocity"/> the share of that which a riding floor gave (ADR 0050 point 9). With both zero the whole velocity is the command.
        /// </summary>
        public JoltCharacter AddAvatar(string avName, LibreMetaverse.Vector3 position, LibreMetaverse.Quaternion rotation, LibreMetaverse.Vector3 size, bool isFlying, LibreMetaverse.Vector3 initialVelocity, float massKg = 0f, float hipHeight = 0f,
            LibreMetaverse.Vector3 ownVelocity = default, LibreMetaverse.Vector3 floorVelocity = default, JoltPrim rideOn = null)
        {
            Commands.CreateCharacterCmd cmd = new Commands.CreateCharacterCmd(size.Z, size.X, position, rotation, isFlying, initialVelocity, massKg, hipHeight, ownVelocity, floorVelocity, rideOn);
            this.QueueCommand(cmd);

            cmd.FinshedEvent.Wait();
            cmd.Dispose();

            return cmd.FinalActor;
        }

        public void RemoveAvatar(JoltCharacter actor)
        {
            this.QueueCommand(new Commands.RemoveCharacterCmd(actor));
        }


        public void RemovePrim(JoltPrim prim)
        {
            this.QueueCommand(new Commands.RemoveObjectCmd(prim));
        }

        /// <summary>
        /// The AddPrimShape calls are pseudo synchronous by default.
        /// </summary>
        /// <param name="primName"></param>
        /// <param name="pbs"></param>
        /// <param name="position"></param>
        /// <param name="size"></param>
        /// <param name="rotation"></param>
        /// <returns></returns>
        public JoltPrim AddPrimShape(string primName, AddPrimShapeFlags flags, BulkShapeData shapeData)
        {
            Commands.CreateObjectCmd createObj = new Commands.CreateObjectCmd(
                null, primName, shapeData.Pbs, shapeData.Position, shapeData.Size, shapeData.Rotation, shapeData.Velocity, 
                shapeData.AngularVelocity, Meshing.MeshingStage.SCULPT_MESH_LOD, flags, (Material)shapeData.Material, 
                shapeData.PhysicsProperties, shapeData.SerializedShapes, shapeData.ObjectReceivedOn);

            this.QueueCommand(createObj);

            createObj.FinshedEvent.Wait(); //wait for meshing and all prerequisites to complete
            createObj.Dispose();

            return createObj.FinalPrim;
        }

        public void BulkAddPrimShapes(ICollection<BulkShapeData> shapeData, AddPrimShapeFlags flags)
        {
            Commands.BulkCreateObjectCmd createObjs = new Commands.BulkCreateObjectCmd(flags, shapeData);
            this.QueueCommand(createObjs);

            createObjs.FinishedEvent.Wait(); //wait for meshing and all prerequisites to complete

            createObjs.Dispose();
        }

        public void AddPhysicsActorTaint(JoltPrim prim, TaintType taint)
        {
            TaintHandler handler;
            if (_taintHandlers.TryGetValue(taint, out handler))
            {
                handler(prim, taint);
            }
        }

        private void HandlePrimMadeStatic(JoltPrim prim, TaintType taint)
        {
            this.QueueCommand(new Commands.SetPhysicalityCmd(prim, false));
        }

        private void HandlePrimMadeDynamic(JoltPrim prim, TaintType taint)
        {
            this.QueueCommand(new Commands.SetPhysicalityCmd(prim, true));
        }

        private void HandlePrimChangedShape(JoltPrim prim, TaintType taint)
        {
            this.QueueCommand(new Commands.ChangedShapeCmd(prim));
        }


        private void ProcessAvatarDynamics(float timeStep, uint ticksSinceLastSimulate, uint frameNum)
        {
            // PhysX's controller manager computed controller-on-controller interactions here
            // first. Jolt controllers meet each other's inner bodies during their own moves.
            foreach (JoltCharacter character in _charActors)
            {
                character.SyncWithPhysics(timeStep, ticksSinceLastSimulate, frameNum);
            }
        }

        private void ProcessDynamicPrimChanges(float timeStep, uint ticksSinceLastSimulate, uint frameNum)
        {
            foreach (JoltPrim actor in _dynPrims)
            {
                actor.SyncWithPhysics(timeStep, ticksSinceLastSimulate, frameNum);
            }
        }

        private void ProcessCollisionRepeats(float timeStep, uint ticksSinceLastSimulate, uint frameNum)
        {
            //repeat collision notifications every 4 frames (7.5 fps nominal)
            if (ticksSinceLastSimulate > 0 && frameNum % 4 == 0)
            {
                foreach (JoltPrim actor in _collisionRepeatPrims)
                {
                    actor.DoCollisionRepeats(timeStep, ticksSinceLastSimulate, frameNum);
                }
            }
        }


        private bool ProcessQueueCommands()
        {
            Halcyon.Framework.LocklessQueue<Commands.ICommand> oldCurrentQueue = Interlocked.Exchange<Halcyon.Framework.LocklessQueue<Commands.ICommand>>(ref _currentCommandQueue, _waitingCommandQueue);

            try
            {
                if (oldCurrentQueue.Count == 0)
                {
                    _waitingCommandQueue = oldCurrentQueue;
                    return false;
                }

                while (oldCurrentQueue.Count > 0)
                {
                    Commands.ICommand cmd;
                    if (oldCurrentQueue.Dequeue(out cmd))
                    {
                        //remember, each command that is executed from the queue may free other
                        //commands that are waiting on that command to complete. therefore, after executing
                        //each command from the current queue, we must check to see if new commands
                        //have been put into the freed queue, and execute those. this ensures proper
                        //ordering of commands relative to each object
                        DelayOrExecuteCommand(cmd);
                        ExecuteFreedCommands();
                    }
                }
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[JoltScene]: ProcessQueueCommands exception:\n   {0}", e);
            }

            _waitingCommandQueue = oldCurrentQueue;


            return true;
        }

        private void ExecuteFreedCommands()
        {
            while (_freedCommands.Count > 0)
            {
                DelayOrExecuteCommand(_freedCommands.Dequeue());
            }
        }

        private void DelayOrExecuteCommand(Commands.ICommand cmd)
        {
            if (!this.CheckDelayedCommand(cmd))
            {
                //Util.DebugOut(cmd.ToString());
                cmd.Execute(this);
            }
        }

        private bool CheckDelayedCommand(Commands.ICommand cmd)
        {
            if (cmd.AffectsMultiplePrims())
            {
                bool delay = false;

                Commands.IMultiPrimCommand mpCommand = (Commands.IMultiPrimCommand)cmd;

                IEnumerable<JoltPrim> targets = mpCommand.GetTargetPrims();
                foreach (JoltPrim target in targets)
                {
                    delay |= CheckAddDelay(cmd, target);
                }

                return delay;
            }
            else
            {
                JoltPrim target = cmd.GetTargetPrim();
                if (target == null)
                {
                    return false;
                }

                return CheckAddDelay(cmd, target);
            }
        }

        private bool CheckAddDelay(Commands.ICommand cmd, JoltPrim target)
        {
            DelayedCommandInfo delayInfo;
            if (_delayedCommands.TryGetValue(target, out delayInfo) && delayInfo.Initiator != cmd)
            {
                //if we're already the last delayed command delayed behind the other command
                //for the given prim, we only need to be added once per command so we can safely
                //just return
                if (delayInfo.Commands.Count > 0 && delayInfo.Commands.Last.Value == cmd)
                {
                    return true;
                }

                //before adding this new command to wait, check to see if it is cullable.
                //if the command is cullable, and has the same targets, we replace it with this command
                //maintaining its position in the queue
                LinkedListNode<Commands.ICommand> cmdNode;
                if (cmd.IsCullable
                    && delayInfo.TopCullables != null && delayInfo.TopCullables.TryGetValue(cmd.GetType(), out cmdNode)
                    && HasSameTargets(cmdNode.Value, cmd))
                {
                    cmdNode.Value = cmd;
                    if (cmd.AffectsMultiplePrims()) ((Commands.IMultiPrimCommand)cmd).AddDelay();

                    return true;
                }
                else
                {
                    cmdNode = delayInfo.Commands.AddLast(cmd);
                    if (cmd.AffectsMultiplePrims()) ((Commands.IMultiPrimCommand)cmd).AddDelay();

                    if (cmd.IsCullable)
                    {
                        if (delayInfo.TopCullables == null)
                        {
                            delayInfo.TopCullables = new Dictionary<Type, LinkedListNode<Commands.ICommand>>();
                        }

                        delayInfo.TopCullables.Add(cmd.GetType(), cmdNode);
                    }

                    return true;
                }
            }

            return false;
        }

        private bool HasSameTargets(Commands.ICommand cmd1, Commands.ICommand cmd2)
        {
            if (cmd1.AffectsMultiplePrims() != cmd2.AffectsMultiplePrims())
            {
                m_log.ErrorFormat("[Halcyon.Physics] Asked to check command targets for different command types!");
                return false;
            }

            if (cmd1.AffectsMultiplePrims())
            {
                IEnumerator<JoltPrim> cmd1prims = ((Commands.IMultiPrimCommand)cmd1).GetTargetPrims().GetEnumerator();
                IEnumerator<JoltPrim> cmd2prims = ((Commands.IMultiPrimCommand)cmd2).GetTargetPrims().GetEnumerator();

                bool cmd1end = false;
                bool cmd2end = false;

                while (true)
                {
                    cmd1end = cmd1prims.MoveNext();
                    cmd2end = cmd2prims.MoveNext();

                    if (cmd1end || cmd2end) break;

                    if (cmd1prims.Current != cmd2prims.Current) return false;
                }

                return cmd1end == cmd2end;
            }
            else
            {
                return cmd1.GetTargetPrim() == cmd2.GetTargetPrim();
            }
        }


        public void SetTerrain(float[] heightMap, int revision)
        {
            // The PhysX engine meshed the terrain on the meshing thread first. A Jolt height
            // field is built from the samples directly, quickly enough for the simulation thread.
            this.QueueCommand(new Commands.SetTerrainCmd(heightMap, revision));
        }

        /// <summary>
        /// Called by the loader before the scene loop is running
        /// </summary>
        /// <param name="heightMap"></param>
        public void SetStartupTerrain(float[] heightMap, int revision)
        {
            m_log.Info("[Halcyon.Physics] Setting startup terrain");
            this.QueueCommand(new Commands.SetTerrainCmd(heightMap, revision));
        }

        /// <summary>
        /// Replaces the terrain. Simulation thread only.
        /// </summary>
        /// <remarks>
        /// The PhysX engine kept cooked terrain meshes on disk by revision to save cooking time
        /// at start-up (TerrainManager); a height field needs no cooking, so there is no cache.
        /// </remarks>
        internal void SetTerrainSync(float[] heightMap, int revision)
        {
            int size = (int)Math.Round(Math.Sqrt(heightMap.Length));
            _world.SetTerrain(heightMap, size);

            // PhysX woke the actors touching a removed actor (the old ground); Jolt does not
            // wake bodies resting on a body that is removed, so prims on the old terrain would
            // sleep in mid-air.
            this.WakeAllDynamics();
        }

        public void SetWaterLevel(float baseheight)
        {
            //NOP
        }

        public void Dispose()
        {
            PhysicsMetrics.Unregister(this);
            _stop = true;
            TimingThread.Join();

            _timingSignal.Set();
            HeartbeatThread.Join();

            _meshingStage.InformCachesToPerformDirectDeletes();

            foreach (JoltPrim actor in _allPrims)
            {
                actor.Dispose();
            }

            foreach (JoltCharacter character in new List<JoltCharacter>(_charActors))
            {
                character.Dispose();
            }

            _meshingStage.Stop();

            _meshingStage.Dispose();
            UnsubscribeContactCallbacks();
            _world.Dispose();
        }

        public Dictionary<uint, float> GetTopColliders()
        {
            return new Dictionary<uint, float>();
        }

        public bool IsThreaded
        {
            get { return false; }
        }

        private long _queuedCommands;

        /// <summary>How many commands have been queued in all (a test reads the difference to see that a group of changes is one command).</summary>
        internal long QueuedCommandCount
        {
            get { return Interlocked.Read(ref _queuedCommands); }
        }

        internal void QueueCommand(Commands.ICommand command)
        {
            Interlocked.Increment(ref _queuedCommands);
            _currentCommandQueue.Enqueue(command);
            _timingSignal.Set();
        }

        internal void AddPrimSync(JoltPrim prim, bool physical, bool kinematicStatic)
        {
            _allPrims.Add(prim);
            if (physical) _dynPrims.Add(prim);
            if (kinematicStatic) _kinematicManager.KinematicChanged(prim);
        }

        internal void PrimMadeDynamic(JoltPrim prim)
        {
            _dynPrims.Add(prim);
            _kinematicManager.KinematicRemoved(prim);
        }

        internal void PrimMadeStaticKinematic(JoltPrim actor)
        {
            _dynPrims.Remove(actor);
            _kinematicManager.KinematicChanged(actor);
        }

        internal void UpdateKinematic(JoltPrim actor)
        {
            _kinematicManager.KinematicChanged(actor);
        }

        internal void RemovePrimSync(JoltPrim prim)
        {
            _dynPrims.Remove(prim);
            _allPrims.Remove(prim);
            _collisionRepeatPrims.Remove(prim);
            _kinematicManager.KinematicRemoved(prim);
            _delayedCommands.Remove(prim);
            _axisLockedPrims.Remove(prim);
            _staleInertiaPrims.Remove(prim);
            prim.Dispose();
        }

        internal void PrimBecameChild(JoltPrim prim)
        {
            _axisLockedPrims.Remove(prim);
            _dynPrims.Remove(prim);
            _allPrims.Remove(prim);
            _kinematicManager.KinematicRemoved(prim);

            // What is waiting for the prim stays: it is the linking that is delaying them, and the
            // link releases them (EndDelayCommands) when it is done, to run on the prim as a child.
        }

        internal void BeginDelayCommands(JoltPrim prim, Commands.ICommand initiator)
        {
            DelayedCommandInfo info = new DelayedCommandInfo { Commands = new LinkedList<Commands.ICommand>(), Initiator = initiator };
            _delayedCommands.Add(prim, info);
        }

        internal void EndDelayCommands(JoltPrim prim)
        {
            DelayedCommandInfo delayedCmds;
            if (_delayedCommands.TryGetValue(prim, out delayedCmds))
            {
                _delayedCommands.Remove(prim);

                foreach (Commands.ICommand cmd in delayedCmds.Commands)
                {
                    if (cmd.RemoveWaitAndCheckReady())
                    {
                        this.EnqueueFreedCommand(cmd);
                    }
                }
            }
        }

        /// <summary>
        /// Enqueues commands to be processed FIRST on the next physics spin
        /// This ensures that commands that were blocked and delayed for a specific
        /// object run first before other commands that may have gotten in just after 
        /// the delay was released
        /// </summary>
        /// <param name="cmd"></param>
        private void EnqueueFreedCommand(Commands.ICommand cmd)
        {
            _freedCommands.Enqueue(cmd);
        }


        internal void AddCharacterSync(JoltCharacter newChar)
        {
            _charActors.Add(newChar);
        }

        internal void RemoveCharacterSync(JoltCharacter physxCharacter)
        {
            _charActors.Remove(physxCharacter);
            _characterTargets.Remove(physxCharacter);
        }

        internal void WakeAllDynamics()
        {
            foreach (JoltPrim prim in _dynPrims)
            {
                prim.WakeUp();
            }
        }


        public IMaterial FindMaterialImpl(LibreMetaverse.Material materialEnum)
        {
            return Material.FindImpl(materialEnum);
        }

        internal void PrimWantsCollisionRepeat(JoltPrim prim)
        {
            _collisionRepeatPrims.Add(prim);
        }

        internal void PrimDisabledCollisionRepeat(JoltPrim prim)
        {
            _collisionRepeatPrims.Remove(prim);
        }

        internal void ChildPrimDeleted(JoltPrim childPrim)
        {
            _collisionRepeatPrims.Remove(childPrim);
        }

        /// <summary>
        /// Records that a root prim's body is in the world, so that a body (from a ray hit or a
        /// contact) can be traced to its prim. The body's user data is the prim's part id.
        /// </summary>
        internal void RegisterBody(JoltPrim prim)
        {
            _bodyOwners[prim.PartId] = prim;
        }

        /// <summary>
        /// Records an avatar's inner body, so that a ray hit or a contact can be traced to it.
        /// </summary>
        internal void RegisterBody(JoltCharacter character)
        {
            _bodyOwners[character.BodyOwnerId] = character;
        }

        internal void UnregisterBody(JoltCharacter character)
        {
            _bodyOwners.Remove(character.BodyOwnerId);
        }

        private static int s_nextBodyOwnerId;

        /// <summary>
        /// A new key for a body's user data, which <see cref="ActorForBody"/> maps back to its
        /// owner: a prim's <see cref="JoltPrim.PartId"/> or an avatar's inner body. Process-wide.
        /// </summary>
        internal static uint NewBodyOwnerId()
        {
            return (uint)Interlocked.Increment(ref s_nextBodyOwnerId);
        }

        /// <summary>
        /// The clock, in milliseconds, of avatar movement: avatars integrate their motion over
        /// the time since their last move, not over the simulation's step, as under PhysX. The
        /// tests replace it to make that time the simulated time.
        /// </summary>
        internal Func<ulong> CharacterClock = Util.GetLongTickCount;

        internal ulong CharacterTicks()
        {
            return CharacterClock();
        }

        /// <summary>
        /// The time of day by which vehicles measure the time between their frames, as under
        /// PhysX (DateTime.Now). The tests replace it with simulated time, as they do
        /// <see cref="CharacterClock"/>.
        /// </summary>
        internal Func<DateTime> WallClock = () => DateTime.Now;

        /// <summary>
        /// Forgets a prim that no longer has a body of its own.
        /// </summary>
        internal void UnregisterBody(JoltPrim prim)
        {
            PhysicsActor owner;
            if (_bodyOwners.TryGetValue(prim.PartId, out owner) && owner == prim)
            {
                _bodyOwners.Remove(prim.PartId);
            }
        }

        /// <summary>
        /// PhysX's SetKinematicTarget: puts a kinematic body (a prim that is not physical, or a selected
        /// physical one) at a pose before the next step. It is placed, not swept there: nothing between the
        /// two poses is touched (ADR physics/0005, Amendment 2026-11-18). Simulation thread only.
        /// </summary>
        internal void SetKinematicTarget(JoltPrim prim, LibreMetaverse.Vector3 position, LibreMetaverse.Quaternion rotation)
        {
            _kinematicTargets[prim] = new KeyValuePair<LibreMetaverse.Vector3, LibreMetaverse.Quaternion>(position, rotation);
        }

        /// <summary>
        /// Puts an avatar's inner body at its controller's position before the next step.
        /// Simulation thread only.
        /// </summary>
        internal void SetKinematicTarget(JoltCharacter character, System.Numerics.Vector3 position)
        {
            _characterTargets[character] = position;
        }

        /// <summary>
        /// A body was just placed (JoltPrim.PutFreeDynamicAt, a kinematic target): the bodies it overlaps are pushed out
        /// by the engine, and the speed they are given doing so is held to <see cref="PlacementSpeedBound"/>
        /// for <see cref="PlacementWatchSteps"/> steps (<see cref="LimitPlacementVelocities"/>), whichever
        /// bodies overlap it in those steps. A body that was already going faster when the placement found it keeps its speed.
        /// A placed 1 m cube of 1000 kg gave a settled pile of boxes up to 1.5 m/s at once; one of a million kilograms gave 4
        /// and more as the pile it fell into gave way. Jolt has no setting for this (its position correction does
        /// not feed velocity, and its Baumgarte factor changes the peaks by less than a quarter), so the velocities
        /// are clamped after the step. Simulation thread only.
        /// </summary>
        internal void WatchPlacement(JoltPrim placed)
        {
            _placementWatches.RemoveAll(w => w.Placed == placed);

            PlacementWatch watch = new PlacementWatch { Placed = placed, StepsLeft = PlacementWatchSteps };
            NoteOverlapped(watch, true);
            if (watch.Limits.Count == 0) return;

            _placementWatches.Add(watch);
        }

        /// <summary>
        /// Adds the bodies the watched prim overlaps now. <paramref name="atPlacement"/>: they have not been
        /// stepped yet, and a body already moving faster than the bound is allowed that speed.
        /// </summary>
        private void NoteOverlapped(PlacementWatch watch, bool atPlacement)
        {
            List<JoltPhysicsSharp.CollideShapeResult> overlapping = new List<JoltPhysicsSharp.CollideShapeResult>();
            watch.Placed.CollectBodiesOverlapped(overlapping);

            foreach (JoltPhysicsSharp.CollideShapeResult hit in overlapping)
            {
                JoltPhysicsSharp.BodyID body = hit.BodyID2;
                if (body == watch.Placed.Body || watch.Limits.ContainsKey(body)) continue;
                if (_world.IsTerrain(body) || _world.Bodies.GetMotionType(body) != JoltPhysicsSharp.MotionType.Dynamic) continue;

                float speed = atPlacement ? _world.Bodies.GetLinearVelocity(body).Length() : 0f;
                float spin = atPlacement ? _world.Bodies.GetAngularVelocity(body).Length() : 0f;

                // No point of the body farther from its centre than half the diagonal of its bounding box
                // may be given more than the bound by its spin.
                float reach = BodyReach(body);
                watch.Limits[body] = new KeyValuePair<float, float>(
                    Math.Max(PlacementSpeedBound, speed),
                    Math.Max(reach > 0f ? PlacementSpeedBound / reach : float.MaxValue, spin));
            }
        }

        private float BodyReach(JoltPhysicsSharp.BodyID body)
        {
            JoltPhysicsSharp.BodyLockInterface locks = _world.System.BodyLockInterface;
            JoltPhysicsSharp.BodyLockRead bodyLock;
            locks.LockRead(body, out bodyLock);
            try
            {
                if (!bodyLock.Succeeded) return 0f;

                JoltPhysicsSharp.BoundingBox bounds = bodyLock.Body.WorldSpaceBounds;
                return (bounds.Max - bounds.Min).Length() * 0.5f;
            }
            finally
            {
                locks.UnlockRead(bodyLock);
            }
        }

        /// <summary>After a step: the bodies a recent placement overlaps are held to the speed they have leave to have.</summary>
        private void LimitPlacementVelocities()
        {
            for (int w = _placementWatches.Count - 1; w >= 0; w--)
            {
                PlacementWatch watch = _placementWatches[w];
                if (watch.Placed.Disposed || --watch.StepsLeft < 0)
                {
                    _placementWatches.RemoveAt(w);
                    continue;
                }

                NoteOverlapped(watch, false);

                foreach (KeyValuePair<JoltPhysicsSharp.BodyID, KeyValuePair<float, float>> limit in watch.Limits)
                {
                    JoltPhysicsSharp.BodyID body = limit.Key;
                    if (!_world.Bodies.IsAdded(body)) continue;

                    System.Numerics.Vector3 linear = _world.Bodies.GetLinearVelocity(body);
                    System.Numerics.Vector3 angular = _world.Bodies.GetAngularVelocity(body);
                    float linearSpeed = linear.Length();
                    float angularSpeed = angular.Length();
                    bool tooFast = linearSpeed > limit.Value.Key;
                    bool tooSpun = angularSpeed > limit.Value.Value;
                    if (!tooFast && !tooSpun) continue;

                    if (tooFast) linear *= limit.Value.Key / linearSpeed;
                    if (tooSpun) angular *= limit.Value.Value / angularSpeed;
                    _world.Bodies.SetLinearAndAngularVelocity(body, linear, angular);
                }
            }
        }

        private void ApplyKinematicTargets()
        {
            if (_characterTargets.Count > 0)
            {
                foreach (KeyValuePair<JoltCharacter, System.Numerics.Vector3> target in _characterTargets)
                {
                    if (target.Key.Disposed) continue;

                    // Placed, not moved: a kinematic body moved to a place in one step is a body going past
                    // at the speed of the whole move, and shoves whatever it meets at that speed, however
                    // heavy (a step onto a crate threw the crate up at 3 m/s). The avatar's shove is
                    // JoltCharacter.KickOrRideOnPrim's; the inner body is where prims hit the avatar.
                    _world.Bodies.SetPosition(target.Key.InnerBody, target.Value, JoltPhysicsSharp.Activation.DontActivate);
                }

                _characterTargets.Clear();
            }

            if (_kinematicTargets.Count == 0) return;

            foreach (KeyValuePair<JoltPrim, KeyValuePair<LibreMetaverse.Vector3, LibreMetaverse.Quaternion>> target in _kinematicTargets)
            {
                JoltPrim prim = target.Key;
                if (prim.Disposed || !prim.IsKinematic) continue;

                // Placed, not moved (ADR physics/0005, Amendment 2026-11-18). MoveKinematic gives the body the
                // velocity of the whole move (a 5 m llSetPos is 330 m/s over one step), and whatever overlapped
                // the body's old place was thrown at that speed (an object lying half inside it left at 500 m/s).
                // A placed body touches nothing between the two points; what overlaps its new place is pushed
                // out by the engine, as for a free physical object.
                //
                // The pose is taken as the prim's own setters take it (JoltPrim.Position, Rotation): a position that
                // is not finite or is out of bounds is not used, the body keeps where it is; a rotation is
                // normalised, and one that is not finite is not used.
                System.Numerics.Vector3 at = PhysUtil.IsSanePosition(target.Value.Key)
                    ? PhysUtil.OmvVectorToJolt(target.Value.Key)
                    : _world.Bodies.GetPosition(prim.Body);
                System.Numerics.Quaternion turned = PhysUtil.TryNormalise(target.Value.Value, out LibreMetaverse.Quaternion normalised)
                    ? PhysUtil.OmvRotationToJolt(normalised)
                    : _world.Bodies.GetRotation(prim.Body);
                _world.Bodies.SetPositionAndRotation(prim.Body, at, turned, JoltPhysicsSharp.Activation.Activate);
                WatchPlacement(prim);
            }

            _kinematicTargets.Clear();
        }

        public void DumpCollisionInfo()
        {
            ContactDebug.OnDataReady += new Debugging.ContactDebugManager.DataCallback(ContactDebug_OnDataReady);
            ContactDebug.BeginCollectingContactData();
        }

        void ContactDebug_OnDataReady(IEnumerable<KeyValuePair<object, int>> data)
        {
            m_log.InfoFormat("[Halcyon.Physics.Debugging] Contact Dump --");

            foreach (var kvp in data)
            {
                JoltPrim prim = kvp.Key as JoltPrim;
                if (prim == null)
                {
                    m_log.DebugFormat("[Halcyon.Physics.Debugging]: (object) {0}", kvp.Value);
                }
                else
                {
                    LibreMetaverse.Vector3 pos = prim.Position;
                    m_log.DebugFormat("[Halcyon.Physics.Debugging]: {0} {1} at {2}/{3}/{4}", prim.SOPName, kvp.Value,
                        (int)(pos.X + 0.5), (int)(pos.Y + 0.5), (int)(pos.Z + 0.5));
                }
            }

            ContactDebug.OnDataReady -= new Debugging.ContactDebugManager.DataCallback(ContactDebug_OnDataReady);
        }

        public void SendPhysicsWindData(LibreMetaverse.Vector2[] sea, LibreMetaverse.Vector2[] gnd, LibreMetaverse.Vector2[] air,
                                                 float[] ranges, float[] maxheights)
        {
            QueueCommand(
                new Commands.GenericSyncCmd( 
                    (JoltScene scene) => 
                    {
                        scene.RegionWaterCurrents   = sea;
                        scene.RegionWindGround      = gnd;
                        scene.RegionWindAloft       = air;
                        scene.RegionTerrainRanges   = ranges;
                        scene.RegionTerrainMaxHeights = maxheights;
                        
                    }
            ));
        }

        public List<ContactResult> RayCastWorld(LibreMetaverse.Vector3 start, LibreMetaverse.Vector3 direction, float distance,
            int hitAmounts)
        {
            List<ContactResult> contactResults = new List<ContactResult>();
            AutoResetEvent ev = new AutoResetEvent(false);
            RayCastWorld(start, direction, distance, hitAmounts, (r) =>
                {
                    contactResults = r;
                    ev.Set();
                });
            ev.WaitOne(1000);
            return contactResults;
        }

        public void RayCastWorld(LibreMetaverse.Vector3 start, LibreMetaverse.Vector3 direction, float distance,
            int hitAmounts, Action<List<ContactResult>> result)
        {
            QueueCommand(
                new Commands.GenericSyncCmd(
                    (JoltScene scene) =>
                    {
                        GetRayCastResults(start, direction, distance, hitAmounts, result, scene);
                    }
            ));
        }

        private void GetRayCastResults(LibreMetaverse.Vector3 start, LibreMetaverse.Vector3 direction,
            float distance, int hitAmounts, Action<List<ContactResult>> result, JoltScene scene)
        {
            direction = LibreMetaverse.Vector3.Normalize(direction);

            // PhysX's RaycastMultiple filled a fixed buffer, doubled up to 1024 hits on
            // overflow; Jolt's collector grows as needed. Hits come back nearest first.
            List<RayHit> hits = new List<RayHit>();
            _world.RayCastAll(PhysUtil.OmvVectorToJolt(start), PhysUtil.OmvVectorToJolt(direction * distance), hits);

            List<ContactResult> contactResults = new List<ContactResult>();
            int count = 0;
            foreach (RayHit hit in hits)
            {
                if (count++ >= hitAmounts)
                    break;

                contactResults.Add(new ContactResult()
                {
                    Distance = hit.Fraction * distance,
                    // PHYSX DIFFERENCE: PhysX reported the index of the triangle hit on meshes
                    // and terrain. Nothing outside the engine reads it; Jolt's sub-shape ids are
                    // not triangle numbers, so it is -1.
                    FaceIndex = -1,
                    CollisionActor = ActorForBody(hit.Body),
                    Position = PhysUtil.JoltVectorToOmv(hit.Point),
                    Normal = PhysUtil.JoltVectorToOmv(hit.Normal),
                });
            }

            result(contactResults);
        }

        /// <summary>
        /// The prim or avatar a body belongs to, or null for the terrain.
        /// </summary>
        internal PhysicsActor ActorForBody(JoltPhysicsSharp.BodyID body)
        {
            if (_world.IsTerrain(body)) return null;

            // PhysX reported the actor's user data: the root prim of a linkset.
            PhysicsActor owner;
            _bodyOwners.TryGetValue(_world.Bodies.GetUserData(body), out owner);
            return owner;
        }
    }
}
