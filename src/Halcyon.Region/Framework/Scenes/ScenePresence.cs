/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Threading;
using System.Collections.Generic;
using System.Reflection;
using LibreMetaverse;
using log4net;
using Halcyon.Framework;
using Halcyon.Framework.Client;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Geom;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Physics.Manager;
using Halcyon.Region.Framework.Scenes.Serialization;
using System.Threading.Tasks;
using System.Linq;
using Halcyon.Physics;

namespace Halcyon.Region.Framework.Scenes
{
    enum ScriptControlled : uint
    {
        CONTROL_ZERO = 0,
        CONTROL_FWD = 1,                    // 0x00000001
        CONTROL_BACK = 2,                   // 0x00000002
        CONTROL_LEFT = 4,                   // 0x00000004
        CONTROL_RIGHT = 8,                  // 0x00000008
        CONTROL_UP = 16,                    // 0x00000010
        CONTROL_DOWN = 32,                  // 0x00000020
        CONTROL_ROT_LEFT = 256,             // 0x00000100
        CONTROL_ROT_RIGHT = 512,            // 0x00000200
        CONTROL_MOUSELOOK = 262144,         // 0x00040000
        CONTROL_NUDGE_AT_POS = 524288,      // 0x00080000
        CONTROL_NUDGE_AT_NEG = 1048576,     // 0x00100000
        CONTROL_NUDGE_LEFT_POS = 2097152,   // 0x00200000
        CONTROL_NUDGE_LEFT_NEG = 4194304,   // 0x00400000
        CONTROL_NUDGE_UP_POS = 8388608,     // 0x00800000
        CONTROL_NUDGE_UP_NEG = 16777216,    // 0x01000000
        CONTROL_TURN_LEFT = 33554432,       // 0x02000000
        CONTROL_TURN_RIGHT = 67108864,      // 0x04000000
        CONTROL_AWAY = 134217728,           // 0x08000000
        CONTROL_LBUTTON = 268435456,        // 0x10000000
        CONTROL_LBUTTON_UP = 536870912,     // 0x20000000
        CONTROL_ML_LBUTTON = 1073741824     // 0x40000000
    }

    struct ScriptControllers
    {
        public UUID itemID;
        public uint objID;
        public ScriptControlled ignoreControls;
        public ScriptControlled eventControls;
    }

    [Flags]
    public enum AgentInRegionFlags : byte
    {
        None = 0,
        CompleteMovementReceived = 1,
        FetchedProfile = 2,
        InitialDataReady = 4,
        ParcelInfoSent = 8,
        CanExitRegion = CompleteMovementReceived,   // don't care much about this region if leaving
        // FullyInRegion doesn't need parcel info to start sending updates, especially with 250ms delay
        FullyInRegion = CompleteMovementReceived|FetchedProfile|InitialDataReady
    }

    public partial class ScenePresence : EntityBase
    {
        const float DEFAULT_AV_HEIGHT = 1.56f;
        const float FLY_LAUNCH_FORCE = 2.0f;
        const float NUDGE_DURATION_AT = 100;            // Fwd/back nudge interval (keep it small for accurate positioning)
        const float NUDGE_DURATION_LR = 350;            // Strafe left/right nudge interval.
        const float MOVE_TO_TARGET_TOLERANCE = 0.50f;
        const uint CONTROLS_REPEAT_DELAY = 100;         // control repeat delay in milliseconds.

        // a rough estimate based on a human falling in air
        // http://en.wikipedia.org/wiki/Terminal_velocity
        private const float TERMINAL_VELOCITY = -54.0f;


        public static readonly Vector3 VIEWER_DEFAULT_OFFSET = new Vector3(0.34f, 0.0f, 0.55f);

        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public static byte[] DefaultTexture;

//        internal static RegionSettings s_RegionSettings;

        public UUID currentParcelUUID = UUID.Zero;
        private AnimationSet m_animations = new AnimationSet();
        private readonly AnimationOverrides m_animationOverrides = new AnimationOverrides();
        private readonly object m_animationApplyLock = new object();
        private Dictionary<UUID, ScriptControllers> m_scriptedcontrols = new Dictionary<UUID, ScriptControllers>();
        private ScriptControlled IgnoredControls = ScriptControlled.CONTROL_ZERO;
        private ScriptControlled LastCommands = ScriptControlled.CONTROL_ZERO;
        private bool MouseDown = false;
        public Vector3 lastKnownAllowedPosition;
        public bool sentMessageAboutRestrictedParcelFlyingDown;

        private bool m_updateflag;
        private uint m_movementflag;
        private readonly List<Vector3> m_forcesList = new List<Vector3>();
        private uint m_requestedSitTargetID = 0;
        private UUID m_requestedSitTargetUUID = UUID.Zero;
        private SceneObjectPart m_sitTargetPart = null;
        private Vector3 m_requestedSitTargetOffset;

        private bool m_startAnimationSet;

        //private Vector3 m_requestedSitOffset = new Vector3();

        private Vector3 m_LastFinitePos;

        // Experimentally determined "fudge factor" to make sit-target positions the same as in SecondLife.
        private Vector3 m_sitTargetCorrectionPrimSpaceOffset;
        private Vector3 m_sitTargetCorrectionAgentSpaceOffset;
        private enum SitTargetCorrectionMode
        {
            None,
            SecondLife,
            Legacy,
        }
        private readonly SitTargetCorrectionMode m_sitTargetCorrectionMode;

        private float m_godlevel;

        private bool m_invulnerable = true;

        private Vector3 m_LastChildAgentUpdatePosition;
//        private Vector3 m_lastChildAgentUpdateCamPosition;
        private Vector3 m_LastRegionPosition = new Vector3(128, 128, 128);

        private int m_perfMonMS;
        private int m_lastCullCheckMS;

        private bool m_setAlwaysRun;

        private string m_movementAnimation = "DEFAULT";
        private string m_previousMovement = String.Empty;        // this doubles as our thread reentrancy lock (critical region) on anim updates
        private long m_animPersistUntil = 0;

        /// <summary>The clock the timed movement animations read, in ticks of 100 ns (the wall clock). A test sets it to a clock it keeps, so that a fall of a given length is timed by the physics steps it ran and not by how fast the test ran them (brief 114).</summary>
        internal Func<long> AnimationClock { get; set; } = () => DateTime.Now.Ticks;
        private bool m_allowFalling = false;
        private bool m_useFlySlow = false;
        private bool m_usePreJump = false;
        private bool m_forceFly = false;
        private bool m_flyDisabled = false;

        private float m_speedModifier = 1.0f;

        private Quaternion m_bodyRot= Quaternion.Identity;

        public override Quaternion Rotation
        {
            get {
                lock (m_posInfo)
                {
                    // A standing avatar is upright: the yaw of the body rotation received, plus the look pitch while it is in mouselook (the pitch and roll of the viewer's frame are kept in m_bodyRot for the
                    // mouselook flight rule; Second Life's check 112). A seated one has the seat's rotation, as received.
                    return (m_posInfo.Parent == null) ? ReportedRotationOf(m_bodyRot) : m_bodyRot;
                }
            }
            set
            {
                lock (m_posInfo)
                {
                    m_bodyRot = value;
                    var pa = PhysicsActor;
                    if (pa != null)
                        pa.Rotation = ReportedRotationOf(value);
                }

                // The send looks at the avatar's privacy zone (ADR 0049 point 1), which reads the land (its list's lock) and may sweep the other avatars (their position locks): never under this one, as the prim
                // recount holds the land list and reads a bot's position.
                if (m_scene != null)
                    SendTerseUpdateToAllClients();
            }
        }

        public bool IsRestrictedToRegion;

        public string JID = String.Empty;

        // Agent moves with a PID controller causing a force to be exerted.
        private float m_health = 100f;

        // Default AV Height
        private float m_avHeight = DEFAULT_AV_HEIGHT;

        protected RegionInfo m_regionInfo;

        // Position of agent's camera in world (region cordinates)
        protected Vector3 m_CameraCenter = Vector3.Zero;
        protected Vector3 m_lastCameraCenter = Vector3.Zero;

        // Use these three vectors to figure out what the agent is looking at
        // Convert it to a Matrix and/or Quaternion
        protected Vector3 m_CameraAtAxis = Vector3.Zero;
        protected Vector3 m_CameraLeftAxis = Vector3.Zero;
        protected Vector3 m_CameraUpAxis = Vector3.Zero;
        private uint m_AgentControlFlags;
        private Quaternion m_headrotation = Quaternion.Identity;
        private AgentState m_state;

        //Reuse the Vector3 instead of creating a new one on the UpdateMovement method
        private Vector3 movementvector = Vector3.Zero;

        // Click-to-walk (the viewer's "Go here": the autopilot generic message). The state is shared by the packet threads (a new walk, a movement key) and the frame thread (the tick), under m_autoWalkLock.
        private readonly object m_autoWalkLock = new object();
        private AutoWalk m_autoWalk;
        private Vector3 m_autoWalkDirection = Vector3.Zero;
        // At most this many requests in this long: a viewer sends one a click, so more is a flood.
        private const int AutoWalkRequestsPerWindow = 5;
        private static readonly TimeSpan AutoWalkRequestWindow = TimeSpan.FromSeconds(10);
        private readonly Halcyon.Region.CoreModules.Avatar.DisplayNames.AgentRateLimiter m_autoWalkRequests = new Halcyon.Region.CoreModules.Avatar.DisplayNames.AgentRateLimiter(TimeProvider.System, AutoWalkRequestWindow);

        private string m_nextSitAnimation = String.Empty;

        //PauPaw:Proper PID Controler for autopilot************
        private bool m_moveToPositionInProgress;
        private Vector3 m_moveToPositionTarget = Vector3.Zero;
        //private int m_moveToPositionStateStatus = 0;
        //*****************************************************

        // Agent's Draw distance.
        protected float m_DrawDistance = 32.0f; // start with a minimum default draw distance (could be anything > 0)

        protected AvatarAppearance m_appearance;

        // Because appearance setting is in a module, we actually need
        // to give it access to our appearance directly, otherwise we
        // get a synchronization issue.
        public AvatarAppearance Appearance
        {
            get { return m_appearance; }
            set
            {
                m_appearance = value;
                ApplyBodyToPhysics();
            }
        }

        /// <summary>
        /// The avatar's mass in kilograms, from its sliders (ADR physics/0007 item 7): the one number the physics character, <c>llGetObjectMass</c> and an attachment's <c>llGetMass</c>
        /// all answer. An avatar that has had no appearance message yet has the default appearance's.
        /// </summary>
        public float AvatarMass
        {
            get
            {
                AvatarAppearance appearance = m_appearance;
                return appearance != null ? appearance.Mass : AvatarBody.DefaultMass;
            }
        }

        /// <summary>Gives the physics character the body the appearance's sliders make: its mass. Called when the appearance changes, so a shape changed in a session weighs at once.</summary>
        private void ApplyBodyToPhysics()
        {
            JoltCharacter pa = PhysicsActor;
            if (pa != null && !IsChildAgent)
            {
                pa.Mass = AvatarMass;
                pa.HipHeight = AvatarHipHeight;
            }
        }

        /// <summary>The hip joint's height above the sole in metres, from the sliders (ADR physics/0007 item 8): what the walk, the jump and the step-up scale with.</summary>
        public float AvatarHipHeight
        {
            get
            {
                AvatarAppearance appearance = m_appearance;
                return appearance != null ? appearance.HipHeight : AvatarBody.HipHeight(null);
            }
        }

        public AgentPreferencesData m_agentPrefs;

        public AgentPreferencesData AgentPrefs
        {
            get { return m_agentPrefs; }
            set
            {
                bool updatedHover = (m_agentPrefs == null) ? true : (m_agentPrefs.HoverHeight != (float)value.HoverHeight);
                m_agentPrefs = value;
                if (updatedHover)
                {
                    // keep other viewers in sync
                    SendAppearanceToAllOtherAgents();
                }
            }
        }

        protected List<SceneObjectGroup> m_attachments = new List<SceneObjectGroup>();

        protected List<UUID> m_groupsRegisteredForCollisionEvents = new List<UUID>();

        protected enum Cardinals
        {
            N=1,NE,E,SE,S,SW,W,NW
        }
        /// <summary>
        /// Position at which a significant movement was made
        /// </summary>
        private Vector3 posLastSignificantMove;
        private Vector3 posLastCullCheck;

        // For teleports and crossings callbacks
        object m_callbackLock = new object();
        string m_callbackURI;
        ulong m_rootRegionHandle;
        /// <summary>The record this region resolved for the region the avatar came from, when the avatar arrived: what the release call is sent to (review of brief 64b, item 4).</summary>
        volatile SimpleRegionInfo m_departingRegion;
        internal SimpleRegionInfo DepartingRegion { get { return m_departingRegion; } }

        /// <summary>The least time between two re-reads of the avatar's group membership caused by child agent updates that name an active group the avatar is not in (review of brief 64b, item 7).</summary>
        internal TimeSpan GroupRefreshInterval { get; set; } = TimeSpan.FromSeconds(10);
        private long m_lastGroupRefresh = long.MinValue;
        ulong m_callbackTime;

        private IScriptModule[] m_scriptEngines;

        /// <summary>
        /// TickCount when we started a nudge, or zero if no nudge is running
        /// </summary>
        uint _nudgeStart;
        float _nudgeDuration;

        private ISceneView m_sceneView;

        public ISceneView SceneView
        {
            get { return m_sceneView; }
        }

        private Vector3 m_velocity;

        private bool m_sittingGround;

        /// <summary>Sits on or stands up from the ground, and tells the physics character: a ground-sitter is held (ADR physics/0008 item 6).</summary>
        private void SetSittingGround(bool value)
        {
            m_sittingGround = value;
            JoltCharacter physActor = PhysicsActor;
            if (physActor != null) physActor.GroundSitHeld = value;
        }

        private AgentUpdateArgs m_lastAgentUpdate;

        private bool m_closed = false;

        private Vector3 m_restoredConstantForce;

        private bool m_restoredConstantForceIsLocal;

        /// <summary>
        /// The own velocity a crossing carried and its floor's share of it (ADR 0050 point 9, handoff brief 63d-c stage C1), set by the update that brings the avatar and taken by the
        /// character made for it (<see cref="AddToPhysicalScene"/>), as the constant force is.
        /// </summary>
        private Vector3 m_restoredOwnVelocity;
        private Vector3 m_restoredFloorVelocity;

        #region Properties

        public bool Closed
        {
            get { return m_closed; }
        }

        /// <summary>
        /// Physical scene representation of this Avatar.
        /// </summary>
        public JoltCharacter PhysicsActor { get; set; }

        public uint MovementFlag
        {
            set { m_movementflag = value; }
            get { return m_movementflag; }
        }

        public bool Updated
        {
            set { m_updateflag = value; }
            get { return m_updateflag; }
        }

        public bool Invulnerable
        {
            set { m_invulnerable = value; }
            get { return m_invulnerable; }
        }

        public float GodLevel
        {
            get { return m_godlevel; }
        }

        private readonly ulong m_regionHandle;

        public ulong RegionHandle
        {
            get { return m_regionHandle; }
        }

        public Vector3 CameraPosition
        {
            get { return m_CameraCenter; }
        }

        public Quaternion CameraRotation
        {
            get { return Util.Axes2Rot(m_CameraAtAxis, m_CameraLeftAxis, m_CameraUpAxis); }
        }

        /// <summary>The three axes of the viewer's camera as the last agent update sent them (zero before the first one).</summary>
        public Vector3 CameraAtAxis { get { return m_CameraAtAxis; } }
        public Vector3 CameraLeftAxis { get { return m_CameraLeftAxis; } }
        public Vector3 CameraUpAxis { get { return m_CameraUpAxis; } }

        // The viewer's vertical field of view in radians and the aspect ratio of its window (width over height), as its AgentFOV and AgentHeightWidth messages said, after the bounds of
        // ViewerCameraSettings. Zero until the viewer has sent one. Runtime only: never stored, never in a crossing (the viewer sends both again on entering a region).
        private float m_cameraFieldOfView;
        private float m_cameraAspect;

        /// <summary>Keeps where the viewer's camera is and the three vectors that say what it looks at (the agent update's camera block).</summary>
        public void SetCameraFrame(Vector3 center, Vector3 at, Vector3 left, Vector3 up)
        {
            m_CameraCenter = center;
            m_CameraAtAxis = at;
            m_CameraLeftAxis = left;
            m_CameraUpAxis = up;
        }

        /// <summary>The viewer's vertical field of view in radians (llGetCameraFOV), 0 until the viewer has sent it.</summary>
        public float CameraFieldOfView { get { return m_cameraFieldOfView; } }

        /// <summary>The aspect ratio of the viewer's window, width over height (llGetCameraAspect), 0 until the viewer has sent it.</summary>
        public float CameraAspect { get { return m_cameraAspect; } }

        /// <summary>Keeps the field of view an AgentFOV message carried: a value that is not a finite number is dropped (the old one stays), any other is held to the bounds of <see cref="ViewerCameraSettings"/>.</summary>
        public void SetCameraFieldOfView(float verticalAngle)
        {
            float fov;
            if (ViewerCameraSettings.TryReadFieldOfView(verticalAngle, out fov))
                m_cameraFieldOfView = fov;
        }

        /// <summary>Keeps the window size an AgentHeightWidth message carried as an aspect ratio: a zero side is dropped (the old value stays), any other ratio is held to the bounds of <see cref="ViewerCameraSettings"/>.</summary>
        public void SetCameraWindowSize(ushort height, ushort width)
        {
            float aspect;
            if (ViewerCameraSettings.TryReadAspect(width, height, out aspect))
                m_cameraAspect = aspect;
        }

        private void HandleAgentFieldOfView(IClientAPI client, float verticalAngle)
        {
            SetCameraFieldOfView(verticalAngle);
        }

        private void HandleAgentHeightWidth(IClientAPI client, ushort height, ushort width)
        {
            SetCameraWindowSize(height, width);
        }

        public Vector3 Lookat
        {
            get
            {
                Vector3 a = new Vector3(m_CameraAtAxis.X, m_CameraAtAxis.Y, 0);

                if (a == Vector3.Zero)
                    return a;

                return Util.GetNormalizedVector(a);
            }
        }

        public string Firstname
        {
            get;
            set;
        }

        public string Lastname
        {
            get;
            set;
        }

        private string m_grouptitle;

        public string Grouptitle
        {
            get { return m_grouptitle; }
            set { m_grouptitle = value; }
        }

        public float DrawDistance
        {
            get { return m_DrawDistance; }
        }

        protected bool m_allowMovement = true;

        public bool AllowMovement
        {
            get { return m_allowMovement; }
            set { m_allowMovement = value; }
        }

        public bool SetAlwaysRun
        {
            get
            {
                var pa = PhysicsActor;
                if (pa != null)
                {
                    return pa.SetAlwaysRun;
                }
                else
                {
                    return m_setAlwaysRun;
                }
            }
            set
            {
                var pa = PhysicsActor;
                m_setAlwaysRun = value;
                if (pa != null)
                {
                    pa.SetAlwaysRun = value;
                }
            }
        }

        public AgentState State
        {
            get { return m_state; }
            set { m_state = value; }
        }

        public uint AgentControlFlags
        {
            get { return m_AgentControlFlags; }
            set { m_AgentControlFlags = value; }
        }

        /// <summary>
        /// This works out to be the ClientView object associated with this avatar, or it's client connection manager
        /// </summary>
        private IClientAPI m_controllingClient;

        /// <summary>
        /// This object manages the connection from this avatar to the server
        /// </summary>
        private Connection.AvatarConnection m_connection;
        public Connection.AvatarConnection Connection
        {
            get { return m_connection; }
        }


        private bool m_newPhysActorNeedsUpdate;

        private bool m_shouldJump = false;

        public bool ShouldJump { get { return m_shouldJump; } set { m_shouldJump = value; } }

        public SceneObjectPart SitTargetPart
        {
            get { return m_sitTargetPart;  }
        }

        // LinkNum 0 means avatar not seated
        private int m_linkNum = 0;
        public int LinkNum
        {
            get { return m_linkNum; }
            set { m_linkNum = value; }
        }

        private bool m_avatarMovesWithPart = true; // i.e. legacy mode, NOT avatar-as-a-prim (SL) mode
        public bool AvatarMovesWithPart
        {
            get { return m_avatarMovesWithPart;  }
            set { m_avatarMovesWithPart = value;  }
        }

        /// <value>
        /// The client controlling this presence
        /// </value>
        public IClientAPI ControllingClient
        {
            get { return m_controllingClient; }
        }

        public IClientCore ClientView
        {
            get { return (IClientCore) m_controllingClient; }
        }

        public void ForceAgentPositionInRegion()
        {
            ForceAgentPositionInRegion(RiderMayBeAt(AbsolutePositionOfThePosInfo()));
        }

        /// <summary>The position as the presence has stored it, read once under the lock: what a rider is asked about before the lock is held for a correction.</summary>
        private Vector3 AbsolutePositionOfThePosInfo()
        {
            lock (m_posInfo)
                return m_posInfo.Position;
        }

        /// <summary>
        /// Whether the avatar is a rider that may be at this position outside the region (ADR 0050 points 5 and 10): the question is asked outside the lock that the correction runs under (the neighbour's copy and the
        /// avatar's facts are read for it, which may reach a service), and only for a position that is outside.
        /// </summary>
        private bool RiderMayBeAt(Vector3 position)
        {
            return m_ride != null && !Util.IsValidRegionXY(position) && MayStayOutside(position);
        }

        private void ForceAgentPositionInRegion(bool riderMayStayOutside)
        {
            const float BORDER_DISTANCE = 2.0f;
            Vector3 previous;
            Vector3 pos;

            lock (m_posInfo)
            {
                if (IsChildAgent)
                    return;
                if (m_posInfo.Parent != null)
                    return; // this function doesn't support all the combinations of seated prims

                pos = m_posInfo.Position;
                previous = pos;

                // A rider that the neighbour's copy lets be where its ride took it, up to the reach, is not brought back (the reach is checked here too: the position may have moved since it was asked about)
                if (riderMayStayOutside && WithinReach(pos))
                    return;

                // Bring it nearby on a correction, but not 
                if (pos.X < Constants.OUTSIDE_REGION_NEGATIVE_EDGE)
                    pos = pos.WithX(BORDER_DISTANCE);
                if (pos.Y < Constants.OUTSIDE_REGION_NEGATIVE_EDGE)
                    pos = pos.WithY(BORDER_DISTANCE);
                if (pos.X >= Constants.OUTSIDE_REGION)
                    pos = pos.WithX((float)Constants.RegionSize - BORDER_DISTANCE);
                if (pos.Y >= Constants.OUTSIDE_REGION)
                    pos = pos.WithY((float)Constants.RegionSize - BORDER_DISTANCE);
                m_posInfo.Position = pos;
            }
            if (pos != previous)
                m_log.Error("[SCENE PRESENCE]: ForceAgentPositionInRegion - Unexpected position " + previous.ToString());
        }

        // This function updates AbsolutePosition (m_pos) even during transit
        // Call this version if you already have m_posInfo locked!
        // You must either supply the parcel at agentPos, supply a non-null parent, or call the other variant without a parcel and WITHOUT m_posInfo locked.
        public void SetAgentPositionInfo(ILandObject parcel, bool forced, Vector3 agentPos, SceneObjectPart parent, Vector3 parentPos, Vector3 velocity)
        {
            Vector3 pos;
            Vector3 oldVelocity;

            // A rider's position outside the region is asked of the neighbour's copy at the real position (ADR 0050 point 10), before the lock is taken.
            bool riderMayStayOutside = parent == null && RiderMayBeAt(agentPos);

            lock (m_posInfo)
            {
                if ((!forced) && (IsInTransit) && (parent != m_posInfo.Parent))
                    return;

                if (parent == null)
                {
                    // not seated
                    if (parcel != null)
                    {
                        ParcelPropertiesStatus reason;
                        float minZ;
                        // Returns false and minZ==non-zero if avatar is not allowed at this height, otherwise min height.
                        if (Scene.TestBelowHeightLimit(this.UUID, agentPos, parcel, out minZ, out reason))
                        {
                            // not a valid position for this avatar
                            if (!forced)
                                return; // illegal position
                        }
                        else
                            lastKnownAllowedPosition = agentPos;
                    }
                }

                m_posInfo.Set(agentPos, parent, parentPos);
                oldVelocity = m_velocity;
                m_velocity = velocity;
                ForceAgentPositionInRegion(riderMayStayOutside);
                pos = m_posInfo.Position;
            }

            var pa = PhysicsActor;
            if (pa != null)
            {
                if (velocity != oldVelocity)
                    pa.Velocity = velocity;
                pa.Position = pos;
            }
        }

        // You must only call this variant if m_posInfo is NOT already locked!
        // If it is locked you must call the other variant with a parcel above.
        public void SetAgentPositionInfo(bool forced, Vector3 agentPos, SceneObjectPart parent, Vector3 parentPos, Vector3 velocity)
        {
            ILandObject parcel = Scene.LandChannel.GetLandObject(agentPos.X, agentPos.Y);   // outside the lock

            SetAgentPositionInfo(parcel, forced, agentPos, parent, parentPos, velocity);
        }
        // You must only call this variant if m_posInfo is NOT already locked!
        // If it is locked you must call the other variant with a parcel above.
        public void SetAgentPositionInfo(bool forced, Vector3 agentPos, SceneObjectPart parent, Vector3 parentPos)
        {
            SetAgentPositionInfo(forced, agentPos, parent, parentPos, m_velocity);
        }

        private Vector3 _prevPosition = new Vector3(-1.0f, -1.0f, 999999.0f);   // any invalid position
        private Vector3 _GetPosition(bool checkParcelChange, bool updateFromPhysics)
        {
            bool inTransit;
            EntityBase.PositionInfo posinfo;
            SceneObjectPart parent = null;
            JoltCharacter physActor = null;
            Vector3 pos;
            Vector3 ppos;
            // Grab copies of self-referentially consistent data inside the lock.
            lock (m_posInfo)
            {
                inTransit = IsInTransit; //IsInTransit takes a lock really far down so do this here for good measure
                posinfo = GetPosInfo();
                pos = posinfo.Position;
                parent = posinfo.Parent;
                physActor = PhysicsActor;
                if (updateFromPhysics && (physActor != null))
                    ppos = physActor.Position;   // this seems to be safe to call inside the posInfo lock
                else
                    ppos = pos;
            }

            if ((physActor != null) && !inTransit)
            {
                bool posForced = false;
                if (IsBot && !Util.IsValidRegionXY(ppos))
                {
                    Util.ForceValidRegionXY(ref ppos);
                    physActor.Velocity = Vector3.Zero;
                    posForced = true;
                }

                bool mayHaveChangedParcels = (ppos.X != _prevPosition.X) || (ppos.Y != _prevPosition.Y) || (ppos.Z < _prevPosition.Z);
                if (checkParcelChange && mayHaveChangedParcels)    // needs re-check
                {
                    ILandObject parcel = Scene.LandChannel.GetLandObject(ppos.X, ppos.Y);
                    if (parcel == null && m_ride != null && parent == null && !Util.IsValidRegionXY(ppos))
                        MayStayOutside(ppos);   // a rider outside: no parcel of this region is there, and the neighbour's copy is asked at the real position (a ban over its parcel ends the ride-along: RideAlongEnded)
                    if (parcel != null)
                    {
                        ParcelPropertiesStatus reason;
                        float minZ;
                        // Returns false and minZ==non-zero if avatar is not allowed at this height, otherwise min height.
                        if (Scene.TestBelowHeightLimit(this.UUID, ppos, parcel, out minZ, out reason))
                        {
                            bool enforce = false;
                            if (parent == null)   // not seated
                                enforce = true;
                            else
                            if (parent != null)   // seated
                            {
                                if (parent.PhysActor != null)
                                    if (parent.PhysActor.IsPhysical)
                                        enforce = true;
                            }

                            if (enforce)
                            {
                                Vector3 newpos = this.lastKnownAllowedPosition;   // force back into valid location
                                // If not retreating from the parcel, bounce them on top of it.
                                ILandObject parcel2 = Scene.LandChannel.GetLandObject(newpos.X, newpos.Y);
                                if ((parcel2 != null) && (parcel2.landData.LocalID == parcel.landData.LocalID))
                                {
                                    // New parcel is the same parcel, still illegal
                                    newpos = newpos.WithZ(minZ + Constants.AVATAR_BOUNCE);
                                    Vector3 vel = physActor.Velocity;
                                    vel = vel.WithZ(0.0f);
                                    physActor.Velocity = vel;
                                }
                                ppos = newpos;
                                posForced = true;
                            }
                        }
                        else
                            this.lastKnownAllowedPosition = ppos;
                    }
                }
                _prevPosition = ppos;

                if (updateFromPhysics)
                {
                    lock (m_posInfo)
                    {
                        m_posInfo.SetPosition(ppos.X, ppos.Y, ppos.Z);
                        pos = m_posInfo.Position;
                        var pa = PhysicsActor;
                        if (posForced && pa != null) // in case it changed
                        {
                            pa.Position = pos;
                            pa.ClearCarriedVelocity();     // put back by fiat: the momentum does not go with it
                        }
                    }
                }
            }

            lock (m_posInfo)
            {
                SceneObjectPart part = parent;
                if (part != null)
                {
                    SceneObjectPart rootPart = part.ParentGroup.RootPart;

                    pos *= part.RotationOffset;
                    if (part != rootPart)
                    {
                        pos += part.OffsetPosition;   // already included in pos?
                        pos *= rootPart.RotationOffset;
                    }
                    pos += rootPart.GetWorldPosition();
                }

                // Sanity "bear trap" test for debugging
                if (!m_isChildAgent)
                {
                    float lower = -100.0f;
                    float upper = 356.0f;
                    if ((pos.X < lower) || (pos.Y < lower) || (pos.Y > upper) || (pos.X > upper))
                        m_log.Error("[SCENE PRESENCE]: AbsolutePosition - Unexpected position " + pos.ToString());
                }
            }
            return pos;
        }

        /// <summary>
        /// Absolute position of this avatar in 'region cordinates'
        /// </summary>
        public override Vector3 AbsolutePosition
        {
            get
            {
                return _GetPosition(false, false);  // quick position
            }
            set
            {
                // Clears parent position
                SetAgentPositionInfo(false, value, m_posInfo.Parent, Vector3.Zero, m_velocity);
            }
        }

        /// <summary>
        /// This function returns the absolute position if it is safe to do so.
        /// It is unsafe when the agent is in transit or being deleted.
        /// Otherwise it returns a zero vector.
        /// </summary>
        /// <param name="avpos">the returned position</param>
        /// <returns>Boolean indicating if it was possible to obtain the position.</returns>
        public bool HasSafePosition(out Vector3 avpos)
        {
            bool isSafe = false;
            lock (m_posInfo)
            {
                Vector3 pos = _GetPosition(false, false);
                isSafe = (!IsDeleted) && (!IsInTransit);
                if (isSafe)
                    avpos = AbsolutePosition;
                else
                    avpos = Vector3.Zero;
            }
            return isSafe;
        }

        public void SetAvatarAsAPrimMode()
        {
            lock (m_posInfo)
            {
                SceneObjectPart oldPart = m_posInfo.m_parent;
                SceneObjectPart rootPart = oldPart.ParentGroup.RootPart;
                if (rootPart != oldPart)
                {
                    // Reparent to root prim if not already
                    m_bodyRot = m_bodyRot / m_posInfo.m_parent.RotationOffset;
                    m_posInfo.Position += oldPart.OffsetPosition;
                    m_posInfo.m_parentPos = rootPart.GroupPosition;
                    m_posInfo.m_parent = rootPart;
                    oldPart.ReparentSeatedAvatar(this, rootPart);
                    rootPart.ReparentSeatedAvatar(this, rootPart);
                }

                // now in Avatar-As-A-Prim mode, only moves with root prim, not child prims
                m_avatarMovesWithPart = false;
            }
        }

        public void UpdateSeatedPosition(Vector3 newpos)
        {
            lock (m_posInfo)
            {
                m_posInfo.Position = newpos;
            }
            SendTerseUpdateToAllClients();
        }

        /// <summary>
        /// If this is true, agent doesn't have a representation in this scene.
        ///    this is an agent 'looking into' this scene from a nearby scene(region)
        ///
        /// if False, this agent has a representation in this scene
        /// </summary>
        private bool m_isChildAgent = true;
        public bool IsChildAgent
        {
            get
            {
                lock (m_posInfo)    // not really needed in this function but used as a critical section barrier to avoid parallelism
                {
                    return m_isChildAgent;
                }
            }
            set
            {
                lock (m_posInfo)    // not really needed in this function but used as a critical section barrier to avoid parallelism
                {
                    m_isChildAgent = value;
                }
            }
        }

        public bool IsBot { get; set; }

        /// <summary>
        /// If this user is a bot, then the bot has an owner
        /// </summary>
        public UUID OwnerID { get; set; }

        /// <summary>
        /// Current velocity of the avatar.
        /// </summary>
        public Vector3 Velocity
        {
            get
            {
                var pa = PhysicsActor;
                if (pa != null)
                {
                    m_velocity = pa.Velocity;
                }
                else
                {
                    return m_velocity;
                }

                return m_velocity;
            }
            set
            {
                //m_log.DebugFormat("[SCENE PRESENCE]: In {0} setting velocity of {1} to {2}", m_scene.RegionInfo.RegionName, Name, value);

                if (value.Z < TERMINAL_VELOCITY)    // < because this case both negative
                    value = value.WithZ(TERMINAL_VELOCITY);    // minimum value (-54.2 m/s/s)

                var pa = PhysicsActor;
                if (pa != null)
                {
                    try
                    {
                        pa.Velocity = value;
                    }
                    catch (Exception e)
                    {
                        m_log.Error("[SCENE PRESENCE]: VELOCITY " + e.Message);
                        pa.Velocity = LibreMetaverse.Vector3.Zero;
                        value = Vector3.Zero;
                    }
                }

                m_velocity = value;
            }
        }

        public float Health
        {
            get { return m_health; }
            set { m_health = value; }
        }

        /// <summary>
        /// These are the region handles known by the avatar.
        /// </summary>
        public IEnumerable<ulong> KnownChildRegionHandles
        {
            get 
            {
                return m_remotePresences.GetEstablishedRemotePresenceList().Select(
                    (AvatarRemotePresence p) => 
                    {
                        return p.PresenceInfo.RegionInfo.RegionHandle; 
                    });
            }
        }

        public AnimationSet Animations
        {
            get { return m_animations;  }
        }

        private bool m_mouseLook;

        private AgentInRegionFlags m_AgentInRegionFlags = AgentInRegionFlags.None;
        public AgentInRegionFlags AgentInRegion
        {
            get { return m_AgentInRegionFlags; }
            set { m_AgentInRegionFlags = value; }
        }
        public bool IsFullyInRegion
        {
            get { return (m_AgentInRegionFlags & AgentInRegionFlags.FullyInRegion) == AgentInRegionFlags.FullyInRegion; }
        }
        /// <summary>
        /// Whether the avatar may leave the region (a vehicle it sits on may cross): its viewer has arrived, or it is held, which crosses on inside the vehicle's own message and never holds the vehicle for its viewer
        /// (ADR 0048 point 1).
        /// </summary>
        public bool CanExitRegion
        {
            get { return (m_AgentInRegionFlags & AgentInRegionFlags.CanExitRegion) == AgentInRegionFlags.CanExitRegion; }
        }

        public bool IsInTransit
        {
            get { return m_scene.AvatarIsInTransit(UUID); }
        }

        public bool IsInTransitOnPrim
        {
            get { return m_scene.AvatarIsInTransitOnPrim(UUID); }
        }


        public float SpeedModifier
        {
            get { return m_speedModifier; }
            set { m_speedModifier = value; }
        }

        public bool ForceFly
        {
            get { return m_forceFly; }
            set { m_forceFly = value; }
        }

        public bool FlyDisabled
        {
            get { return m_flyDisabled; }
            set { m_flyDisabled = value; }
        }

        private int _attachmentRezCalled;

        private AvatarRemotePresences m_remotePresences;
        public AvatarRemotePresences RemotePresences
        {
            get
            {
                return m_remotePresences;
            }
        }

        #endregion

        #region Constructor(s)

        private ScenePresence(IClientAPI client, Scene world, RegionInfo reginfo)
        {
            m_regionHandle = reginfo.RegionHandle;
            m_controllingClient = client;
            Firstname = m_controllingClient.FirstName;
            Lastname = m_controllingClient.LastName;
            m_name = String.Format("{0} {1}", Firstname, Lastname);
            m_scene = world;
            m_uuid = client.AgentId;
            m_regionInfo = reginfo;
            m_localId = m_scene.AllocateLocalId();

            m_useFlySlow = m_scene.m_useFlySlow;
            m_usePreJump = m_scene.m_usePreJump;

            IGroupsModule gm = m_scene.RequestModuleInterface<IGroupsModule>();
            if (gm != null)
                m_grouptitle = gm.GetGroupTitle(m_uuid);

            m_scriptEngines = m_scene.RequestModuleInterfaces<IScriptModule>();

            ISceneViewModule sceneViewModule = m_scene.RequestModuleInterface<ISceneViewModule>();
            if (sceneViewModule != null)
                m_sceneView = sceneViewModule.CreateSceneView(this);
            else
                m_log.Warn("[SCENE PRESENCE]: Failed to create a scene view");

            SetAgentPositionInfo(null, true, m_controllingClient.StartPos, null, Vector3.Zero, m_velocity);

            m_animPersistUntil = 0;
            
            RegisterToEvents();
            SetDirectionVectors();
            SetDirectionFlags();

            m_remotePresences = new AvatarRemotePresences(world, this);
            m_connection = world.ConnectionManager.GetConnection(this.UUID);
            if (m_connection != null)   // can be null for bots which don't have a LLCV
                m_connection.ScenePresence = this;

            var simulatorFeaturesConfig = world.Config.Configs["SimulatorFeatures"];
            var sitTargetSystem = simulatorFeaturesConfig.GetString("SitTargetCompatibilityMode", "SecondLife");
            switch (sitTargetSystem.Trim().Replace(" ", "").ToLowerInvariant())
            {
                case "legacy":
                // experimentally determined "fudge factor" to make sit-target positions
                // the same as in SecondLife. Fudge factor was tested for 36 different
                // test cases including prims of type box, sphere, cylinder, and torus,
                // with varying parameters for sit target location, prim size, prim
                // rotation, prim cut, prim twist, prim taper, and prim shear. See mantis
                // issue #1716

                // Note from much farther in the future: the offsets from where this came from looked nothing like SL...

                m_sitTargetCorrectionPrimSpaceOffset = new Vector3(0.1f, 0.0f, 0.3f);
                m_sitTargetCorrectionAgentSpaceOffset = new Vector3(0.0f, 0.0f, 0.0f);
                m_sitTargetCorrectionMode = SitTargetCorrectionMode.Legacy;
                break;
                case "secondlife":
                m_sitTargetCorrectionPrimSpaceOffset = new Vector3(0.0f, 0.0f, 0.4f);
                m_sitTargetCorrectionAgentSpaceOffset = new Vector3(0.0f, 0.0f, -0.05f);
                m_sitTargetCorrectionMode = SitTargetCorrectionMode.SecondLife;
                break;
                default:
                    m_sitTargetCorrectionMode = SitTargetCorrectionMode.None;
                    break;
            }

            // Prime (cache) the user's group list.
            m_scene.UserGroupsGet(this.UUID);
        }

        public ScenePresence(IClientAPI client, Scene world, RegionInfo reginfo, AvatarAppearance appearance)
            : this(client, world, reginfo)
        {
            m_appearance = appearance;
        }

        public void RegisterToEvents()
        {
            m_controllingClient.OnRequestWearables += SendWearables;
            m_controllingClient.OnSetAppearance += SetAppearance;
            m_controllingClient.OnCompleteMovementToRegion += CompleteMovement;
            m_controllingClient.OnAgentUpdate += FilterAgentUpdate;
            m_controllingClient.OnAgentFOV += HandleAgentFieldOfView;
            m_controllingClient.OnAgentHeightWidth += HandleAgentHeightWidth;
            m_controllingClient.OnAgentRequestSit += HandleAgentRequestSit;
            m_controllingClient.OnAgentSit += HandleAgentSit;
            m_controllingClient.OnSetAlwaysRun += HandleSetAlwaysRun;
            m_controllingClient.OnStartAnim += HandleStartAnim;
            m_controllingClient.OnStopAnim += HandleStopAnim;
            m_controllingClient.OnRevokePermissions += HandleRevokePermissions;
            m_controllingClient.OnForceReleaseControls += HandleForceReleaseControls;
            m_controllingClient.AddGenericPacketHandler("autopilot", HandleAutopilotMessage);
            m_controllingClient.OnLogout += m_controllingClient_OnLogout;
            m_controllingClient.OnActivateGroup += HandleActivateGroup;
        }

        /// <summary>
        /// Lets go of what <see cref="RegisterToEvents"/> registered on the presence's client, before another client becomes the presence's (a held avatar's stand-in and the viewer's parked client, ADR 0048 point 2).
        /// The autopilot's generic handler stays: a client offers no way to remove one, and <see cref="HandleAutopilotMessage"/> takes a request only from the presence's own client.
        /// </summary>
        private void UnregisterFromEvents()
        {
            m_controllingClient.OnRequestWearables -= SendWearables;
            m_controllingClient.OnSetAppearance -= SetAppearance;
            m_controllingClient.OnCompleteMovementToRegion -= CompleteMovement;
            m_controllingClient.OnAgentUpdate -= FilterAgentUpdate;
            m_controllingClient.OnAgentFOV -= HandleAgentFieldOfView;
            m_controllingClient.OnAgentHeightWidth -= HandleAgentHeightWidth;
            m_controllingClient.OnAgentRequestSit -= HandleAgentRequestSit;
            m_controllingClient.OnAgentSit -= HandleAgentSit;
            m_controllingClient.OnSetAlwaysRun -= HandleSetAlwaysRun;
            m_controllingClient.OnStartAnim -= HandleStartAnim;
            m_controllingClient.OnStopAnim -= HandleStopAnim;
            m_controllingClient.OnRevokePermissions -= HandleRevokePermissions;
            m_controllingClient.OnForceReleaseControls -= HandleForceReleaseControls;
            m_controllingClient.OnLogout -= m_controllingClient_OnLogout;
            m_controllingClient.OnActivateGroup -= HandleActivateGroup;
        }

        void m_controllingClient_OnLogout(IClientAPI obj)
        {
            EndTheRidesSession();
            m_remotePresences?.TerminateAllNeighbors();
        }

        /// <summary>
        /// Implemented Control Flags
        /// </summary>
        internal enum Dir_ControlFlags
        {
            DIR_CONTROL_FLAG_FORWARD = AgentManager.ControlFlags.AGENT_CONTROL_AT_POS,
            DIR_CONTROL_FLAG_BACK = AgentManager.ControlFlags.AGENT_CONTROL_AT_NEG,
            DIR_CONTROL_FLAG_LEFT = AgentManager.ControlFlags.AGENT_CONTROL_LEFT_POS,
            DIR_CONTROL_FLAG_RIGHT = AgentManager.ControlFlags.AGENT_CONTROL_LEFT_NEG,
            DIR_CONTROL_FLAG_UP = AgentManager.ControlFlags.AGENT_CONTROL_UP_POS,
            DIR_CONTROL_FLAG_DOWN = AgentManager.ControlFlags.AGENT_CONTROL_UP_NEG,
            DIR_CONTROL_FLAG_UP_NUDGE = AgentManager.ControlFlags.AGENT_CONTROL_NUDGE_UP_POS,
            DIR_CONTROL_FLAG_DOWN_NUDGE = AgentManager.ControlFlags.AGENT_CONTROL_NUDGE_UP_NEG,
            DIR_CONTROL_FLAG_FORWARD_NUDGE = AgentManager.ControlFlags.AGENT_CONTROL_NUDGE_AT_POS,
            DIR_CONTROL_FLAG_REVERSE_NUDGE = AgentManager.ControlFlags.AGENT_CONTROL_NUDGE_AT_NEG,
            DIR_CONTROL_FLAG_LEFT_NUDGE = AgentManager.ControlFlags.AGENT_CONTROL_NUDGE_LEFT_POS,
            DIR_CONTROL_FLAG_RIGHT_NUDGE = AgentManager.ControlFlags.AGENT_CONTROL_NUDGE_LEFT_NEG,
        }

        // These are the controls that re considered primary movements.
        internal static uint PrimaryMovements = (uint)(Dir_ControlFlags.DIR_CONTROL_FLAG_FORWARD | Dir_ControlFlags.DIR_CONTROL_FLAG_BACK |
                                                       Dir_ControlFlags.DIR_CONTROL_FLAG_LEFT | Dir_ControlFlags.DIR_CONTROL_FLAG_RIGHT |
                                                       Dir_ControlFlags.DIR_CONTROL_FLAG_UP | Dir_ControlFlags.DIR_CONTROL_FLAG_DOWN);

        private const int MaxControlElements = 12;
        private readonly Vector3[] Dir_Vectors = new Vector3[MaxControlElements];
        private readonly Dir_ControlFlags[] Dir_Flags = new Dir_ControlFlags[MaxControlElements];

        /// <summary>
        /// Direction flags array
        /// </summary>
        private void SetDirectionFlags()
        {
            Dir_Flags[0] = Dir_ControlFlags.DIR_CONTROL_FLAG_FORWARD;
            Dir_Flags[1] = Dir_ControlFlags.DIR_CONTROL_FLAG_BACK;
            Dir_Flags[2] = Dir_ControlFlags.DIR_CONTROL_FLAG_LEFT;
            Dir_Flags[3] = Dir_ControlFlags.DIR_CONTROL_FLAG_RIGHT;
            Dir_Flags[4] = Dir_ControlFlags.DIR_CONTROL_FLAG_UP;
            Dir_Flags[5] = Dir_ControlFlags.DIR_CONTROL_FLAG_DOWN;
            Dir_Flags[6] = Dir_ControlFlags.DIR_CONTROL_FLAG_UP_NUDGE;
            Dir_Flags[7] = Dir_ControlFlags.DIR_CONTROL_FLAG_DOWN_NUDGE;
            Dir_Flags[8] = Dir_ControlFlags.DIR_CONTROL_FLAG_FORWARD_NUDGE;
            Dir_Flags[9] = Dir_ControlFlags.DIR_CONTROL_FLAG_REVERSE_NUDGE;
            Dir_Flags[10] = Dir_ControlFlags.DIR_CONTROL_FLAG_LEFT_NUDGE;
            Dir_Flags[11] = Dir_ControlFlags.DIR_CONTROL_FLAG_RIGHT_NUDGE;
        }

        /// <summary>
        /// Direction vectors array
        /// </summary>
        private void SetDirectionVectors()
        {
            Dir_Vectors[0] = new Vector3(1, 0, 0); //FORWARD
            Dir_Vectors[1] = new Vector3(-1, 0, 0); //BACK
            Dir_Vectors[2] = new Vector3(0, 1, 0); //LEFT
            Dir_Vectors[3] = new Vector3(0, -1, 0); //RIGHT
            Dir_Vectors[4] = new Vector3(0, 0, 1); //UP
            Dir_Vectors[5] = new Vector3(0, 0, -1); //DOWN
            Dir_Vectors[6] = new Vector3(0, 0, 0.1f); //UP_Nudge
            Dir_Vectors[7] = new Vector3(0, 0, 0.05f); //DOWN_Nudge     -- Small positive improves landing from hover
            Dir_Vectors[8] = new Vector3(2, 0, 0); //FORWARD*2
            Dir_Vectors[9] = new Vector3(-2, 0, 0); //BACK
            Dir_Vectors[10] = new Vector3(0, 6, 0); // LEFT_Nudge        -- Strafe nudge is faster than fwd/back nudges
            Dir_Vectors[11] = new Vector3(0, -6, 0); // RIGHT_Nudge     --
        }

#endregion

        public uint GenerateClientFlags(UUID ObjectID)
        {
            return m_scene.Permissions.GenerateClientFlags(m_uuid, ObjectID, false);
        }

#region Status Methods

        public SceneObjectPart GetSitTargetPart()
        {
            SceneObjectPart part = null;
            if (m_requestedSitTargetUUID != UUID.Zero)
                part = m_scene.GetSceneObjectPart(m_requestedSitTargetUUID);

            return part;
        }

        /// <summary>
        /// This turns a child agent, into a root agent
        /// This is called when an agent teleports into a region, or if an
        /// agent crosses into this region from a neighbor over the border
        /// Returns the parent ID of the agent, captured while the posInfo was locked.
        /// </summary>
        public SceneObjectPart MakeRootAgent(Vector3 pos)
        {
            StopControlsForwarding();   // a crossing that is taken back, or an avatar that arrives: nothing more of this avatar's is forwarded
            ClearKeptControls();        // what was kept belongs to the crossing it was kept in: an avatar that returns and crosses out again must not carry the earlier snapshot over what it holds now
            GameControlModule?.ResumeAfterTransit(UUID);   // a controller state kept while the avatar was in transit that the scripts have not had is posted now (ADR scripting/0009 point 7.1)
            SceneObjectPart part = GetSitTargetPart();

            DumpDebug("MakeRootAgent", "n/a");
            m_log.DebugFormat(
                "[SCENE]: Upgrading child to root agent for {0} in {1}",
                Name, m_scene.RegionInfo.RegionName);

            //m_log.DebugFormat("[SCENE]: known regions in {0}: {1}", Scene.RegionInfo.RegionName, KnownChildRegionHandles.Count);

            m_scene.SetRootAgentScene(m_uuid);

            if (m_requestedSitTargetID == 0)
            {
                // An avatar that arrives standing holds nobody's controls
                lock (m_scriptedcontrols)
                {
                    m_scriptedcontrols.Clear();
                    IgnoredControls = ScriptControlled.CONTROL_ZERO;
                }

                // A provisional avatar has been simulated since the crossing's acceptance: it takes the character's pose, and there is nothing to dead reckon (ADR 0045 point 2).
                bool fromProvisional = TakeProvisionalCharacter(out Vector3 provisionalPos);
                if (fromProvisional)
                {
                    pos = provisionalPos;
                    m_characterIsProvisional = true;   // PostProcessMakeRootAgent must not add a second character
                }
                //interpolate
                else if (_childAgentUpdateTime != 0)
                {
                    // The time the avatar was suspended in the region it left (when that region says) and this region's own time since the update (handoff brief 63c-3 item 1).
                    ulong now = CrossingClock();
                    float sinceReceipt = now > _childAgentUpdateTime ? (float)(now - _childAgentUpdateTime) : 0f;
                    pos = CrossingMotion.MovedOn(pos, Velocity, m_crossingSuspendedMilliseconds, sinceReceipt);
                    _childAgentUpdateTime = 0;
                    m_crossingSuspendedMilliseconds = 0f;
                    Util.ForceValidRegionXYZ(ref pos);  // don't let interpolation initiate a second crossing
                }

                if (!IsPlaceableAt(pos))   // a rider kept outside by its ride, within the reach, is where its ride took it (ADR 0050 point 5)
                {
                    Vector3 emergencyPos = new Vector3(128, 128, 128);

                    m_log.WarnFormat(
                        "[SCENE PRESENCE]: MakeRootAgent() was given an illegal position of {0} for avatar {1}, {2}.  Substituting {3}",
                        pos, Name, UUID, emergencyPos);

                    pos = emergencyPos;
                }

                if (!fromProvisional)
                    pos = LiftedAboveTerrain(pos);   // a provisional avatar was lifted when it started (BeginProvisionalRoot) and has moved since: its character is where the physics put it

                SetAgentPositionInfo(null, true, pos, null, Vector3.Zero, m_velocity);

                // get a new localid
                SwapToRootAgent();
                if (fromProvisional && PhysicsActor != null)
                    PhysicsActor.LocalID = m_localId;   // the character was made under the child's id
                m_isChildAgent = false;
                if (!IsBot)
                    m_scene.CommsManager.UserService.MakeLocalUser(m_uuid);

                if (m_appearance != null)
                {
                    if (m_appearance.AvatarHeight > 0)
                        SetHeight(m_appearance.AvatarHeight);
                }
                else
                {
                    m_log.ErrorFormat("[SCENE PRESENCE]: null appearance in MakeRoot in {0}", Scene.RegionInfo.RegionName);
                    // emergency; this really shouldn't happen
                    m_appearance = new AvatarAppearance(UUID);
                }
            }
            else
            {
                // get a new localid
                SwapToRootAgent();

                //avatar is coming in sitting on a group
                ContinueSitAsRootAgent(m_controllingClient, part, m_requestedSitTargetOffset);
            }

            return m_posInfo.Parent;
        }

        /// <summary>
        /// The position of an arrival lifted onto the ground when it is inside it (the avatar's centre is half its height above the terrain): what <see cref="MakeRootAgent"/> does to a non-provisional arrival and
        /// <see cref="BeginProvisionalRoot"/> to a provisional one, so that a crossing's character does not start under the terrain either.
        /// </summary>
        internal Vector3 LiftedAboveTerrain(Vector3 pos)
        {
            float posZLimit = (float)m_scene.Heightmap[(int)pos.X, (int)pos.Y];
            float newPosZ = posZLimit + m_avHeight / 2;
            if (posZLimit >= (pos.Z - (m_avHeight / 2)) && !(Single.IsInfinity(newPosZ) || Single.IsNaN(newPosZ)))
                pos = pos.WithZ(newPosZ);
            return pos;
        }

        /// <summary>
        /// Gets a new local ID for us to become root and informs the scene manager of the swap
        /// </summary>
        private void SwapToRootAgent()
        {
            uint oldId = m_localId;
            m_localId = m_scene.AllocateLocalId();
            m_scene.SwapChildToRootAgent(UUID, oldId, m_localId);
        }

        // This exists for those callers who want to wrap makeRootAgent in a lock. 
        // So the stuff that can't be nested inside locks, or doesn't need to be in the lock, goes here.
        public void PostProcessMakeRootAgent(SceneObjectPart parent, bool isFlying)
        {
            // Now that all the presence members are updated, add the physicsActor if needed.
            if (parent == null)
            {
                // The character a provisional avatar was simulated with is the root's: a second one would be a second body
                bool keepCharacter = m_characterIsProvisional && PhysicsActor != null;
                m_characterIsProvisional = false;
                if (!keepCharacter)
                    AddToPhysicalScene(isFlying);
                if (m_forceFly)
                {
                    PhysicsActor.Flying = true;
                }
                else if (m_flyDisabled)
                {
                    PhysicsActor.Flying = false;
                }
            }

            //if we have attachments to rez, do it up
            RezAttachmentsFromUpdate();

            RefreshPrivacy();   // a new root's zone is looked at before anything of the others is sent to it (ADR 0049 point 1)
            List<ScenePresence> AnimAgents = m_scene.GetScenePresences();
            foreach (ScenePresence p in AnimAgents)
            {
                if (p != this && ParcelPrivacy.MaySee(this, p))
                    p.SendAnimPackToClient(ControllingClient);
            }

            ClearSceneView();

            m_scene.EventManager.TriggerOnMakeRootAgent(this);
        }

        /// <summary>The attachments of a child agent update, at most <see cref="RemoteObjectRules.MaxAttachments"/> of them.</summary>
        internal static List<byte[]> LimitIncomingAttachments(List<byte[]> attachments)
        {
            if (attachments == null || attachments.Count <= RemoteObjectRules.MaxAttachments)
                return attachments;

            m_log.WarnFormat("[SCENE PRESENCE]: A child agent update carried {0} attachments: the first {1} are considered", attachments.Count, RemoteObjectRules.MaxAttachments);
            return attachments.GetRange(0, RemoteObjectRules.MaxAttachments);
        }

        /// <summary>
        /// Builds one attachment of a child agent update and decides whether this avatar may wear it here. What the previous region sent is not believed (handoff brief 64 stage b, item 2): the number of
        /// parts is bounded before any is built, the compiled scripts it carries are dropped, and it must be an attachment owned, in every part, by this avatar. The check that its inventory item is one
        /// this avatar owns is <see cref="IncomingAttachmentItemIsTheAvatars"/> (docs/security.md); an attachment whose item fails it is dropped, not the avatar. <paramref name="itemsThisUpdate"/> holds
        /// the items already accepted from the same update, so that one item is not worn twice.
        /// </summary>
        internal bool TryAcceptIncomingAttachment(byte[] data, out SceneObjectGroup attachment, ISet<UUID> itemsThisUpdate = null)
        {
            attachment = null;
            SceneObjectGroup built;
            try
            {
                var engine = ProviderRegistry.Instance.Get<ISerializationEngine>();
                built = engine.SceneObjectSerializer.DeserializeGroupFromBytes(data, RemoteObjectRules.MaxParts);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[SCENE PRESENCE]: An attachment in the child agent update of {0} could not be read ({1}): not worn", UUID, e.GetType().Name);
                return false;
            }

            RemoteObjectRules.DropWireBytecode(built);

            string problem = RemoteObjectRules.CheckStructure(built);
            if (problem == null && !built.IsAttachment)
                problem = "it is not an attachment";
            if (problem == null && built.OwnerID != UUID)
                problem = "it is owned by someone else";
            if (problem == null)
            {
                foreach (SceneObjectPart part in built.GetParts())
                {
                    if (part.OwnerID != UUID)
                    {
                        problem = "a part of it is owned by someone else";
                        break;
                    }
                }
            }

            if (problem != null)
            {
                m_log.WarnFormat("[SCENE PRESENCE]: An attachment in the child agent update of {0} is refused: {1}", UUID, problem);
                return false;
            }

            if (!IncomingAttachmentItemIsTheAvatars(built, itemsThisUpdate))
                return false;

            attachment = built;
            return true;
        }

        /// <summary>
        /// The inventory item an incoming attachment says it was made from is written to when the attachment is saved (its asset, name and types are replaced with the object's) and deleted when the
        /// attachment is dropped to the ground, so it must be this avatar's own item, an object (not a link or a notecard), and not one already worn. A temporary attachment has no item (its id is made up
        /// when it is attached) and is not looked up. Costs one read of the inventory store per attachment: Halcyon keeps no inventory in memory (ADR inventory/0002 point 8), so there is no cached
        /// list to ask. The reads are part of the arrival's <c>attachments</c> phase (docs/crossings.md), which runs before the release call, one indexed read each. A store that cannot be read is a no: the
        /// attachment is dropped with a log line naming the exception's type.
        /// </summary>
        private bool IncomingAttachmentItemIsTheAvatars(SceneObjectGroup built, ISet<UUID> itemsThisUpdate)
        {
            if (built.IsTempAttachment)
                return true;

            UUID itemId = built.GetFromItemID();
            string problem = null;
            if (itemId == UUID.Zero)
            {
                problem = "it names no inventory item";
            }
            else if (GetAttachmentByItemID(itemId) != null || (itemsThisUpdate != null && itemsThisUpdate.Contains(itemId)))
            {
                problem = "its inventory item is already worn";
            }
            else
            {
                try
                {
                    Halcyon.Data.InventoryProviders providers = ProviderRegistry.Instance.Get<Halcyon.Data.InventoryProviders>();
                    InventoryItemBase item = providers?.GetCheckedProvider().FindItem(UUID, itemId);
                    if (item == null)
                        problem = "its inventory item cannot be read";
                    else if (item.AssetType != (int)AssetType.Object || (item.InvType != (int)InventoryType.Object && item.InvType != (int)InventoryType.Attachment))
                        problem = "its inventory item is not an object";
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    problem = InventoryStorageException.IsRefusal(e) ? "its inventory item is not one of this avatar's" : "its inventory item could not be read (" + e.GetType().Name + ")";
                }
            }

            if (problem != null)
            {
                m_log.WarnFormat("[SCENE PRESENCE]: An attachment in the child agent update of {0} is dropped: {1}", UUID, problem);
                return false;
            }

            itemsThisUpdate?.Add(itemId);
            return true;
        }

        private void ClearSceneView()
        {
            foreach (ScenePresence sp in Scene.GetScenePresences())
                sp.SceneView.ClearFromScene(this);
            SceneView.ClearScene();
        }

        private void ContinueSitAsRootAgent(IClientAPI client, SceneObjectPart part, Vector3 offset)
        {
            Quaternion sitOrientation = Quaternion.Identity;

            DumpDebug("ContinueSitAsRootAgent", "n/a");

            if (part != null)
            {
                lock (m_posInfo)
                {
                    SceneObjectGroup group = part.ParentGroup;
                    SitTargetInfo sitInfo = group.SitTargetForPart(part.UUID);

                    part.AddSeatedAvatar(this, false);
                    sitOrientation = sitInfo.Rotation;

                    m_requestedSitTargetUUID = part.UUID;
                    m_requestedSitTargetID = part.LocalId;
                    if (m_arrivingSeatedByScript)
                    {
                        m_seatedByScript = true;   // the mark came with the avatar (ADR scripting/0008 point 9)
                        m_seatHoldTold = false;
                        m_arrivingSeatedByScript = false;
                    }

                    if (m_avatarMovesWithPart)
                    {
                        Vector3 newPos = sitInfo.Offset;
                        newPos += m_sitTargetCorrectionPrimSpaceOffset + m_sitTargetCorrectionAgentSpaceOffset * sitInfo.Rotation;
                        m_bodyRot = sitInfo.Rotation;
                        //Rotation = sitTargetOrient;
                        SetAgentPositionInfo(null, true, newPos, part, part.AbsolutePosition, Vector3.Zero);
                    }
                }
                //m_animPersistUntil = 0;    // abort any timed animation

                // Avatar has arrived on prim
                int avatarsRemainingOnPrim = part.ParentGroup.RidingAvatarArrivedFromOtherSim();
                if (avatarsRemainingOnPrim > 0)
                {
                    m_log.InfoFormat("[SCENE PRESENCE]: {0} Recognizing incoming avatar {1} seated on {2} ({3} remain)",
                        Scene.RegionInfo.RegionName, this.UUID.ToString(), part.ParentGroup.Name, part.ParentGroup.AvatarsToExpect);
                }

                m_scene.EventManager.TriggerOnCrossedAvatarReady(part, this.UUID);

                //mitigation for client not getting the required immediate update for crossing objects
                //part.ParentGroup.SendFullUpdateToClientImmediate(this.ControllingClient);

                // Trigger any remaining events that rely on the avatar being present.
                if (!part.ParentGroup.IsAttachment)
                    if (avatarsRemainingOnPrim == 0)
                        part.ParentGroup.TriggerScriptChangedEvent(Changed.REGION);

                if (ControllingClient.DebugCrossings)
                {
                    ulong elapsedMs = (Util.GetLongTickCount() - part.ParentGroup.TimeReceived);
                    string msg = (elapsedMs / 1000.0f).ToString("0.000") + " seconds to confirm seated on object  for " + this.Name;
                    m_log.Info("[CROSSING]: " + msg);
                    MessageToUserFromServer(msg);
                }
            }
            else
            {
                m_log.ErrorFormat("[SCENE PRESENCE]: ContinueSitAsRootAgent could not find seated prim {0} for agent {1}", m_requestedSitTargetUUID.ToString(), client.AgentId.ToString());
            }
        }

        /// <summary>
        /// This turns a root agent into a child agent
        /// when an agent departs this region for a neighbor, this gets called.
        ///
        /// It doesn't get called for a teleport.  Reason being, an agent that
        /// teleports out may not end up anywhere near this region
        /// </summary>
        public void MakeChildAgent(ulong destinationRegionHandle)
        {
            DumpDebug("MakeChildAgent", "n/a");
            m_log.Info("[SCENE]: " + Scene.RegionInfo.RegionName + ": MakeChildAgent...");

            m_animations.Clear(m_scene.AvatarIsInTransitOnPrim(UUID));

            // Clear controls in the child SP. (They'll be set again if the root agent returns, if needed.
            lock (m_scriptedcontrols)
            {
                m_scriptedcontrols.Clear();
                IgnoredControls = ScriptControlled.CONTROL_ZERO;
            }

//            m_log.DebugFormat(
//                 "[SCENE PRESENCE]: Downgrading root agent {0}, {1} to a child agent in {2}",
//                 Name, UUID, m_scene.RegionInfo.RegionName);

            // Don't zero out the velocity since this can cause problems when an avatar is making a region crossing,
            // depending on the exact timing.  This shouldn't matter anyway since child agent positions are not updated.
            //Velocity = Vector3.Zero;

            RemoveFromPhysicalScene();
            m_requestedSitTargetID = 0;
            m_requestedSitTargetUUID = UUID.Zero;
            ClearSeatMark();
            lock (m_posInfo)
            {
                Vector3 restorePos = m_posInfo.Parent == null ? AbsolutePosition : m_posInfo.m_parentPos;
                this.AgentInRegion = AgentInRegionFlags.None;
                m_isChildAgent = true;
                m_posInfo.Position = restorePos;
                m_posInfo.Parent = null;
                m_posInfo.m_parentPos = Vector3.Zero;
                m_scene.SwapRootAgentCount(true);
                currentParcelUUID = UUID.Zero;  // so that if the agent reenters this region, it recognizes it as a parcel change.
                if (!IsBot)
                    m_scene.CommsManager.UserService.UnmakeLocalUser(m_uuid);
            }
            m_scene.EventManager.TriggerOnMakeChildAgent(this);

            ClearSceneView();
        }

        /// <summary>
        /// Removes physics plugin scene representation of this agent if it exists.
        /// </summary>
        public void RemoveFromPhysicalScene()
        {
            DumpDebug("RemoveFromPhysicalScene", "n/a");
            Velocity = Vector3.Zero; 
            JoltCharacter pa = PhysicsActor;
            if (pa != null)
            {
                pa.OnRequestTerseUpdate -= SendPhysicsTerseUpdate;
                pa.OnPositionUpdate -= new PositionUpdate(m_physicsActor_OnPositionUpdate);
                m_scene.PhysicsScene.RemoveAvatar(pa);
                pa.UnSubscribeEvents();
                pa.OnCollisionUpdate -= PhysicsCollisionUpdate;
                PhysicsActor = null;
            }
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="pos"></param>
        public void Teleport(Vector3 pos)
        {
            Box boundingBox = GetBoundingBox(false);
            float zmin = (float)Scene.Heightmap.CalculateHeightAt(pos.X, pos.Y);
            if (pos.Z < zmin + (boundingBox.Extent.Z / 2))
                pos = pos.WithZ(zmin + (boundingBox.Extent.Z / 2));
            Velocity = Vector3.Zero;
            PhysicsActor?.ClearCarriedVelocity();     // the momentum it had does not go with it (ADR physics/0008)
            AbsolutePosition = pos;

            SendTerseUpdateToAllClients();
        }

        /// <summary>
        ///
        /// </summary>
        public void StopMovement()
        {
        }

#endregion

#region Event Handlers

        /// <summary>
        /// Sets avatar height in the physics plugin
        /// </summary>
        public void SetHeight(float height)
        {
            m_avHeight = height;
            var pa = PhysicsActor;
            if (pa != null && !IsChildAgent)
            {
                pa.Size = new Vector3(0f, 0f, m_avHeight);
                pa.Mass = AvatarMass;
                pa.HipHeight = AvatarHipHeight;
            }
        }

        public void MessageToUserFromServer(string msg)
        {
            Scene.SimChat(msg, ChatTypeEnum.Direct, 0, Vector3.Zero, this.Scene.RegionInfo.RegionName, UUID.Zero, this.UUID, UUID.Zero, false);
        }

        public void ConfirmHandoff(bool fromViewer)
        {
            ulong elapsedMs = (Util.GetLongTickCount() - m_callbackTime);
            string callbackURI;
            //m_log.Error(">>>>>>>>>> CONFIRM HANDOFF of "+this.Name+" fromViewer="+fromViewer.ToString());

            // There's a race between a fast viewer response and the server response. 
            // Server will almost always come in first but on a local test server it might not.
            lock (m_callbackLock)
            {
                // only send the release from one thread.
                callbackURI = m_callbackURI;
                m_callbackURI = null;
            }

            if (!String.IsNullOrEmpty(callbackURI))
            {
                m_log.WarnFormat("[SCENE PRESENCE]: Releasing agent for {0} in URI {1}", this.Name, callbackURI);
                Scene.SendReleaseAgent(m_rootRegionHandle, UUID, callbackURI, m_departingRegion);
            }
            if (ControllingClient.DebugCrossings && fromViewer && (m_callbackTime != 0))
            {
                string elapsed = (elapsedMs / 1000.0).ToString("0.000");
                string msg = elapsed + " seconds to confirm crossing complete for " + this.Name;
                m_log.Info("[CROSSING]: "+msg);
                MessageToUserFromServer(msg);
            }
        }

        /// <summary>
        /// Complete Avatar's movement into the region
        /// </summary>
        public void CompleteMovement()
        {
            int completeMovementStart = Environment.TickCount;
            m_log.InfoFormat("[SCENE PRESENCE]: CompleteMovement received for {0} ({1}) in region {2} status={3}",
                UUID.ToString(), Name, Scene.RegionInfo.RegionName, (uint)this.AgentInRegion);
            DumpDebug("CompleteMovement", "n/a");

            // The viewer's arrival at a held avatar is a takeover (ADR 0048 point 4): it runs the viewer-facing half of an arrival, before the check below, which a held avatar's flags would stop.
            if (TakeOverHeld())
                return;

            if (this.AgentInRegion != AgentInRegionFlags.None)
                return; // Duplicate parallel request? Avoid duplicate online notifications and other problems.

            if (ArrivalIsRefused())
                return; // the crossing was cancelled or timed out here: the region left has the avatar, and no second root is made
            AfterArrivalCheck?.Invoke();

            // this.AgentInRegion is initialized to AgentInRegionFlags.None
            long completeMovementTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
            bool arrivedByCrossing = m_isChildAgent && (m_locomotionFlags & AgentLocomotionFlags.Crossing) != 0;
            CrossingKind arrivalKind = m_requestedSitTargetID != 0 ? CrossingKind.AvatarSeated : CrossingKind.Avatar;
            bool refusedLate = false;
            bool rerunAfterFootPass = false;
            long acceptedAt = System.Threading.Interlocked.Exchange(ref CrossingAcceptedAt, 0);
            if (arrivedByCrossing && acceptedAt != 0)
                CrossingTimer.RecordPhase(Scene.StatsReporter?.Measurements, arrivalKind, UUID, CrossingPhase.ViewerArrival, System.Diagnostics.Stopwatch.GetElapsedTime(acceptedAt));
            try
            {
                Vector3 look = Velocity;
                if (m_isChildAgent)
                {
                    Vector3 pos;
                    bool flying;
                    SceneObjectPart parent = null;
                    if (m_requestedSitTargetID != 0)
                        parent = Scene.GetSceneObjectPart(m_requestedSitTargetID);

                    lock (m_posInfo)
                    {
                        // The decision is taken once more in the step that makes the root: a time-out or a cancel that ran to its end since the first look has recorded its tombstone under this lock (CancelProvisionalRoot),
                        // so either it is seen here or the state is still there to be taken, and once this step has made the root neither can take it. The region left is told unknown for a tombstoned crossing and takes the
                        // avatar back: no second root (ADR 0045 point 6).
                        if (arrivedByCrossing && ArrivalIsRefused())
                        {
                            refusedLate = true;
                            return;
                        }
                        if (System.Threading.Volatile.Read(ref m_footPassing) != 0)
                        {
                            // The avatar began to be passed on to the next region (ADR 0048 point 12) after the first look: the arrival is decided again when that is over, on its outcome.
                            refusedLate = true;
                            rerunAfterFootPass = true;
                            return;
                        }

                        m_isChildAgent = false;
                        m_arrivalWatch = null;
                        if (arrivedByCrossing)
                            RecordCrossingTaken();   // before anything can send the avatar on: a region left that asks later is told superseded, never unknown
                        flying = ((m_AgentControlFlags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_FLY) != 0);
                        // m_log.Warn("[SCENE PRESENCE]: CompleteMovement, flying=" + flying.ToString());

                        pos = AbsolutePosition;
                        if (parent == null)
                        {
                            // not already marked seated, check for sitting
                            if (AvatarMovesWithPart && (m_requestedSitTargetID != 0))
                            {
                                // now make it all consistent with updated parent ID while inside the lock
                                SetAgentPositionInfo(null, true, m_sitTargetCorrectionPrimSpaceOffset, parent, pos, m_velocity);
                            }
                        }
                    }

                    parent = MakeRootAgent(pos);

                    // Release the lock before calling PostProcessMakeRootAgent, it calls functions that use lock
                    PostProcessMakeRootAgent(parent, flying);
                    if (arrivedByCrossing)
                        CrossingTimer.RecordPhase(Scene.StatsReporter?.Measurements, arrivalKind, UUID, CrossingPhase.Upgrade, System.Diagnostics.Stopwatch.GetElapsedTime(completeMovementTimestamp));
                    ConfirmHandoff(true);
                    //m_log.DebugFormat("[SCENE PRESENCE]: Completed movement");
                }

                m_controllingClient.MoveAgentIntoRegion(m_regionInfo, AbsolutePosition, look);
                this.AgentInRegion |= AgentInRegionFlags.CompleteMovementReceived;

                Util.FireAndForget(delegate(object o)
                {
                    int triggerOnCompletedMovementToNewRegionStart = Environment.TickCount;

                    try
                    {
                        Scene.CommsManager.UserService.GetUserProfile(this.UUID, true);  // force a cache refresh
                        this.AgentInRegion |= AgentInRegionFlags.FetchedProfile;

                        SendInitialData();
                        Scene.EventManager.TriggerOnCompletedMovementToNewRegion(this);
                    }
                    finally
                    {
                        m_log.DebugFormat("[SCENE PRESENCE]: TriggerOnCompletedMovementToNewRegion {0} ms", Environment.TickCount - triggerOnCompletedMovementToNewRegionStart);
                    }

                    Thread.Sleep(250);
                    m_scene.LandChannel.RefreshParcelInfo(m_controllingClient, true);
                    this.AgentInRegion |= AgentInRegionFlags.ParcelInfoSent;
                });
            }
            finally
            {
                m_log.DebugFormat("[SCENE PRESENCE]: CompleteMovement {0} ms", Environment.TickCount - completeMovementStart);
                if (!refusedLate)   // a refused arrival is as if it had not come: a retry's arrival is not taken for a duplicate
                {
                    if (arrivedByCrossing)
                        CrossingTimer.RecordPhase(Scene.StatsReporter?.Measurements, arrivalKind, UUID, CrossingPhase.CompleteMovement, System.Diagnostics.Stopwatch.GetElapsedTime(completeMovementTimestamp));
                    this.AgentInRegion |= AgentInRegionFlags.CompleteMovementReceived;  // just in case
                }
                if (rerunAfterFootPass)
                {
                    WaitForFootPassOn();
                    CompleteMovement();
                }
            }
        }

        /// <summary>
        /// Do everything required once a client completes its movement into a region
        /// </summary>
        public void SendInitialData()
        {
            // Moved this into CompleteMovement to ensure that m_appearance is initialized before
            // the inventory arrives
            // m_scene.GetAvatarAppearance(m_controllingClient, out m_appearance);

            if (!IsBot)
                SendAvatarData(ControllingClient, true);
            this.AgentInRegion |= AgentInRegionFlags.InitialDataReady;
            SceneView.SendInitialFullUpdateToAllClients();

            SendAnimPack();
        }

        public void FilterAgentUpdate(IClientAPI remoteClient, LibreMetaverse.Packets.AgentUpdatePacket.AgentDataBlock x)
        {
            bool update;

            if (m_lastAgentUpdate != null)
            {
                // These should be ordered from most-likely to
                // least likely to change. I've made an initial
                // guess at that.
                update =
                   (
                    (m_moveToPositionInProgress) ||
                    (Util.NotEquals(x.BodyRotation, m_lastAgentUpdate.BodyRotation, Util.DefaultComparePrecision)) ||
                    (Util.NotEquals(x.CameraAtAxis, m_lastAgentUpdate.CameraAtAxis, Util.DefaultComparePrecision)) ||
                    (Util.NotEquals(x.CameraCenter, m_lastAgentUpdate.CameraCenter, Util.DefaultComparePrecision)) ||
                    (Util.NotEquals(x.CameraLeftAxis, m_lastAgentUpdate.CameraLeftAxis, Util.DefaultComparePrecision)) ||
                    (Util.NotEquals(x.CameraUpAxis, m_lastAgentUpdate.CameraUpAxis, Util.DefaultComparePrecision)) ||
                    (x.ControlFlags != m_lastAgentUpdate.ControlFlags) ||
                    (Util.NotEquals(x.Far, m_lastAgentUpdate.Far, Util.DefaultComparePrecision)) ||
                    (x.Flags != m_lastAgentUpdate.Flags) ||
                    (x.State != m_lastAgentUpdate.State) ||
                    (Util.NotEquals(x.HeadRotation, m_lastAgentUpdate.HeadRotation, Util.DefaultComparePrecision)) ||
                    (x.SessionID != m_lastAgentUpdate.SessionID) ||
                    (x.AgentID != m_lastAgentUpdate.AgentID)
                   );
            }
            else
            {
                update = true;
            }

            if (update)
            {
                // m_log.WarnFormat("[SCENE PRESENCE]: AgentUpdate: {0} {1} {2} {3} {4}", this.Name, x.Flags.ToString("X2"), x.ControlFlags.ToString("X8"), x.State.ToString(), this.Velocity.ToString());
                AgentUpdateArgs arg = new AgentUpdateArgs
                {
                    AgentID = x.AgentID,
                    BodyRotation = x.BodyRotation,
                    CameraAtAxis = x.CameraAtAxis,
                    CameraCenter = x.CameraCenter,
                    CameraLeftAxis = x.CameraLeftAxis,
                    CameraUpAxis = x.CameraUpAxis,
                    ControlFlags = x.ControlFlags,
                    Far = x.Far,
                    Flags = x.Flags,
                    HeadRotation = x.HeadRotation,
                    SessionID = x.SessionID,
                    State = x.State
                };

                m_lastAgentUpdate = arg; // save this set of arguments for nexttime
                HandleAgentUpdate(remoteClient, arg);
            }
        }

        public Box GetBoundingBox(bool isRelative)
        {
            Vector3 center;
            Vector3 size;
            if (Animations.StateAnimationID == AnimationSet.Animations.AnimsUUID["SIT_GROUND_CONSTRAINED"])
            {
                // This is for ground sitting avatars
                float height = Appearance.AvatarHeight / 2.66666667f;
                size = new Vector3(0.675f, 0.9f, height);
                center = new Vector3(0.0f, 0.0f, -height);
            }
            else
            {
                // This is for standing/flying avatars
                size = new Vector3(0.45f, 0.6f, Appearance.AvatarHeight);
                center = Vector3.Zero;
            }
            if (!isRelative)
            {
                PositionInfo info = GetPosInfo();
                center += info.Position;
            }

            return new Box(center, size);
        }

        public bool IsAtTarget(Vector3 target, float tolerance)
        {
            Box shell = this.GetBoundingBox(false);
            Vector3 size = shell.Size;
            size = size.WithX(size.X + tolerance);
            size = size.WithY(size.Y + tolerance);
            size = size.WithZ(size.Z + tolerance);
            shell = new Box(shell.Center, size);

            return shell.ContainsPoint(target);
        }

        public bool IsAtTarget(Vector3 target)
        {
            return IsAtTarget(target, MOVE_TO_TARGET_TOLERANCE * 2.0f);
        }

        public async Task UpdateForDrawDistanceChange()
        {
            await m_remotePresences.HandleDrawDistanceChanged((uint)m_DrawDistance);
        }

        /// <summary>
        /// This is the event handler for client movement.   If a client is moving, this event is triggering.
        /// </summary>
        public void HandleAgentUpdate(IClientAPI remoteClient, AgentUpdateArgs agentData)
        {
            if (IsHeld)
                return;   // nothing comes from a held avatar's own viewer: its keys are forwarded (ADR 0048 point 2)

            // The viewer's own update reached this region: whatever the region it left forwards from now on is older, and is refused (ADR 0045 point 3, handoff brief 63c-2).
            m_incomingControls?.CloseForDirectUpdate();

            if (m_isChildAgent)
            {
                // A child agent's update is not applied; the region the avatar crossed out of keeps its viewer's updates for a few seconds and sends them to the region entered (ADR 0045 point 3).
                ForwardControlsToRegionEntered(agentData);
                return;
            }
            if (IsInTransit)
            {
                // Not applied (the physics is suspended), but kept: the crossing's update carries the freshest the viewer said (ADR 0045 point 3).
                KeepControlsInTransit(agentData);
                return;
            }

            ApplyAgentUpdate(agentData);
        }

        /// <summary>What <see cref="HandleAgentUpdate"/> does with the update of a root avatar that is not in transit, and what the region entered does with a message the region left forwarded for a root.</summary>
        private void ApplyAgentUpdate(AgentUpdateArgs agentData)
        {
            ClearKeptControls();

            SceneObjectPart part = m_posInfo.Parent;
            EntityBase.PositionInfo posInfo = GetPosInfo();
            if (part != null)
            {   // sitting on a prim
                if (part.ParentGroup.InTransit)
                {
                    // m_log.Warn("[CROSSING]: AgentUpdate called during prim transit! Ignored.");
                    return;
                }
            }

            if (!posInfo.Position.IsFinite())
            {
                RemoveFromPhysicalScene();
                m_log.Error("[SCENE PRESENCE]: NonFinite Avatar position detected... Reset Position. Mantis this please. Error# 9999902");

                if (m_LastFinitePos.IsFinite())
                {
                    SetAgentPositionInfo(false, m_LastFinitePos, posInfo.Parent, Vector3.Zero, Vector3.Zero);
                }
                else
                {
                    Vector3 emergencyPos = new Vector3(127.0f, 127.0f, 127.0f);
                    SetAgentPositionInfo(false, emergencyPos, posInfo.Parent, Vector3.Zero, Vector3.Zero);
                    m_log.Error("[SCENE PRESENCE]: NonFinite Avatar position detected... Reset Position. Mantis this please. Error# 9999903");
                }

                AddToPhysicalScene(false);
            }
            else
            {
                m_LastFinitePos = m_posInfo.Position;
            }

            m_perfMonMS = Environment.TickCount;

            uint flags = agentData.ControlFlags;
            Quaternion bodyRotation = agentData.BodyRotation;

            // Camera location in world.  We'll need to raytrace
            // from this location from time to time.

            bool doCullingCheck = false;
            bool update_rotation = false;
            bool provisional = m_isChildAgent;   // a provisional avatar: the movement below, and nothing that reaches a viewer or a neighbour
            if (!provisional && m_sceneView != null && m_sceneView.UseCulling)
            {
                if (!m_sceneView.NeedsFullSceneUpdate && (Environment.TickCount - m_lastCullCheckMS) > 0 &&
                    Vector3.DistanceSquared(agentData.CameraCenter, m_lastCameraCenter) > m_sceneView.DistanceBeforeCullingRequired * m_sceneView.DistanceBeforeCullingRequired)
                {
                    //Check for new entities that we may now be able to see with this camera movement
                    m_lastCameraCenter = agentData.CameraCenter;
                    doCullingCheck = true;
                }
                else if (!m_sceneView.NeedsFullSceneUpdate && agentData.Far > m_DrawDistance)
                {
                    //Check to see if the draw distance has gone up
                    doCullingCheck = true;
                }
                //Do a culling check, if required
                if (doCullingCheck)
                {
                    m_sceneView.CheckForDistantEntitiesToShow();
                    //Also tell all child regions about the change
                    SendChildAgentUpdate();
                    m_lastCullCheckMS = Environment.TickCount + 1000;//Only do the camera check at the most once a sec
                }
            }



            SetCameraFrame(agentData.CameraCenter, agentData.CameraAtAxis, agentData.CameraLeftAxis, agentData.CameraUpAxis);


            // check if the Agent's Draw distance setting has changed
            if (m_DrawDistance != agentData.Far)
            {
                m_DrawDistance = agentData.Far;
                if (!provisional)
                    UpdateForDrawDistanceChange().FireAndForget(); // FireAndForget prevents exceptions from crashing the system and logs them. As opposed to awiting around for thi s to finish or never getting any of the exceptions.
            }

            if ((flags & (uint) AgentManager.ControlFlags.AGENT_CONTROL_STAND_UP) != 0 && !SeatRefusesToLetGo())   // a seat that holds the avatar: a control flag the region does not act on
            {
                StandUp(false, true);
                bodyRotation = m_bodyRot;   // if standing, preserve the current rotation
                update_rotation = true;
            }

            bool wasMouseLook = m_mouseLook;
            m_mouseLook = (flags & (uint) AgentManager.ControlFlags.AGENT_CONTROL_MOUSELOOK) != 0;
            if (m_mouseLook != wasMouseLook)
                update_rotation = true;   // the rotation reported for the avatar keeps the look pitch in mouselook only (check 112): the viewers get it when the avatar enters or leaves

            lock (m_scriptedcontrols)
            {
                if (m_scriptedcontrols.Count > 0)
                {
                    SendControlToScripts(flags);
                    flags = RemoveIgnoredControls(flags, IgnoredControls);
                }
            }

            JoltCharacter physActor = PhysicsActor;

            if (flags != m_AgentControlFlags && m_log.IsDebugEnabled)
            {
                // The measurement of a control change at a border (docs/crossings.md, "What ADR 0045 targets, measured"): the time this region applied it, in Unix milliseconds. The agent's id and the flags, nothing else.
                m_log.DebugFormat(System.Globalization.CultureInfo.InvariantCulture, "[CROSSING]: {0} controls {1:X} applied at {2}", UUID, flags, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            }

            // The jump key's edge belongs to the update that put the key down and to the movement call of that update: none is kept for a later one (a ground sit makes no movement call)
            m_jumpKeyEdge = false;
            m_jumpKeyEdgeWhileScriptMoved = false;

            m_AgentControlFlags = flags;
            m_headrotation = agentData.HeadRotation;
            m_state = (AgentState)agentData.State;

            if (physActor == null)
            {
                Velocity = Vector3.Zero;
                return;
            }

            if ((flags & (uint) AgentManager.ControlFlags.AGENT_CONTROL_SIT_ON_GROUND) != 0)
            {
                m_animPersistUntil = 0;    // abort any timed animation
                TrySetMovementAnimation("SIT_GROUND_CONSTRAINED");
                SetSittingGround(true);
            }
            // In the future, these values might need to go global.
            // Here's where you get them.

            if (m_allowMovement)
            {
                bool update_movementflag = false;
                bool DCFlagKeyPressed = false;
                Vector3 agent_control_v3 = Vector3.Zero;

                // Update the physactor's rotation. This communicates the rotation to the character controller: the avatar's reported rotation (the yaw, plus the look pitch in mouselook, as Second Life's), which the character
                // turns a local force and its falling drag box by. The camera's pitch alters no movement vector (brief 112): that is GaitTarget's, from m_bodyRot.
                physActor.Rotation = ReportedRotationOf(bodyRotation);

                bool oldflying = physActor.Flying;

                if (m_forceFly)
                    physActor.Flying = true;
                else if (m_flyDisabled)
                    physActor.Flying = false;
                else
                    physActor.Flying = ((flags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_FLY) != 0);

                if (physActor.Flying != oldflying)
                {
                    update_movementflag = true;

                    if (physActor.Flying && physActor.CollidingGround)
                    {
                        m_takeoffUntil = AnimationClock() + (long)(TAKEOFF_HOLD * TimeSpan.TicksPerSecond);   // Taking Off, for as long as the hold (a flight that starts in the air has none)
                        physActor.AddForce(new Vector3(0f, 0f, FLY_LAUNCH_FORCE) * physActor.Mass, ForceType.GlobalLinearImpulse);
                    }
                }

                if (bodyRotation != m_bodyRot)
                {
                    m_bodyRot = bodyRotation;
                    update_rotation = true;
                }

                if (m_posInfo.Parent != null)
                {
                    // abort any automated movement
                    m_moveToPositionTarget = Vector3.Zero;
                    m_moveToPositionInProgress = false;
                    update_movementflag = true;
                }
                else
                {
                
                    bool bAllowUpdateMoveToPosition = false;
                    bool bResetMoveToPosition = false;

                    // The keys' vectors are the same in every camera mode: the body's pitch is no part of a movement, except a flight in mouselook (AddNewMovement's followLook; GaitTarget takes the heading from its yaw alone).
                    Vector3[] dirVectors = Dir_Vectors;

                    bool nudgeStarted = false;
                    for (int i=0; i<Dir_Flags.Length; ++i)
                    {
                        Dir_ControlFlags DCF = Dir_Flags[i];

                        if ((flags & (uint) DCF) != 0)
                        {
                            bResetMoveToPosition = true;
                            DCFlagKeyPressed = true;
                            StopAutoWalk("a movement key", false);
                            agent_control_v3 += dirVectors[i];
                            
                            if ((m_movementflag & (uint) DCF) == 0)
                            {
                                if (DCF == Dir_ControlFlags.DIR_CONTROL_FLAG_UP)
                                {
                                    // The jump key's edge (ADR physics/0009 section 1): the update in which the key goes from up to down. AddNewMovement asks for a climb at the edge and for nothing else.
                                    // An autopilot of a script's llMoveToTarget still under way is read here, before this update's key ends it.
                                    m_jumpKeyEdge = true;
                                    m_jumpKeyEdgeWhileScriptMoved = m_moveToPositionInProgress;
                                }

                                m_movementflag += (uint)DCF & PrimaryMovements;   // This is an abomination.
                                update_movementflag = true;

                                // The viewers do not send up or down nudges.
                                if ((DCF & Dir_ControlFlags.DIR_CONTROL_FLAG_FORWARD_NUDGE) != 0 ||
                                    (DCF & Dir_ControlFlags.DIR_CONTROL_FLAG_REVERSE_NUDGE) != 0 ||
                                    (DCF & Dir_ControlFlags.DIR_CONTROL_FLAG_DOWN_NUDGE) != 0 ||
                                    (DCF & Dir_ControlFlags.DIR_CONTROL_FLAG_LEFT_NUDGE) != 0 ||
                                    (DCF & Dir_ControlFlags.DIR_CONTROL_FLAG_RIGHT_NUDGE) != 0
                                   )
                                {
                                    //when we start a nudge, we let it run for a period of time and then cancel the force
                                    _nudgeStart = (uint)Environment.TickCount;
                                    if ((DCF & Dir_ControlFlags.DIR_CONTROL_FLAG_LEFT_NUDGE) != 0 ||
                                        (DCF & Dir_ControlFlags.DIR_CONTROL_FLAG_RIGHT_NUDGE) != 0)
                                        _nudgeDuration = NUDGE_DURATION_LR;
                                    else
                                        _nudgeDuration = NUDGE_DURATION_AT;

                                    nudgeStarted = true;
                                }
                                else
                                {
                                    if (!nudgeStarted) _nudgeStart = 0;
                                }

                                // The jump key's take-off is AddNewMovement's (GaitTarget asks for it, the character's Jump gives it): sqrt(2 g x 0.5 L), a rise of half the hip height. An older 8 m/s impulse was added here
                                // too, ahead of it, and made the jump about 3 m (ADR physics/0007 item 8).
                            }
                        }
                        else
                        {
                            if ((m_movementflag & (uint) DCF) != 0)
                            {
                                m_movementflag -= (uint) DCF & PrimaryMovements;  // This is an abomination.
                                update_movementflag = true;
                                if (!nudgeStarted) _nudgeStart = 0;
                            }
                            else
                            {
                                bAllowUpdateMoveToPosition = true;
                            }
                        }
                    }

                    if ((flags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_STOP) != 0)
                        StopAutoWalk("the stop control", false);

                    if (!DCFlagKeyPressed)
                    {
                        // A click-to-walk under way: the viewer's update holds no key, so the walk's control is added, as the held key it stands in for.
                        Vector3 walkControl = AutoWalkControl(bodyRotation);
                        if (walkControl != Vector3.Zero)
                        {
                            agent_control_v3 += walkControl;
                            m_movementflag |= (uint)Dir_ControlFlags.DIR_CONTROL_FLAG_FORWARD;
                            update_movementflag = true;
                        }
                    }

                    //Paupaw:Do Proper PID for Autopilot here
                    if (bResetMoveToPosition)
                    {
                        m_moveToPositionTarget = Vector3.Zero;
                        m_moveToPositionInProgress = false;
                        update_movementflag = true;
                        bAllowUpdateMoveToPosition = false;
                    }

                    if (bAllowUpdateMoveToPosition && m_moveToPositionInProgress)
                    {
                        //Check the error term of the current position in relation to the target position
                        if (IsAtTarget(m_moveToPositionTarget))
                        {
                            // we are close enough to the target
                            m_moveToPositionTarget = Vector3.Zero;
                            m_moveToPositionInProgress = false;
                            update_movementflag = true;
                        }
                        else
                        {
                            try
                            {
                                // move avatar in 3D at one meter/second towards target, in avatar coordinate frame.
                                // This movement vector gets added to the velocity through AddNewMovement().
                                // Theoretically we might need a more complex PID approach here if other 
                                // unknown forces are acting on the avatar and we need to adaptively respond
                                // to such forces, but the following simple approach seems to works fine.
                                Vector3 LocalVectorToTarget =
                                    ToHeadingFrame(m_moveToPositionTarget - AbsolutePosition, HeadingOf(bodyRotation)); // vector from cur. pos to target in global coords, turned to the avatar's heading frame (the vertical part is the world's)
                                LocalVectorToTarget = Vector3.Normalize(LocalVectorToTarget);
                                agent_control_v3 += LocalVectorToTarget;

                                Vector3 movementPush = (m_moveToPositionTarget - AbsolutePosition);
                                movementPush = Vector3.Normalize(movementPush);
                                movementPush = movementPush.WithZ(movementPush.Z * physActor.Mass);
                                if (physActor.IsColliding)
                                    movementPush = movementPush.WithZ(movementPush.Z * FLY_LAUNCH_FORCE);
                                physActor.AddForce(movementPush, ForceType.GlobalLinearImpulse);

                                // update avatar movement flags. the avatar coordinate system is as follows:
                                //
                                //                        +X (forward)
                                //
                                //                        ^
                                //                        |
                                //                        |
                                //                        |
                                //                        |
                                //     (left) +Y <--------o--------> -Y
                                //                       avatar
                                //                        |
                                //                        |
                                //                        |
                                //                        |
                                //                        v
                                //                        -X
                                //

                                // based on the above avatar coordinate system, classify the movement into 
                                // one of left/right/back/forward.
                                if (LocalVectorToTarget.Y > 0)//MoveLeft
                                {
                                    m_movementflag += (uint)Dir_ControlFlags.DIR_CONTROL_FLAG_LEFT;
                                    update_movementflag = true;
                                }
                                else if (LocalVectorToTarget.Y < 0) //MoveRight
                                {
                                    m_movementflag += (uint)Dir_ControlFlags.DIR_CONTROL_FLAG_RIGHT;
                                    update_movementflag = true;
                                }
                                if (LocalVectorToTarget.X < 0) //MoveBack
                                {
                                    m_movementflag += (uint)Dir_ControlFlags.DIR_CONTROL_FLAG_BACK;
                                    update_movementflag = true;
                                }
                                else if (LocalVectorToTarget.X > 0) //Move Forward
                                {
                                    m_movementflag += (uint)Dir_ControlFlags.DIR_CONTROL_FLAG_FORWARD;
                                    update_movementflag = true;
                                }
                                if (LocalVectorToTarget.Z > 0) //Up
                                {
                                    // Don't set these flags for up - doing so will make the avatar
                                    // keep trying to jump even if walking along level ground.
                                    // m_movementflag += (uint)Dir_ControlFlags.DIR_CONTROL_FLAG_UP;
                                    update_movementflag = true;
                                }
                                else if (LocalVectorToTarget.Z < 0) //Down
                                {
                                    // Don't set these flags for down - doing so will make the avatar crouch.
                                    // m_movementflag += (uint)Dir_ControlFlags.DIR_CONTROL_FLAG_DOWN;
                                    update_movementflag = true;
                                }
                            }
                            catch (Exception)
                            {

                                //Avoid system crash, can be slower but...
                            }

                        }
                    }

                    // Determine whether the user has said to stop and the agent is not sitting.
                    physActor.SetAirBrakes = (m_AgentControlFlags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_STOP) != 0 && !IsInTransitOnPrim && !m_moveToPositionInProgress;

                }
                
                // A flight ends when the viewer's fly control goes (ADR physics/0008 item 8: the viewer lands by its own rule, the down key held near what is under it): the region has no landing of its
                // own. It used to play Landing, with a full update, at every update with the down key and the ground under the avatar while the viewer still flew (owner card 37, finding 67).

                if (m_newPhysActorNeedsUpdate && physActor != null)
                    update_movementflag = true;

                if (!m_sittingGround && (update_movementflag || (update_rotation && DCFlagKeyPressed)))
                {
                    // Owner card 38: the one place the viewer's pitch steers a movement is a flight in mouselook, by the keys the viewer sent (DCFlagKeyPressed: an autopilot's control is in the heading frame and stays so).
                    // The flag is the viewer's own mouselook control of this update, so a viewer that left mouselook is level from its next update.
                    AddNewMovement(agent_control_v3, bodyRotation, m_mouseLook && DCFlagKeyPressed);

                    if (update_movementflag)
                        UpdateMovementAnimations();

                    if (physActor != null)
                        m_newPhysActorNeedsUpdate = false;
                }
                else if (update_rotation)
                {
                    //avatar is spinning with no other changes
//                    m_log.WarnFormat("[SP]: HandleAgentUpdate: Sending terse update vel={0}",this.Velocity);
                    SendTerseUpdateToAllClients();
                }

                // an edge no movement call took (the avatar sits on the ground, say) is gone with this update
                m_jumpKeyEdge = false;
                m_jumpKeyEdgeWhileScriptMoved = false;
            }

            m_scene.EventManager.TriggerOnClientMovement(this);

            m_scene.StatsReporter.AddAgentTime(Environment.TickCount - m_perfMonMS);
        }

        #region Click-to-walk

        /// <summary>Whether a click-to-walk is under way: <c>AGENT_AUTOPILOT</c> of <c>llGetAgentInfo</c>.</summary>
        public bool AutoWalkActive
        {
            get { lock (m_autoWalkLock) return m_autoWalk != null; }
        }

        /// <summary>The seconds of a steady clock the walk's rules are measured on.</summary>
        private static double AutoWalkNow()
        {
            return System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
        }

        /// <summary>
        /// The viewer's "Go here" (and an automated client's AutoPilot call): the <c>autopilot</c> generic message, three decimal strings with the target's global position. The avatar walks (runs when always-run is on, flies
        /// when it is flying) in a straight line to the target and stops within <see cref="AutoWalk.ArrivalTolerance"/> of it, or sooner by one of the rules of <see cref="AutoWalk"/> and <see cref="StopAutoWalk"/>. There is no
        /// path-finding: a wall in the way stops the avatar in front of it. An agent can only walk itself: the message is taken only from this avatar's own client. A flood of messages is cut off (<see cref="AutoWalkRequestsPerWindow"/> in
        /// <see cref="AutoWalkRequestWindow"/>), and a request that cannot be a place in or beside this region is ignored with one debug line.
        /// </summary>
        public void HandleAutopilotMessage(object sender, string method, List<string> args)
        {
            if (!ReferenceEquals(sender, m_controllingClient))
            {
                m_log.DebugFormat("[AUTOWALK]: {0}: ignored an autopilot request that did not come from the avatar's own client", UUID);
                return;
            }

            if (m_isChildAgent || IsInTransit)
            {
                m_log.DebugFormat("[AUTOWALK]: {0}: ignored an autopilot request from a child agent or one in transit", UUID);
                return;
            }

            if (!m_autoWalkRequests.TryTake(UUID, AutoWalkRequestsPerWindow))
            {
                m_log.DebugFormat("[AUTOWALK]: {0}: ignored an autopilot request: more than {1} in {2} s", UUID, AutoWalkRequestsPerWindow, AutoWalkRequestWindow.TotalSeconds);
                return;
            }

            Utils.LongToUInts(Scene.RegionInfo.RegionHandle, out uint regionX, out uint regionY);
            if (!AutoWalk.TryParse(args, regionX, regionY, out Vector3 target, out string refusal))
            {
                m_log.DebugFormat("[AUTOWALK]: {0}: ignored an autopilot request: {1}", UUID, refusal);
                return;
            }

            JoltCharacter physActor = PhysicsActor;
            if (physActor == null || m_posInfo.Parent != null || m_sittingGround || !m_allowMovement)
            {
                m_log.DebugFormat("[AUTOWALK]: {0}: ignored an autopilot request: the avatar is sitting or cannot move", UUID);
                return;
            }

            StopMoveToTarget();   // a script's llMoveToTarget on an attachment is replaced by the walk
            AutoWalk walk = new AutoWalk(AbsolutePosition, target, AutoWalkNow());
            lock (m_autoWalkLock)
            {
                m_autoWalk = walk;   // a walk under way is replaced
                m_autoWalkDirection = Vector3.Zero;
            }
            m_log.DebugFormat(System.Globalization.CultureInfo.InvariantCulture, "[AUTOWALK]: {0} walks to <{1:0.0}, {2:0.0}, {3:0.0}>", UUID, target.X, target.Y, target.Z);
            UpdateAutoWalk();
        }

        /// <summary>
        /// Ends a click-to-walk, if there is one. <paramref name="halt"/> is whether the avatar is also stopped (as when a held key is let go) and not left to whatever ends the walk, a movement key of the owner's, a sit
        /// or a crossing, to set the movement itself.
        /// </summary>
        private void StopAutoWalk(string reason, bool halt)
        {
            lock (m_autoWalkLock)
            {
                if (m_autoWalk == null)
                    return;
                m_autoWalk = null;
                m_autoWalkDirection = Vector3.Zero;
            }

            m_log.DebugFormat("[AUTOWALK]: {0}: ended: {1}", UUID, reason);

            if (halt && PhysicsActor != null)
            {
                m_movementflag &= ~PrimaryMovements;
                AddNewMovement(Vector3.Zero, m_bodyRot);
                UpdateMovementAnimations();
                SendTerseUpdateToAllClients();
            }
        }

        /// <summary>
        /// One frame of a click-to-walk: checks what ends it, and otherwise applies the direction to the target the way a held movement key does (<see cref="AddNewMovement"/>: same speed, physics and animations).
        /// </summary>
        private void UpdateAutoWalk()
        {
            AutoWalk walk;
            lock (m_autoWalkLock)
                walk = m_autoWalk;
            if (walk == null)
                return;

            JoltCharacter physActor = PhysicsActor;
            if (m_isChildAgent || IsInTransit || physActor == null || m_posInfo.Parent != null || m_sittingGround || !m_allowMovement)
            {
                StopAutoWalk("the avatar crossed, sat, left or cannot move", false);
                return;
            }

            AutoWalkStep step = walk.Step(AbsolutePosition, AutoWalkNow(), physActor.Flying);
            if (step.Outcome != AutoWalkOutcome.Walking)
            {
                StopAutoWalk(step.Outcome.ToString(), true);
                return;
            }

            lock (m_autoWalkLock)
            {
                if (m_autoWalk != walk)
                    return;   // replaced or ended on another thread meanwhile
                m_autoWalkDirection = step.Direction;
            }

            ApplyAutoWalk(m_bodyRot);
        }

        /// <summary>
        /// The control a click-to-walk gives this frame, as the vector in the avatar's own frame that a held key would give (zero when there is no walk): <see cref="HandleAgentUpdate"/> adds it when the viewer's
        /// update holds no key, so the viewer's idle updates do not undo the walk; the avatar keeps the facing its viewer gave it and walks sideways or backwards to the target if it must.
        /// </summary>
        private Vector3 AutoWalkControl(Quaternion bodyRotation)
        {
            Vector3 direction;
            lock (m_autoWalkLock)
            {
                if (m_autoWalk == null)
                    return Vector3.Zero;
                direction = m_autoWalkDirection;
            }
            if (direction == Vector3.Zero)
                return Vector3.Zero;
            return ToHeadingFrame(direction, HeadingOf(bodyRotation));
        }

        private void ApplyAutoWalk(Quaternion bodyRotation)
        {
            Vector3 control = AutoWalkControl(bodyRotation);
            if (control == Vector3.Zero)
                return;

            uint before = m_movementflag;
            m_movementflag = (m_movementflag & ~PrimaryMovements) | (uint)Dir_ControlFlags.DIR_CONTROL_FLAG_FORWARD;
            AddNewMovement(control, bodyRotation);
            if (before != m_movementflag)
                UpdateMovementAnimations();
        }

        #endregion

        public void DoMoveToPosition(Object sender, string method, List<String> args)
        {
            if (m_isChildAgent)
            {
                m_log.Info("[SCENE PRESENCE]: DoMoveToPosition: Request from child agent ignored - " + this.UUID.ToString());
                return;
            }
            try
            {
                float locx = 0f;
                float locy = 0f;
                float locz = 0f;
                uint regionX = 0;
                uint regionY = 0;
                try
                {
                    Utils.LongToUInts(Scene.RegionInfo.RegionHandle, out regionX, out regionY);
                    locx = Convert.ToSingle(args[0]) - (float)regionX;
                    locy = Convert.ToSingle(args[1]) - (float)regionY;
                    locz = Convert.ToSingle(args[2]);
                }
                catch (InvalidCastException)
                {
                    m_log.Error("[SCENE PRESENCE]: Invalid autopilot request");
                    return;
                }
                m_moveToPositionInProgress = true;
                m_moveToPositionTarget = new Vector3(locx, locy, locz);
            }
            catch (Exception ex)
            {
                //Why did I get this error?
                m_log.Error("[SCENE PRESENCE]: DoMoveToPosition" + ex);
            }
        }

        public void StopMoveToTarget()
        {
            m_moveToPositionInProgress = false;
            m_moveToPositionTarget = Vector3.Zero;
        }

        public event StandUpDelegate OnMustReleaseControls;
        public delegate void StandUpDelegate(ScenePresence presence, SceneObjectPart part, TaskInventoryItem item, bool silent);
        // Called on user Stand Up or on ForceReleaseControls
        public void TriggerOnReleaseControls(ScenePresence presence, SceneObjectPart part, TaskInventoryItem item, bool silent)
        {
            StandUpDelegate handlerReleaseControls = OnMustReleaseControls;
            if (handlerReleaseControls != null)
            {
                handlerReleaseControls(this, part, item, silent);
            }
        }

        /// <summary>
        /// Raised when what the acceptance of a crossing registered is taken back (<see cref="UndoHeld"/>, a cancel of a held ride): a script that took this avatar's controls lets go of them <b>without</b> giving up the permission it
        /// holds or the controls it recorded in its state, so that the script is as the crossing left it and a later arrival of the same ride takes them again, as it does in 10.0.x (ADR 0047 point 7). A stand is
        /// <see cref="OnMustReleaseControls"/>, which gives them up for good.
        /// </summary>
        public event StandUpDelegate OnMustWithdrawControls;

        public void TriggerOnWithdrawControls(ScenePresence presence, SceneObjectPart part, TaskInventoryItem item, bool silent)
        {
            StandUpDelegate handler = OnMustWithdrawControls;
            if (handler != null)
                handler(this, part, item, silent);
        }

        private void DumpDebug(string where, string fromCrossing)
        {
            if (Scene.DebugCrossingsLevel == 0)
                return;

            int threadId = Thread.CurrentThread.ManagedThreadId;
            PositionInfo posInfo = this.GetPosInfo();
            SceneObjectPart part = posInfo.Parent;
            if (part == null)
                m_log.InfoFormat("[SCENE PRESENCE]: Thread {0} from {1} in {2} fromCrossing={3} child={4} phys={5} InTransit={6} group: null Pos={7}",
                        threadId.ToString(), where, m_scene.RegionInfo.RegionName, fromCrossing, IsChildAgent.ToString(), (PhysicsActor != null).ToString(), IsInTransit, posInfo.Position.ToString());
            else
                m_log.InfoFormat("[SCENE PRESENCE]: Thread {0} from {1} in {2} fromCrossing={3} child={4} phys={5} m_pos={6} m_parentPos={7} parentID={8} InTransit={9} grpIsInTransit={10} grpDel={11} Cam={12}",
                        threadId.ToString(), where, m_scene.RegionInfo.RegionName, fromCrossing, IsChildAgent.ToString(), (PhysicsActor != null).ToString(), posInfo.Position.ToString(), part.UUID.ToString(), IsInTransit,
                        part.ParentGroup.InTransit.ToString(), part.ParentGroup.IsDeleted.ToString(), part.AbsolutePosition.ToString(), part.GetCameraAtOffset().ToString());
        }

        /// <summary>
        /// Takes from the scripts of <paramref name="group"/> what this avatar's seat or worn object granted them without a dialog (<see cref="TaskInventoryItem.AutomaticPermissionsEndedByLeaving"/>): the avatar stood
        /// up from the object, or the object it wore was dropped to the ground. What the avatar granted in the viewer's dialog, and <c>PERMISSION_TRIGGER_ANIMATION</c>, stay. A script is not told (as for a viewer's revoke,
        /// <see cref="Scene.RevokeAnimationPermissions"/>), and the controller module stops sending it events when it finds the item no longer holds the permission.
        /// </summary>
        internal void RevokeAutomaticPermissionsOf(SceneObjectGroup group)
        {
            RevokeAutomaticPermissionsOf(group, false);
        }

        /// <param name="letGoOfControls">The scripts that hold <c>PERMISSION_TAKE_CONTROLS</c> from the seat or the wearing let go of the avatar's controls first (a worn object dropped to the ground goes on running; a stand does this for every script already).</param>
        internal void RevokeAutomaticPermissionsOf(SceneObjectGroup group, bool letGoOfControls)
        {
            if (letGoOfControls)
            {
                foreach (SceneObjectPart prim in group.GetParts())
                {
                    List<TaskInventoryItem> taking;
                    lock (prim.TaskInventory)
                    {
                        taking = prim.TaskInventory.Values.Where(i => i.PermsGranter == UUID && (i.PermsMask & 0x4 & ~i.DialogGrantedMask) != 0).ToList();
                    }
                    foreach (TaskInventoryItem item in taking)
                        TriggerOnReleaseControls(this, prim, item, false);
                }
            }

            foreach (SceneObjectPart prim in group.GetParts())
            {
                bool taken = false;
                lock (prim.TaskInventory)
                {
                    foreach (TaskInventoryItem item in prim.TaskInventory.Values)
                    {
                        if (item.RevokeAutomaticPermissions(UUID) != 0)
                            taken = true;
                    }
                }

                if (taken)
                {
                    prim.Inventory.ForceInventoryPersistence();
                    group.HasGroupChanged = true;
                }
            }
        }

        /// <summary>
        /// Perform the logic necessary to stand the client up.  This method also executes
        /// the stand animation.
        /// </summary>
        public void StandUp(bool fromCrossing, bool recheckGroupForAutoreturn)
        {
            StandUp(fromCrossing, recheckGroupForAutoreturn, null);
        }

        /// <param name="departedSeat">
        /// The seat when the vehicle it belongs to has left this region (it is no longer in the scene to be found): a held avatar that stayed behind when its vehicle crossed stands where the seat was (ADR 0048 point 8), and
        /// the vehicle's scripts and its parcel are not told, as the vehicle is not here.
        /// </param>
        internal void StandUp(bool fromCrossing, bool recheckGroupForAutoreturn, SceneObjectPart departedSeat)
        {
            SceneObjectPart part = null;
            float partTop = 0.0f;
            //bool clearTransit = false;
            bool clearCam = false;

            //standing from ground?
            if (m_sittingGround)
            {
                SetSittingGround(false);
                TrySetMovementAnimation("STAND");
                return;
            }

            lock (m_scene.SyncRoot)
            {
                DumpDebug("StandUp", fromCrossing.ToString());

                PositionInfo info = GetPosInfo();

                if (info.Parent != null)
                {
                    if (m_requestedSitTargetUUID != UUID.Zero)
                        part = Scene.GetSceneObjectPart(m_requestedSitTargetUUID);  // stand from sit target
                    else
                        part = info.Parent;     // stand from prim without sit target
                    if (part == null)
                        part = departedSeat;

                    if (part == null)
                    {
                        m_log.ErrorFormat("[SCENE PRESENCE]: StandUp for {0} with parentID={1} NOT FOUND in scene. Recovering position.", this.Name, (info.Parent == null) ? 0 : info.Parent.LocalId);
                        // Recover, by emulating a default sit, for the code below.
                        info.Position = m_sitTargetCorrectionPrimSpaceOffset + m_LastRegionPosition;
                    }
                    else
                    {
                        // Need to release controls from all scripts on ALL prim in this object where the target user is this one.
                        var parts = part.ParentGroup.GetParts();
                        foreach (SceneObjectPart prim in parts)
                        {
                            TaskInventoryDictionary taskIDict = prim.TaskInventory;
                            if (taskIDict != null)
                            {
                                lock (taskIDict)
                                {
                                    foreach (UUID taskID in taskIDict.Keys)
                                    {
                                        TaskInventoryItem item = taskIDict[taskID];
                                        bool silent = IsChildAgent || fromCrossing; // never send the controls updates to child agents on a stand
                                        this.TriggerOnReleaseControls(this, prim, item, silent); // handler checks first param for match
                                    }
                                }

                            }
                        }

                        // What the seat granted the object's scripts without a dialog ends with the seat (the owner's decision of 2026-12-08); a stand for a crossing is not the end of the ride, and the
                        // vehicle that left is not here to take anything from.
                        if (!fromCrossing && departedSeat == null)
                            RevokeAutomaticPermissionsOf(part.ParentGroup);

                        // This avatar is no longer seated.
                        part.RemoveSeatedAvatar(this, !fromCrossing && departedSeat == null);
                        m_avatarMovesWithPart = true;  // reset SP to legacy mode, not avatar-as-a-prim

                        if (!fromCrossing)
                            clearCam = true;

                        if (IsChildAgent)
                            return; // cleanup complete

                        if (part.ParentGroup.InTransit && (!fromCrossing) && ControllingClient.IsActive)
                        {
                            m_log.Warn("[SCENE PRESENCE]: StandUp called during transit! Ignored.");
                            return;
                        }

                        /*
                        clearTransit = true;
                        part.ParentGroup.StartTransit();
                        */

                        // if not phantom, adjust for the height of the prim to stand up on top of it
                        JoltPrim physActor = part.PhysActor;
                        if (physActor != null)
                        {
                            Vector3 bbox = part.BoundingBox.Size * part.RotationOffset;
                            partTop = part.BoundingBox.Center.Z + Math.Abs(bbox.Z) / 2.0f;
                        }

                        if (departedSeat == null)
                            m_scene.InspectForAutoReturn(part.ParentGroup);
                    }

                    m_requestedSitTargetID = 0;
                    m_requestedSitTargetUUID = UUID.Zero;
                    ClearSeatMark();

                    if (fromCrossing)
                    {
                        Velocity = Vector3.Zero;
                        info.Parent = null;
                        m_posInfo.Set(info);

                        // This is all we do when standing up from a prim so it can be removed from a scene for a crossing.
                        /*if (clearTransit)
                            part.ParentGroup.EndTransit();
                         */
                    }
                    else
                    {
                        Quaternion targetRot = this.Rotation;
                        if (part != null)
                        {
                            if ((part.StandTargetPos != Vector3.Zero) || (part.StandTargetRot != Quaternion.Identity))
                            {
                                // Stand target defined
                                Quaternion partRot = part.GetWorldRotation();
                                info.Position = part.AbsolutePosition + (part.StandTargetPos * partRot);
                                targetRot = partRot * part.StandTargetRot;
                            }
                            else
                            {
                                Vector3 partPos = part.GetWorldPosition();

                                SitTargetInfo sitInfo = part.ParentGroup.SitTargetForPart(part.UUID);

                                // Otherwise, we have a lot to do, it's a real stand up operation.
                                // if there is a part with a sit target

                                if (sitInfo.IsActive)
                                {   // prim not found, or has a sit target (just use that offset)
                                    info.Position = AbsolutePosition;   // don't change it from where we are now, but update with the current absolute position
                                }
                                else
                                {   // no prim, or prim does not have a sit target beyond the teleporter threshold
                                    Vector3 newpos;
                                    if (partTop != 0.0f)
                                    {
                                        // Let's position the avatar on top of the prim they were on.
                                        newpos = info.Position + partPos;   // original position but...
                                        newpos = newpos.WithZ(partTop);             // but on the top of it
                                    }
                                    else
                                    {
                                        // Can't find the prim they were on so put them back where they
                                        // were with the sit target on the poseball set with the offset.
                                        newpos = partPos - (info.Position - m_sitTargetCorrectionPrimSpaceOffset);
                                    }

                                    // And let's assume that the sit pos is roughly at vertical center of the avatar, and that when standing,
                                    // we should add roughtly half the height of the avatar to put their feet at the target location, not their center.
                                    newpos = newpos.WithZ(newpos.Z + ((m_avHeight / 2.0f)));

                                    // now finally update it
                                    info.Position = newpos;
                                }
                            }
                        }

                        // Now finally update the actual SP position
                        info.Parent = null;
                        m_posInfo.Set(info);
                        this.Rotation = targetRot;
                        bool needsSetHeight = true;
                        if (PhysicsActor == null)
                        {
                            needsSetHeight = false;
                            // be careful, do not call this when fromCrossing is true
                            AddToPhysicalScene(false);
                        }

                        /*if (clearTransit && (part != null))
                            part.ParentGroup.EndTransit();*/

                        SceneView.SendFullUpdateToAllClients();
                        if (clearCam)
                            ControllingClient.SendClearFollowCamProperties(part.ParentGroup.UUID);

                        if (needsSetHeight && m_avHeight > 0)
                        {
                            SetHeight(m_avHeight);
                        }

                        m_animPersistUntil = 0;    // abort any timed animation
                        TrySetMovementAnimation("STAND");
                    }
                }
            }
        }

        /// <summary>What a seating decided, for the sends that follow it outside the lock: the part sat on and what the viewer is told of it.</summary>
        private sealed class SitSeating
        {
            public SceneObjectPart Part;
            public UUID ParentID;
            public Vector3 Position;
            public Quaternion Rotation;
            public Vector3 CameraAtOffset;
            public Vector3 CameraEyeOffset;
            public bool ForceMouselook;
        }

        private void SendSitResponse(IClientAPI remoteClient, UUID targetID, Vector3 offset, bool byScript = false)
        {
            SitSeating seating = SeatOnTarget(remoteClient, targetID, byScript);
            if (seating != null)
                SendSeating(remoteClient, seating);
        }

        /// <summary>
        /// The first half of a sit response, under the scene lock: the target's part is found, the avatar is put on it (the physics character removed, the position, the part's seated avatars) and <b>the seating's
        /// mark is set</b>: seated by a script when <paramref name="byScript"/>, else not, and the seat has not yet told the avatar that it holds it. Null when no seat could be found (the avatar is told). A seating
        /// of any other kind than a script's thus never carries the mark of an earlier one. Nothing is sent to a viewer here: <see cref="SendSeating"/> does that, and a caller that holds the lock for more than this
        /// (<see cref="SitByScript"/>) sends after it lets go.
        /// </summary>
        private SitSeating SeatOnTarget(IClientAPI remoteClient, UUID targetID, bool byScript)
        {
            // The viewer requires parent ID, position and rotation to be relative to the root prim.
            // Internally, we will continue to track parentID, offset and m_bodyRot relative to the child prim.
            // The following three variables with a 'v' prefix refer to the viewer-centric model.
            UUID vParentID;     // parentID to send to viewer, always the root prim
            Vector3 vPos;       // viewer position of avatar relative to root prim
            Quaternion vRot;    // viewer rotation of avatar relative to root prim

            // We'll use the next two to update the internal avatar position and rotation.
            Vector3 avSitPos;
            Quaternion avSitRot;

            Vector3 cameraEyeOffset = Vector3.Zero;
            Vector3 cameraAtOffset = Vector3.Zero;
            bool forceMouselook = false;

            DumpDebug("SendSitResponse", "n/a");
            SceneObjectPart part = null;
            lock (m_scene.SyncRoot)
            {
                part = FindNextAvailableSitTarget(targetID, byScript, out _);
                if (part == null)
                {
                    m_log.Error("[SCENE PRESENCE]: SendSitResponse could not find part " + targetID.ToString());
                    remoteClient.SendAgentAlertMessage("Could not sit - seat could not be found in region.", false);
                    return null;
                }

                SitTargetInfo sitInfo = part.ParentGroup.SitTargetForPart(part.UUID);

                // First, remove the PhysicsActor since we're going to be sitting, so that physics doesn't interfere while we're doing this update.
                if (PhysicsActor != null)
                {
                    RemoveFromPhysicalScene();
                }

                // Determine position to sit at based on scene geometry; don't trust offset from client
                // see http://wiki.secondlife.com/wiki/User:Andrew_Linden/Office_Hours/2007_11_06 for details on how LL does it

                // The viewer requires parent ID, position and rotation to be relative to the root prim.
                // Internally, we will continue to track parentID, offset and m_bodyRot relative to the child prim.
                // The following three variables with a 'v' prefix refer to the viewer-centric model.
                SceneObjectPart rootPart = part.ParentGroup.RootPart;
                vParentID = rootPart.UUID;         // parentID to send to viewer, always the root prim
                vPos = Vector3.Zero;            // viewer position of avatar relative to root prim
                vRot = m_sitTargetCorrectionMode == SitTargetCorrectionMode.SecondLife ? rootPart.RotationOffset : Quaternion.Identity;  // viewer rotation of avatar relative to root prim
                avSitPos = Vector3.Zero;
                avSitRot = rootPart.RotationOffset;

                if (part != rootPart)
                {
                    vRot *= part.RotationOffset;
                    avSitRot *= part.RotationOffset;
                }

                if (m_sitTargetCorrectionMode == SitTargetCorrectionMode.Legacy)
                {
                    // Viewer seems to draw the avatar based on the hip position.
                    // If you don't include HipOffset (which is raising the avatar 
                    // since it's normally negative), then the viewer will draw 
                    // the avatar walking with toes underground/inside prim.
                    // Full updates were missing this, so a rebake would reproduce it.
                    // This adjustment gives the viewer the position it expects.
                    vPos = vPos.WithZ(vPos.Z - m_appearance.HipOffset);
                }

                if (sitInfo.IsActive)
                {
                    avSitPos += sitInfo.Offset + m_sitTargetCorrectionPrimSpaceOffset + m_sitTargetCorrectionAgentSpaceOffset * sitInfo.Rotation;
                    avSitRot *= sitInfo.Rotation;
                    if (m_sitTargetCorrectionMode == SitTargetCorrectionMode.SecondLife)
                    {
                        vPos += sitInfo.Offset + m_sitTargetCorrectionPrimSpaceOffset + m_sitTargetCorrectionAgentSpaceOffset * sitInfo.Rotation;
                    }
                    vRot *= sitInfo.Rotation;
                }
                else
                {
                    // Make up a desired facing, relative to the child prim seated on.
                    // We'll use the prim rotation for now.
//                    avSitPos += Vector3.Zero;         // could put the avatar on top of the prim
//                    avSitRot *= Quaternion.Identity;  // could face the avatar to the side clicked on
//                    vRot *= Quaternion.Identity;  // could face the avatar to the side clicked on
                }

#if false
                // I believe this is correct for root-relative storage but not for now, 
                // while we want to maintain it relative to the parentID pointing at child prim.
                avSitPos += part.OffsetPosition;
                if (part == rootPart)
                    avSitPos *= rootPart.RotationOffset;
#endif
                // The only thing left to make avSitPos completely absolute would be to add rootPart.AbsolutePosition
                // but SetAgentPositionInfo takes that as a parameter.

                lock (m_posInfo)
                {
                    // Update these together
                    SetAgentPositionInfo(null, true, avSitPos, part, part.AbsolutePosition, Vector3.Zero);
                    // now update the part to reflect the new avatar
                    part.AddSeatedAvatar(this, true);
                    // Now update the SP.Rotation with the sit rotation
                    // m_bodyRot also needs the root rotation
                    m_bodyRot = avSitRot;
                }

                cameraAtOffset = part.GetCameraAtOffset();
                cameraEyeOffset = part.GetCameraEyeOffset();
                forceMouselook = part.GetForceMouselook();

                m_requestedSitTargetUUID = part.UUID;
                m_requestedSitTargetID = part.LocalId;

                // The mark belongs to this seating and is set with it (ADR scripting/0008 point 5): a seating of the avatar's own request never holds what an earlier one marked.
                m_seatedByScript = byScript;
                m_seatHoldTold = false;

                return new SitSeating { Part = part, ParentID = vParentID, Position = vPos, Rotation = vRot, CameraAtOffset = cameraAtOffset, CameraEyeOffset = cameraEyeOffset, ForceMouselook = forceMouselook };
            }
        }

        /// <summary>The second half of a sit response, outside the scene lock: the sit animation and the sends to the viewer and the other viewers.</summary>
        private void SendSeating(IClientAPI remoteClient, SitSeating seating)
        {
            // This calls HandleAgentSit twice, once from here, and the client calls
            // HandleAgentSit itself after it gets to the location
            // It doesn't get to the location until we've moved them there though
            // which happens in HandleAgentSit :P

            //we're sitting on a prim, so definitely not on the ground anymore
            //this should've been cleared by a previous sit request, but setting here is safe
            SetSittingGround(false);

            HandleAgentSit(remoteClient, UUID);
            ControllingClient.SendSitResponse(seating.ParentID, seating.Position, seating.Rotation, false, seating.CameraAtOffset, seating.CameraEyeOffset, seating.ForceMouselook);
            SceneView.SendFullUpdateToAllClients();
            seating.Part.ParentGroup.ScheduleGroupForFullUpdate(PrimUpdateFlags.ForcedFullUpdate);//Tell all avatars about this object, as otherwise avatars will show up at <0,0,0> on the radar if they have not seen this object before (culling)
        }

        public void HandleAgentRequestSit(IClientAPI remoteClient, UUID agentID, UUID targetID, Vector3 offset)
        {
            if (IsChildAgent)
            {
                remoteClient.SendAgentAlertMessage("Cannot sit on an object in a different region.", false);
                return;
            }

            // A seat that holds this avatar, and an object whose free targets are all scripted-only, refuse a sit before the avatar is touched (ADR scripting/0008 point 5).
            if (SitRequestRefused(targetID))
                return;

            StandUp(false, true);

            //SceneObjectPart part = m_scene.GetSceneObjectPart(targetID);
            SceneObjectPart part = FindNextAvailableSitTarget(targetID);
            if (part == null)
            {
                m_log.Warn("[SCENE PRESENCE]: Sit requested on unknown object: " + targetID.ToString());
                return;
            }

            if (part.RegionHandle != remoteClient.Scene.RegionInfo.RegionHandle)
            {
                //m_log.InfoFormat("[SCENE PRESENCE]: Viewer requested a sit to the wrong region server: {0} {1}", remoteClient.Name, remoteClient.AgentId);
                remoteClient.SendAgentAlertMessage("Cannot sit on an object in a different region.", false);
                return;
            }

            m_nextSitAnimation = "SIT";

            if (!String.IsNullOrEmpty(part.SitAnimation))
            {
                m_nextSitAnimation = part.SitAnimation;
            }
            m_requestedSitTargetID = part.LocalId;
            m_requestedSitTargetUUID = part.UUID;
            //m_requestedSitOffset = offset;

            SendSitResponse(remoteClient, targetID, offset);
        }
        
        public void HandleAgentRequestSit(IClientAPI remoteClient, UUID agentID, UUID targetID, Vector3 offset, string sitAnimation)
        {
//            m_log.InfoFormat("[SCENE PRESENCE]: HandleAgentRequestSit agent {0} at {1} requesing sit at {2} ", agentID.ToString(), m_pos.ToString(), offset.ToString());
//            m_movementflag = 0;

            if (SitRequestRefused(targetID))
                return;

            StandUp(false, true);

            if (!String.IsNullOrEmpty(sitAnimation))
            {
                m_nextSitAnimation = sitAnimation;
            }
            else
            {
                m_nextSitAnimation = "SIT";
            }

            //SceneObjectPart part = m_scene.GetSceneObjectPart(targetID);
            SceneObjectPart part =  FindNextAvailableSitTarget(targetID);
            if (part != null)
            {
                m_requestedSitTargetID = part.LocalId;
                m_requestedSitTargetUUID = part.UUID;
                //m_requestedSitOffset = offset;
            }
            else
            {
                m_log.Warn("[SCENE PRESENCE]: Sit requested on unknown object: " + targetID);
            }
            
            SendSitResponse(remoteClient, targetID, offset);
        }

        public void HandleAgentSit(IClientAPI remoteClient, UUID agentID)
        {
            if (!String.IsNullOrEmpty(m_nextSitAnimation))
            {
                HandleAgentSit(remoteClient, agentID, m_nextSitAnimation);
            }
            else
            {
                HandleAgentSit(remoteClient, agentID, "SIT");
            }
        }

        public void HandleAgentSit(IClientAPI remoteClient, UUID agentID, string sitAnimation)
        {
            SceneObjectPart part = m_scene.GetSceneObjectPart(m_requestedSitTargetID);

            if (part == null)
            {
                m_log.Warn("[SCENE PRESENCE]: Sit requested on unknown object: " + m_requestedSitTargetID);
                return;
            }

            StopAutoWalk("a sit", false);
            // First, remove the PhysicsActor so it doesn't mess with anything that happens below
            RemoveFromPhysicalScene();
            Velocity = Vector3.Zero;
            m_animPersistUntil = 0;    // abort any timed animation
            TrySetMovementAnimation(sitAnimation);
        }

        /// <summary>
        /// Event handler for the 'Always run' setting on the client
        /// Tells the physics plugin to increase speed of movement.
        /// </summary>
        public void HandleSetAlwaysRun(IClientAPI remoteClient, bool pSetAlwaysRun)
        {
            m_setAlwaysRun = pSetAlwaysRun;
            var pa = PhysicsActor;
            if (pa != null)
            {
                pa.SetAlwaysRun = pSetAlwaysRun;
            }
        }

        // Returns String.Empty on success, otherwise an error to shout on DEBUG_CHANNEL if scripted.
        public string AddAnimation(UUID animID, UUID objectID)
        {
            if (m_isChildAgent)
                return "Could not start animation from a different region";

            if (m_animations.Add(animID, m_controllingClient.NextAnimationSequenceNumber, objectID))
                SendAnimPack();
            return String.Empty;
        }

        // Called from scripts
        // Returns String.Empty on success, otherwise an error to shout on DEBUG_CHANNEL if scripted.
        public string AddAnimation(string name, UUID objectID)
        {
            if (m_isChildAgent)
                return "Could not start animation '" + name + "' from a different region";

            UUID animID = m_controllingClient.GetDefaultAnimation(name);
            if (animID == UUID.Zero)    // this is the important return case
                return "Could not find animation '"+name+"'";

            return AddAnimation(animID, objectID);
        }

        public void RemoveAnimation(UUID animID)
        {
            if (m_isChildAgent)
                return;

            if (m_animations.Remove(animID))
                SendAnimPack();
        }

        // Called from scripts
        public void RemoveAnimation(string name)
        {
            if (m_isChildAgent)
                return;

            UUID animID = m_controllingClient.GetDefaultAnimation(name);
            if (animID == UUID.Zero)
                return;

            RemoveAnimation(animID);
        }

        public UUID[] GetAnimationArray()
        {
            UUID[] animIDs;
            int[] sequenceNums;
            UUID[] objectIDs;
            m_animations.GetArrays( out animIDs, out sequenceNums, out objectIDs);
            return animIDs;
        }

        /// <summary>
        /// A script's override of the animation the avatar plays in <paramref name="state"/> (llSetAnimationOverride, handoff brief 123 item B9): <paramref name="state"/> is read as Second Life's names, forgivingly;
        /// <paramref name="animID"/> is the animation asset, <paramref name="name"/> what the script called it (llGetAnimationOverride answers it) and <paramref name="objectID"/> the object the viewers are sent it with.
        /// The avatar plays it from now on in that state, at once if it is in it. Returns String.Empty on success, otherwise an error to shout on DEBUG_CHANNEL if scripted.
        /// </summary>
        public string SetAnimationOverride(string state, UUID animID, string name, UUID objectID)
        {
            if (m_isChildAgent)
                return "Could not override an animation from a different region";
            if (!AnimationOverrides.TryParseState(state, out string canonical))
                return "Unknown animation state '" + state + "'";
            if (animID == UUID.Zero)
                return "Could not find animation '" + name + "'";

            m_animationOverrides.Set(new AnimationOverrideEntry { State = canonical, AnimID = animID, Name = name ?? String.Empty, ObjectID = objectID });
            RefreshStateAnimation();
            return String.Empty;
        }

        /// <summary>Takes the override of <paramref name="state"/> away, or of every state for "ALL" (llResetAnimationOverride). Returns String.Empty on success, otherwise an error to shout.</summary>
        public string ResetAnimationOverride(string state)
        {
            if (m_isChildAgent)
                return "Could not reset an animation override from a different region";
            if (AnimationOverrides.IsAll(state))
                m_animationOverrides.Clear();
            else if (AnimationOverrides.TryParseState(state, out string canonical))
                m_animationOverrides.Remove(canonical);
            else
                return "Unknown animation state '" + state + "'";

            RefreshStateAnimation();
            return String.Empty;
        }

        /// <summary>The name of the animation played in <paramref name="state"/> (Second Life's spelling): the script's choice or the name of the default.</summary>
        public string GetAnimationOverrideName(string state)
        {
            AnimationOverrideEntry entry = m_animationOverrides.Get(state);
            return entry != null ? entry.Name : AnimationOverrides.DefaultName(state);
        }

        /// <summary>Plays the avatar's current state again, under the overrides as they are now, and tells the viewers; the state itself has not changed (no CHANGED_ANIMATION).</summary>
        private void RefreshStateAnimation()
        {
            if (m_isChildAgent)
                return;
            string movement = m_movementAnimation;
            if (movement == "DEFAULT")
                movement = (m_posInfo.Parent == null) ? "STAND" : "SIT";
            ApplyStateAnimation(movement);
            SendAnimPack();
        }

        /// <summary>
        /// Sets the main animation for a movement animation of the presence: the built-in animation of its state, or the script's override of the state. The state's built-in animation is kept as the state
        /// (<see cref="AnimationSet.StateAnimationID"/>), whatever the viewers are told. A script's Sitting on Ground is played beside the built-in one, which the viewer needs (the wiki).
        /// </summary>
        private void ApplyStateAnimation(string anim)
        {
            lock (m_animationApplyLock)
            {
                int sequence = m_controllingClient.NextAnimationSequenceNumber;
                string state = AnimationOverrides.StateOfMovement(anim);
                string builtIn = AnimationOverrides.BuiltInOf(anim);   // Taking Off plays Hovering Up's animation: the state is named, the animation does not tell it
                AnimationOverrideEntry entry = state == null ? null : m_animationOverrides.Get(state);
                if (entry == null || !AnimationSet.Animations.AnimsUUID.TryGetValue(builtIn, out UUID stateAnim))
                {
                    m_animations.SetOverlay(UUID.Zero, sequence, UUID.Zero);
                    m_animations.TrySetDefaultAnimation(builtIn, sequence, UUID.Zero);
                }
                else if (state == "Sitting on Ground")
                {
                    m_animations.TrySetDefaultAnimation(builtIn, sequence, UUID.Zero);
                    m_animations.SetOverlay(entry.AnimID, sequence, entry.ObjectID);
                }
                else
                {
                    m_animations.SetOverlay(UUID.Zero, sequence, UUID.Zero);
                    m_animations.SetStateAnimation(stateAnim, entry.AnimID, sequence, entry.ObjectID);
                }

                // after the animations: setting one forgets the name of the state before it
                m_animations.SetStateName(builtIn != anim ? state : null);
            }
        }

        public void HandleStartAnim(IClientAPI remoteClient, UUID animID)
        {
            AddAnimation(animID, UUID.Zero);
        }

        public void HandleStopAnim(IClientAPI remoteClient, UUID animID)
        {
            if (animID == UUID.Zero)
            {
                // A stop of the null animation is the viewer's "clear any animation state overrides" (Stop Animating Me sends it after it stopped every animation; Firestorm sends it from its own animation
                // overrider's reload, Pose Stand and "Reset Skeleton and Animations" too). The wiki: Stop Animating Me resets the overrides of the objects that are not attached to the granter, so a worn
                // object's stay, however it was asked.
                ResetOverridesOfObjectsNotWorn();
                return;
            }

            RemoveAnimation(animID);
        }

        /// <summary>
        /// Takes away the overrides set by objects that this avatar does not wear (the objects in the region that are not attached to it, other avatars' attachments included, and objects that are no longer in
        /// the region), and plays the state again. A worn object's overrides stay (the wiki, llSetAnimationOverride: with the object attached to the granter, "Stop Animating Me" resets nothing of it).
        /// </summary>
        private void ResetOverridesOfObjectsNotWorn()
        {
            if (m_isChildAgent)
                return;

            AnimationOverrideEntry[] entries = m_animationOverrides.ToArray();
            if (entries != null)
            {
                HashSet<UUID> notWorn = new HashSet<UUID>();
                foreach (AnimationOverrideEntry entry in entries)
                {
                    if (!IsWornByThisAvatar(entry.ObjectID))
                        notWorn.Add(entry.ObjectID);
                }

                if (notWorn.Count > 0)
                    m_animationOverrides.RemoveSetBy(notWorn);
            }

            RefreshStateAnimation();
        }

        /// <summary>Whether the part (an override's object: the prim of the script that set it) is one of this avatar's attachments' prims.</summary>
        private bool IsWornByThisAvatar(UUID partId)
        {
            SceneObjectPart part = m_scene.GetSceneObjectPart(partId);
            SceneObjectGroup group = part == null ? null : part.ParentGroup;
            return group != null && group.IsAttachment && group.RootPart.AttachedAvatar == m_uuid;
        }

        /// <summary>
        /// A viewer took back the script permissions this avatar gave (RevokePermissions, "Stop Animating Me"): the scene clears them from the scripts that hold them from this avatar, and stops what those objects started
        /// and takes away the overrides they set.
        /// </summary>
        public void HandleRevokePermissions(IClientAPI remoteClient, UUID target, uint permissions)
        {
            // The region's id asks for a scan of every object in the region (and takes a lock on each one's task inventory), and nothing says which objects hold what: the viewer sends it once for each click of its
            // menu item, so one a second is enough and the rest are dropped. A revoke of one object is cheap and asked for by name: never limited. A mask with none of the revocable bits is no revoke.
            if (target == m_scene.RegionInfo.RegionID && (permissions & (uint)Scene.RevocableScriptPermissions) != 0)
            {
                long now = AnimationClock();
                lock (m_revokeLock)
                {
                    if (m_lastRegionRevoke != 0 && now - m_lastRegionRevoke < REGION_REVOKE_INTERVAL)
                        return;
                    m_lastRegionRevoke = now;
                }
            }

            m_scene.RevokeAnimationPermissions(m_uuid, target, permissions);
        }

        /// <summary>The shortest time between two region-wide revokes (RevokePermissions naming the region) of one avatar, in clock ticks: a second.</summary>
        private const long REGION_REVOKE_INTERVAL = TimeSpan.TicksPerSecond;

        private readonly object m_revokeLock = new object();

        /// <summary>The animation clock's time of the last region-wide revoke that was done (0: none).</summary>
        private long m_lastRegionRevoke;

        /// <summary>Stops the animations that one of <paramref name="objectIds"/> started on this avatar and takes away the overrides they set, and tells the viewers.</summary>
        internal void StopWhatObjectsStarted(ICollection<UUID> objectIds, ICollection<UUID> overrideObjectIds)
        {
            if (m_isChildAgent)
                return;

            bool stopped = objectIds.Count > 0 && m_animations.RemoveStartedBy(objectIds);
            bool reset = overrideObjectIds.Count > 0 && m_animationOverrides.RemoveSetBy(overrideObjectIds);
            if (reset)
                RefreshStateAnimation();   // tells the viewers
            else if (stopped)
                SendAnimPack();
        }

        /// <summary>
        /// The movement animation is reserved for "main" animations
        /// that are mutually exclusive, e.g. flying and sitting.
        /// </summary>
        protected internal void TrySetMovementAnimation(string anim)
        {
            //m_log.DebugFormat("[SCENE PRESENCE]: Updating movement animation to {0}", anim);
            
            if (!m_isChildAgent)
            {
                // disregard duplicate updates
                lock (m_previousMovement)    // only one place (here) references m_previousMovement
                {
                    if (anim == m_previousMovement)
                        return;
//                    m_log.DebugFormat(">>>> Thread {0} [{1}] changing {2} --> {3}", Thread.CurrentThread.Name, Thread.CurrentThread.ManagedThreadId.ToString(), m_previousMovement, anim);
                    m_previousMovement = anim;
                    if (anim == "DEFAULT")
                        anim = (m_posInfo.Parent == null) ? "STAND" : "SIT";
                    m_movementAnimation = anim;
                }

                ApplyStateAnimation(anim);
                // other code can change the default anims, so don't check for changes before notifying the viewers
                // for example, if anyone has called ResetDefaultAnimation() to stop an anim, when we call it above, it will return false.
                if ((m_scriptEngines != null) && (!IsInTransit))
                {
                    lock (m_attachments)
                    {
                        foreach (SceneObjectGroup grp in m_attachments)
                        {
                            // Send CHANGED_ANIMATION to all attachment root prims
                            foreach (IScriptModule m in m_scriptEngines)
                            {
                                if (m == null) // No script engine loaded
                                    continue;
//                                m_log.DebugFormat(">>>> Thread {0} [{1}] sending changed({2})", Thread.CurrentThread.Name, Thread.CurrentThread.ManagedThreadId.ToString(), anim);
                                m.PostObjectEvent(grp.RootPart.LocalId, "changed", new Object[] { (int)Changed.ANIMATION }); // CHANGED_ANIMATION
                            }
                        }
                    }
                }
                SendAnimPack();
            }
        }

        /// <summary>
        /// This method determines the proper movement related animation
        /// </summary>
        public string GetMovementAnimation()
        {
            if ((m_animPersistUntil > 0) && (m_animPersistUntil > AnimationClock()))
            {
                //We don't want our existing state to end yet.
                return m_movementAnimation;

            }
            else if ((m_posInfo.Parent != null) || IsInTransitOnPrim || m_sittingGround)
            {
                //We are sitting on something, so we don't want our existing state to change
                if (m_movementAnimation == "DEFAULT")
                    return "SIT";
                return m_movementAnimation;
            }
            else if (m_takeoffUntil > AnimationClock() && PhysicsActor != null && PhysicsActor.Flying)
            {
                // The flight was switched on from the ground a moment ago: Taking Off (Halcyon's own rule, docs/lsl-coverage.md, animation states).
                m_allowFalling = true;
                return "TAKEOFF";
            }
            else if (PhysicsActor != null && PhysicsActor.IsClimbing && !PhysicsActor.Flying)
            {
                // A climb (brief 113) is a jump that goes up a ledge: the character reports itself in the air through it, and in its settle onto the top it touches what it climbed; the jump's pose is held
                // until the arrival, which UpdateMovementAnimations ends with CLIMB_ENDING_ANIMATION.
                return "JUMP";
            }
            else if (m_movementflag != 0)
            {
                //We're moving
                m_allowFalling = true;
                JoltCharacter pa = PhysicsActor;
                if (pa != null && pa.IsColliding)
                {
                    // Brief 115: a fall that ends on the ground with a key down. Second Life cuts LAND short at once (the walk begins: no case below) but runs SOFT_LAND and STANDUP to their ends
                    // whatever the key does (measured, card 39), so those two are returned here, with their hold, ahead of the key's own animation.
                    if (m_movementAnimation == "FALLDOWN" && !pa.Flying)
                    {
                        string landing = LandingAfterFall(FallDuration(), out float landingHold);
                        if (landing == "SOFT_LAND" || landing == "STANDUP")
                        {
                            m_animPersistUntil = AnimationClock() + (long)(landingHold * TimeSpan.TicksPerSecond);
                            return landing;
                        }
                    }

                    //And colliding. Can you guess what it is yet?
                    if ((m_movementflag & (uint)AgentManager.ControlFlags.AGENT_CONTROL_UP_NEG) != 0)
                    {
                        //Down key is being pressed.
                        if (pa.Flying)
                        {
                            // Owner card 37, finding 67: on the ground with the fly control still on the avatar has not landed (the viewer ends the flight by its own rule, ADR physics/0008 item 8): the
                            // flying animation, Hovering Down for the down key, until the flight ends (it played Landing from the first touch).
                            return FlyingMoveAnimation();
                        }
                        else
                            if ((m_movementflag & (uint)AgentManager.ControlFlags.AGENT_CONTROL_AT_NEG) + (m_movementflag & (uint)AgentManager.ControlFlags.AGENT_CONTROL_AT_POS) != 0)
                            {
                                return "CROUCHWALK";
                            }
                            else
                            {
                                return "CROUCH";
                            }
                    }
                    else if (m_movementAnimation == "PREJUMP")
                    {
                        // m_log.DebugFormat("[SCENE PRESENCE]: GetMovementAnimation: PREJUMP");
                        return "PREJUMP";
                    }
                    else
                        if (pa.Flying)
                        {
                            // if (m_movementAnimation != "FLY") m_log.DebugFormat("[SCENE PRESENCE]: GetMovementAnimation: {0} --> FLY", m_movementAnimation);
                            return "FLY";
                        }
                        else
                            if ((m_movementflag & (uint)AgentManager.ControlFlags.AGENT_CONTROL_UP_POS) != 0)
                            {
                                // if (m_movementAnimation != "JUMP") m_log.DebugFormat("[SCENE PRESENCE]: GetMovementAnimation: {0} --> JUMP", m_movementAnimation);
                                return "JUMP";
                            }
                            else if (StrideDue())
                            {
                                // Striding: stuck on the rim of an object or on top of another avatar, with or without a key (Second Life's rule, Halcyon's reading of it: see TrackStride).
                                return "STRIDE";
                            }
                            else if (m_setAlwaysRun)
                            {
                                return "RUN";
                            }
                            else
                            {
                                // if (m_movementAnimation != "WALK") m_log.DebugFormat("[SCENE PRESENCE]: GetMovementAnimation: {0} --> WALK", m_movementAnimation);
                                return "WALK";
                            }
                }
                else
                {
                    //We're not colliding. Colliding isn't cool these days.
                    if (pa != null && pa.Flying)
                    {
                        return FlyingMoveAnimation();
                    }
                    else if (m_movementAnimation == "JUMP")
                    {
                        //If we were already jumping, continue to jump until we collide
                        return "JUMP";
                    }
                    else if (m_movementAnimation == "PREJUMP" && (m_movementflag & (uint)AgentManager.ControlFlags.AGENT_CONTROL_UP_POS) == 0)
                    {
                        //If we were in a prejump, and the UP key is no longer being held down
                        //then we're not going to fly, so we're jumping
                        return "JUMP";

                    }
                    else if ((m_movementflag & (uint)AgentManager.ControlFlags.AGENT_CONTROL_UP_POS) != 0)
                    {
                        //They're pressing up, so we're either going to fly or jump
                        return "PREJUMP";
                    }
                    else
                    {
                        //If we're moving and not flying and not jumping and not colliding..

                        if (m_movementAnimation == "WALK" || m_movementAnimation == "RUN")
                        {
                            //Let's not enter a FALLDOWN state here, since we're probably
                            //not colliding because we're going down hill.
                            return m_movementAnimation;
                        }

                        //Record the time we enter this state so we know whether to "land" or not
                        if (m_movementAnimation != "FALLDOWN")
                            m_animPersistUntil = AnimationClock();
                        return "FALLDOWN";

                    }
                }
            }
            else
            {
                //We're not moving.
                JoltCharacter pa = PhysicsActor;
                if (pa != null && pa.IsColliding)
                {
                    //But we are colliding.
                    if (m_movementAnimation == "FALLDOWN")
                    {
                        // Brief 115: the landing animation is chosen by how long the fall lasted, as Second Life's is (LandingAfterFall).
                        string landing = LandingAfterFall(FallDuration(), out float landingHold);
                        if (landing != null)
                        {
                            //Make sure we don't change state for a bit
                            m_animPersistUntil = AnimationClock() + (long)(landingHold * TimeSpan.TicksPerSecond);
                            return landing;
                        }
                        else
                        {
                            //We haven't been falling very long, we were probably just walking down hill
                            return "STAND";
                        }
                    }
                    else if ((m_movementflag & (uint)AgentManager.ControlFlags.AGENT_CONTROL_UP_POS) != 0)
                    {
                        return "PREJUMP";
                    }
                    else if (StrideDue())
                    {
                        // Stuck on the rim of an object or on top of another avatar with no key held: the avatar walks in place all the same (see TrackStride).
                        return "STRIDE";
                    }
                    else if (!pa.Flying && (m_movementAnimation == "JUMP" || m_movementAnimation == "HOVER_DOWN"))
                    {
                        // The soft landing is a landing: with the fly control still on (the down key let go on the ground) the avatar has not landed and hovers (owner card 37, finding 67).
                        //Make sure we don't change state for a bit
                        if (m_movementAnimation != "SOFT_LAND")
                            m_animPersistUntil = AnimationClock() + (1 * TimeSpan.TicksPerSecond);
                        return "SOFT_LAND";

                    }
                    else if (pa != null && pa.Flying)
                    {
                        m_allowFalling = true;
                        if ((m_movementflag & (uint)AgentManager.ControlFlags.AGENT_CONTROL_UP_POS) != 0)
                        {
                            return "HOVER_UP";
                        }
                        else if ((m_movementflag & (uint)AgentManager.ControlFlags.AGENT_CONTROL_UP_NEG) != 0)
                        {
                            return "HOVER_DOWN";
                        }
                        else
                        {
                            return "HOVER";
                        }
                    }
                    else
                    {
                        // Turning in place: the viewer's own turn controls (it sets them while the avatar's pelvis lags the direction it faces), standing on the ground. Both set cancel out.
                        bool turnLeft = (m_AgentControlFlags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_TURN_LEFT) != 0;
                        bool turnRight = (m_AgentControlFlags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_TURN_RIGHT) != 0;
                        if (turnLeft != turnRight)
                            return turnLeft ? "TURNLEFT" : "TURNRIGHT";
                        return "STAND";
                    }

                }
                else
                {
                    //We're not colliding.
                    if (pa != null && pa.Flying)
                    {

                        return "HOVER";

                    }
                    else if ((m_movementAnimation == "JUMP" || m_movementAnimation == "PREJUMP") && (m_movementflag & (uint)AgentManager.ControlFlags.AGENT_CONTROL_UP_POS) == 0)
                    {

                        return "JUMP";

                    }
                    else if ((m_movementAnimation == "STAND") || (m_movementAnimation == "LAND"))
                    {
                        // Sometimes PhysicsActor.IsColliding returns false when standing on the ground.
                        // Try to recognize that by not falling from STAND until you move.
                        return m_movementAnimation;
                    }
                    else if (m_movementAnimation == "TURNLEFT" || m_movementAnimation == "TURNRIGHT")
                    {
                        return "STAND";   // a turn is a stand: the same unsure ground
                    }
                    else
                    {
                        //Record the time we enter this state so we know whether to "land" or not
                        if (m_movementAnimation != "FALLDOWN")
                            m_animPersistUntil = AnimationClock();
                        return "FALLDOWN";
                    }
                }
            }
        }

        /// <summary>
        /// The flying animation of a movement key while the fly control is on, in the air or on the ground: forward or back flies (FLYSLOW where the region asks for it and the avatar does not always run), the up
        /// key hovers up, any other key hovers down.
        /// </summary>
        private string FlyingMoveAnimation()
        {
            if ((m_movementflag & ((uint)AgentManager.ControlFlags.AGENT_CONTROL_AT_POS | (uint)AgentManager.ControlFlags.AGENT_CONTROL_AT_NEG)) != 0)
                return (m_setAlwaysRun || !m_useFlySlow) ? "FLY" : "FLYSLOW";
            return (m_movementflag & (uint)AgentManager.ControlFlags.AGENT_CONTROL_UP_POS) != 0 ? "HOVER_UP" : "HOVER_DOWN";
        }

        /// <summary>
        /// How long Taking Off is played when the fly control is switched on with the avatar on the ground, in seconds. Halcyon's own: Second Life publishes no timing for the state (the wiki's table names it and gives
        /// hover_up as its animation, no more), so it is the time of the lift-off the launch gives, the same short hover_up the viewer plays, then the flight's own state.
        /// </summary>
        internal const float TAKEOFF_HOLD = 0.5f;

        /// <summary>When the flight was switched on from the ground, the animation clock's time until which the avatar is taking off (0: it was not).</summary>
        private long m_takeoffUntil;

        /// <summary>
        /// How long the avatar stays perched (<see cref="Halcyon.Physics.JoltCharacter.Perched"/>) before it is Striding, in seconds: a hold that keeps a step over a rim, or the first touch of a head on the way
        /// down, or the lip of every step of a stair, from flickering the state: the physics does not hold an avatar on a rim (it rolls off in about a second), so the hold is short. Halcyon's own, as Second Life's wiki gives no number.
        /// </summary>
        internal const float STRIDE_WAIT = 0.25f;

        /// <summary>The animation clock's time at which the avatar began to be perched (0: it is not).</summary>
        private long m_strideSince;

        /// <summary>
        /// Reads whether the avatar is stuck, as often as it is asked (once for each movement update, and each frame from <see cref="UpdateTimedMovementAnimations"/>). Second Life's wiki gives Striding "when the
        /// avatar is stuck on the edge of an object or on top of another avatar" and nothing more (no key, no speed, no time). Halcyon's reading: the avatar is held up by something it cannot stand on properly
        /// (<see cref="Halcyon.Physics.JoltCharacter.Perched"/>: another avatar, or the rim of an object that the shoes cannot hold), on the ground, not flying or seated or crouching. No key is needed: the wiki ties
        /// the state to being stuck, not to a key, so an avatar on another's head strides in place with its controls at rest. A slow walk and a push against a wall are walks (the avatar is not held up by anything
        /// it cannot stand on), and it ends with the perch, whatever the keys do. <see cref="GetMovementAnimation"/> reads the time it began.
        /// </summary>
        private void TrackStride()
        {
            JoltCharacter pa = PhysicsActor;
            if (pa == null || (m_movementflag & (uint)AgentManager.ControlFlags.AGENT_CONTROL_UP_NEG) != 0
                || pa.Flying || pa.Perched == Perch.None || m_posInfo.Parent != null || m_sittingGround)
            {
                m_strideSince = 0;
                return;
            }

            if (m_strideSince == 0)
                m_strideSince = AnimationClock();
        }

        /// <summary>Whether the avatar has been perched for <see cref="STRIDE_WAIT"/>: it is Striding.</summary>
        private bool StrideDue()
        {
            long since = m_strideSince;
            return since != 0 && AnimationClock() - since >= (long)(STRIDE_WAIT * TimeSpan.TicksPerSecond);
        }

        /// <summary>
        /// The movement animations that <c>llGetAgentInfo</c> reports <c>AGENT_WALKING</c> for: the viewer's own table of them (<c>AGENT_WALK_ANIMS</c>), which groups walking, running, crouch walking, turning left
        /// and turning right, and leaves Striding out.
        /// </summary>
        public static bool IsAWalkingAnimation(string movementAnimation)
        {
            return movementAnimation == "WALK" || movementAnimation == "RUN" || movementAnimation == "CROUCHWALK" || movementAnimation == "TURNLEFT" || movementAnimation == "TURNRIGHT";
        }

        /// <summary>How long LAND is held after a short fall, in seconds (Second Life: about 0.45 s, card 39: 0.44 to 0.49 s over 30 drops from 0.5 to 6 m).</summary>
        internal const float LAND_HOLD = 0.45f;

        /// <summary>How long SOFT_LAND is held after a fall of the middle band, in seconds (Second Life: about 1.16 s, card 39: 1.16 s in all six drops at 8 and 12 m, 1.13 s with a key held).</summary>
        internal const float SOFT_LAND_HOLD = 1.16f;

        /// <summary>
        /// How long STANDUP is held after a long fall, in seconds (Second Life: 2.44 to 2.47 s, card 39, with a key held or not). The climb does not end with it (it ends with Landing, <see cref="CLIMB_ENDING_ANIMATION"/>, owner card 40).
        /// </summary>
        internal const float STANDUP_HOLD = 2.47f;

        /// <summary>
        /// The fall duration, in seconds, from which SOFT_LAND replaces LAND: the midpoint of the measured gap (Second Life: LAND at a fall of 1.16 s, 6 m; SOFT_LAND at 1.29 s, 8 m; card 39, so 1.16 to 1.29 s, a touchdown
        /// speed of 10.4 to 11.6 m/s). A tunable guess inside the gap, not a measured edge.
        /// </summary>
        internal const float SOFT_LAND_FALL = 1.2f;

        /// <summary>
        /// The fall duration, in seconds, from which STANDUP replaces SOFT_LAND: the midpoint of the measured gap (Second Life: SOFT_LAND at a fall of 1.60 s, 12 m; STANDUP at 1.84 s, 16 m; card 39, so 1.60 to 1.84 s, a
        /// touchdown speed of 14.7 to 16.9 m/s). A tunable guess inside the gap, not a measured edge.
        /// </summary>
        internal const float STANDUP_FALL = 1.7f;

        /// <summary>
        /// The shortest fall, in seconds, that plays a landing animation. Not measured: the shortest drop on card 39 fell 0.31 s (0.5 m) and played LAND, so this is set just under it; a shorter FALLDOWN is an
        /// avatar that lost the ground for a few steps over a bump or down a slope, which stands (the rule the 1 s of the old LAND test also served).
        /// </summary>
        internal const float LAND_MIN_FALL = 0.25f;

        /// <summary>
        /// The landing animation after a fall that lasted <paramref name="fallTicks"/> (brief 115, Second Life's measured table, card 39): LAND below <see cref="SOFT_LAND_FALL"/>, SOFT_LAND below
        /// <see cref="STANDUP_FALL"/>, STANDUP from there; null for a fall under <see cref="LAND_MIN_FALL"/> (no landing). <paramref name="hold"/> is how long the animation is held, in seconds.
        /// </summary>
        internal static string LandingAfterFall(long fallTicks, out float hold)
        {
            float seconds = (float)((double)fallTicks / TimeSpan.TicksPerSecond);
            if (seconds >= STANDUP_FALL)
            {
                hold = STANDUP_HOLD;
                return "STANDUP";
            }
            if (seconds >= SOFT_LAND_FALL)
            {
                hold = SOFT_LAND_HOLD;
                return "SOFT_LAND";
            }
            if (seconds >= LAND_MIN_FALL)
            {
                hold = LAND_HOLD;
                return "LAND";
            }

            hold = 0f;
            return null;
        }

        /// <summary>How long the avatar has been in FALLDOWN, in ticks: m_animPersistUntil holds the time the state was entered while it lasts (zero, a timed animation aborted, is no fall).</summary>
        private long FallDuration()
        {
            return m_animPersistUntil > 0 ? AnimationClock() - m_animPersistUntil : 0;
        }

        /// <summary>
        /// Ends the states that last for a time without a key or a collision to end them, once a frame (from <see cref="Update"/>): <see cref="UpdateMovementAnimations"/> runs only on a change of the movement
        /// keys, on a collision, on an auto-walk and for a bot, so a hold that runs out in the air (Taking Off: the avatar lifts off the ground it collided with, and the flags stay the same for as long as it hovers) or
        /// a wait that is over (Striding: <see cref="STRIDE_WAIT"/>, and the end of a stride when the avatar is free of what held it) would otherwise last until the next one. The timed holds of the landing animations
        /// (m_animPersistUntil) are not here: they end where they always have, with the avatar's next collision or key.
        /// </summary>
        private void UpdateTimedMovementAnimations()
        {
            long now = AnimationClock();
            bool due = false;

            long takeoff = m_takeoffUntil;
            if (takeoff != 0 && now >= takeoff)
            {
                // the compare keeps a take-off a viewer's thread began since the read (HandleAgentUpdate sets it)
                if (Interlocked.CompareExchange(ref m_takeoffUntil, 0, takeoff) == takeoff)
                    due = true;
            }

            // the stride is read here too: a perch may begin (a rim slid onto, an avatar that walks under) with no collision event and no key change, and end the same way
            TrackStride();
            if (StrideDue() != (m_movementAnimation == "STRIDE"))
                due = true;   // the stride is due and not on, or on and no longer due: UpdateMovementAnimations says which state it is

            if (due)
                UpdateMovementAnimations();
        }

        /// <summary>
        /// Update the movement animation of this avatar according to its current state
        /// </summary>
        public void UpdateMovementAnimations()
        {
            if (IsInTransit)
                return;

            TrackStride();
            string movementAnimation;
            JoltCharacter arrived = PhysicsActor;
            if (arrived != null && arrived.TakeClimbArrival())
            {
                // The climb ended on its top: the ending animation, held as long as a short fall's LAND is (a key pressed meanwhile does not cut it short); an abandoned climb sets no arrival and ends as a fall does.
                m_animPersistUntil = AnimationClock() + (long)(CLIMB_ENDING_HOLD * TimeSpan.TicksPerSecond);
                movementAnimation = CLIMB_ENDING_ANIMATION;
            }
            else
            {
                movementAnimation = GetMovementAnimation();
            }
            // if we ignore this calculated movementAnimation, we need to also clear m_animPersistUntil
        
            if (movementAnimation == "FALLDOWN" && m_allowFalling == false)
            {    // don't update m_movementAnimation
                movementAnimation = m_movementAnimation;    // save *current* anim
                m_animPersistUntil = 0;    // overriding movementAnimation, so abort any calculated timed animation
            }

            if (movementAnimation == "PREJUMP" && m_usePreJump == false)
            {
                //This was the previous behavior before PREJUMP
                m_animPersistUntil = 0;    // overriding movementAnimation, so abort any calculated timed animation
                movementAnimation = "JUMP";
            }

            // now set it to whatever that all worked out to
            TrySetMovementAnimation(movementAnimation);
        }

        /// <summary>The share of the movement vector's direction that is up above which the jump key is taken to be down (the old rule: 2 of the walk's 3.84 m/s, 0.52).</summary>
        private const float JUMP_KEY_SHARE = 2.0f / 3.84f;

        /// <summary>The last usable heading (a unit vector in the horizontal plane): kept when a rotation says none.</summary>
        private Vector3 m_lastHeading = Vector3.UnitX;

        /// <summary>The smallest share of its length that an axis of the body must lie in the horizontal plane to give the heading.</summary>
        private const float HEADING_AXIS_MIN = 1e-3f;

        /// <summary>
        /// The heading of a body rotation: the unit vector in the horizontal plane that the avatar faces, from the yaw alone (brief 112: the pitch and roll of the viewer's rotation, its camera's up and down,
        /// steer no movement). The forward axis projected on the plane gives it; when the body points almost straight up or down that axis is no source (it is a point), and the left axis, which the pitch does
        /// not move, projected and turned a quarter, gives it; a rotation that gives neither (zero, not a number) keeps the last heading.
        /// </summary>
        internal Vector3 HeadingOf(Quaternion body)
        {
            Vector3 forward = Vector3.UnitX * body;
            float length = forward.Length();
            if (length > 0f && float.IsFinite(length))
            {
                float horizontal = (float)Math.Sqrt(forward.X * forward.X + forward.Y * forward.Y);
                if (horizontal >= HEADING_AXIS_MIN * length)
                    return m_lastHeading = new Vector3(forward.X / horizontal, forward.Y / horizontal, 0f);

                Vector3 left = Vector3.UnitY * body;
                float leftLength = left.Length();
                if (leftLength > 0f && float.IsFinite(leftLength))
                {
                    float leftHorizontal = (float)Math.Sqrt(left.X * left.X + left.Y * left.Y);
                    if (leftHorizontal >= HEADING_AXIS_MIN * leftLength)
                        return m_lastHeading = new Vector3(left.Y / leftHorizontal, -left.X / leftHorizontal, 0f);
                }
            }
            return m_lastHeading;
        }

        /// <summary>
        /// The upright rotation of a standing avatar: a turn about the world's vertical by the yaw of <paramref name="body"/> (its <see cref="HeadingOf"/>, with the pole's handling and the last-heading fallback, so a vertical
        /// forward axis cannot flip the result and a rotation that is no direction never gives a NaN). A rotation that is upright already is returned as it is. This is what the viewers are sent for an avatar that is not seated,
        /// and what the character uses for a local force and the falling drag box; the body rotation as received (<c>m_bodyRot</c>, with the viewer's pitch and roll) stays for the mouselook flight rule.
        /// </summary>
        internal Quaternion UprightOf(Quaternion body)
        {
            Vector3 heading = HeadingOf(body);
            Vector3 forward = Vector3.UnitX * body, left = Vector3.UnitY * body, up = Vector3.UnitZ * body;
            float forwardLength = forward.Length(), leftLength = left.Length();
            if (forwardLength > 0f && leftLength > 0f && float.IsFinite(forwardLength) && float.IsFinite(leftLength) && up.Z > 0f
                && Math.Abs(forward.Z) <= UPRIGHT_TOLERANCE * forwardLength && Math.Abs(left.Z) <= UPRIGHT_TOLERANCE * leftLength)
            {
                return body;
            }

            return Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)Math.Atan2(heading.Y, heading.X));
        }

        /// <summary>The largest look pitch a viewer can send, in degrees: the rotation reported in mouselook is clamped to it, so the heading of a rotation within a hundredth of a degree of the pole stays a direction.</summary>
        private const float MAX_LOOK_PITCH_DEGREES = 89.99f;

        /// <summary>
        /// The rotation reported for a standing avatar (sent to viewers, read by a script as the avatar's rotation, given to the character): <see cref="UprightOf"/> (the yaw alone) unless the avatar is in mouselook,
        /// where it is the yaw plus the look pitch taken from the received body rotation's forward axis, with no roll (Second Life's check 112: a script reads the pitch in mouselook only; third person, flight in third
        /// person and a ground sit read level). The pitch is clamped to +-<see cref="MAX_LOOK_PITCH_DEGREES"/>; the heading is <see cref="HeadingOf"/>'s, so no pole flips it and a rotation that is no direction gives the
        /// last heading with no pitch. A body that is upright already is returned as it is. The flag is the viewer's own mouselook control of its last update, so a viewer that left mouselook is level from its next one.
        /// </summary>
        internal Quaternion ReportedRotationOf(Quaternion body)
        {
            if (!m_mouseLook)
                return UprightOf(body);

            Quaternion upright = UprightOf(body);   // also takes the heading, and keeps it for the fallback
            Vector3 heading = HeadingOf(body);
            LookPitch(body, out float sine, out float cosine);
            double pitch = Math.Clamp(Math.Atan2(sine, cosine), -MAX_LOOK_PITCH_DEGREES * Math.PI / 180.0, MAX_LOOK_PITCH_DEGREES * Math.PI / 180.0);
            float s = (float)Math.Sin(pitch), c = (float)Math.Cos(pitch);
            if (Math.Abs(s) <= UPRIGHT_TOLERANCE)
                return upright;

            Vector3 forward = new Vector3(heading.X * c, heading.Y * c, s);
            Vector3 left = new Vector3(-heading.Y, heading.X, 0f);
            return Util.Axes2Rot(forward, left, Vector3.Cross(forward, left));
        }

        /// <summary>The share of an axis's length by which a body rotation may lie off the horizontal and still be taken as upright (a rotation a viewer sent upright carries single-precision noise).</summary>
        private const float UPRIGHT_TOLERANCE = 1e-6f;

        /// <summary>A vector in the avatar's heading frame (x forward, y left, z the world's up) in the world: the horizontal part is turned by the heading, the vertical part is not.</summary>
        private static Vector3 FromHeadingFrame(Vector3 local, Vector3 heading)
        {
            return new Vector3(local.X * heading.X - local.Y * heading.Y, local.X * heading.Y + local.Y * heading.X, local.Z);
        }

        /// <summary>
        /// The pitch of the direction a body rotation looks in, as its sine (the forward axis's up part over its length, positive up) and cosine (its horizontal part over its length; taken from the axis, not from
        /// 1 - sine squared, which rounds to zero a hundredth of a degree from the pole). Level (0, 1) when the rotation gives no direction. The heading comes from <see cref="HeadingOf"/>, which keeps the pole's handling.
        /// </summary>
        private static void LookPitch(Quaternion body, out float sine, out float cosine)
        {
            Vector3 forward = Vector3.UnitX * body;
            float length = forward.Length();
            if (!(length > 0f) || !float.IsFinite(length))
            {
                sine = 0f;
                cosine = 1f;
                return;
            }
            sine = Math.Clamp(forward.Z / length, -1f, 1f);
            cosine = Math.Clamp((float)Math.Sqrt(forward.X * forward.X + forward.Y * forward.Y) / length, 0f, 1f);
        }

        /// <summary>
        /// A vector in the avatar's look frame in the world, for a flight in mouselook: the forward axis is the look direction (the heading turned by the pitch), the left axis stays horizontal (perpendicular to the
        /// heading) and the vertical part is the world's, added to the look's own.
        /// </summary>
        private static Vector3 FromLookFrame(Vector3 local, Vector3 heading, float pitchSine, float pitchCosine)
        {
            return new Vector3(
                local.X * heading.X * pitchCosine - local.Y * heading.Y,
                local.X * heading.Y * pitchCosine + local.Y * heading.X,
                local.X * pitchSine + local.Z);
        }

        /// <summary>The reverse of <see cref="FromHeadingFrame"/>: a world vector in the avatar's heading frame.</summary>
        private static Vector3 ToHeadingFrame(Vector3 world, Vector3 heading)
        {
            return new Vector3(world.X * heading.X + world.Y * heading.Y, world.Y * heading.X - world.X * heading.Y, world.Z);
        }

        /// <summary>
        /// The animation that ends a climb (ADR physics/0009 section 6, amended 2026-11-30, the owner's decision after card 40): the viewer's built-in "Landing", the animation a short fall plays. Second Life's check found
        /// that "Standing Up" is the long-fall animation, and the owner chose Landing for the climb instead. One place for the ending with <see cref="CLIMB_ENDING_HOLD"/>; a first-party climb animation replaces it in 10.x.
        /// </summary>
        internal const string CLIMB_ENDING_ANIMATION = "LAND";

        /// <summary>How long the ending animation is held, in seconds: a short fall's Landing hold (<see cref="LAND_HOLD"/>). A key pressed meanwhile does not cut it (the timed hold of <see cref="GetMovementAnimation"/> rules, as for SOFT_LAND).</summary>
        internal const float CLIMB_ENDING_HOLD = LAND_HOLD;

        /// <summary>How far ahead of the avatar's axis the land under a climb is tested: the destination's far side, x_d + r at most (0.665 + 0.2, ADR physics/0009 section 5).</summary>
        private const float CLIMB_FOOTPRINT_AHEAD = 0.87f;

        /// <summary>How far to each side of the axis the land under a climb is tested: the capsule's radius.</summary>
        private const float CLIMB_FOOTPRINT_SIDE = 0.2f;

        /// <summary>A climb is refused when its footprint is this close to a region's edge, in metres (with or without a neighbour): a climb never crosses.</summary>
        private const float CLIMB_EDGE_MARGIN = 0.5f;

        /// <summary>The update that put the jump key down is being applied (set at the key's edge, taken by <see cref="AddNewMovement"/>).</summary>
        private volatile bool m_jumpKeyEdge;

        /// <summary>The autopilot of a script's llMoveToTarget was under way at the key's edge (the key ends it, the climb must not start from it).</summary>
        private volatile bool m_jumpKeyEdgeWhileScriptMoved;

        /// <summary>
        /// Whether the presence lets a jump key's edge be a climb (ADR physics/0009 section 1, the presence's conditions): a root agent that is not a bot, not in transit, not sitting, not flying, not held by a script
        /// (an autopilot or a constant force on it), with movement allowed, and with land it may enter under the climb's footprint and clear of a region's edge. The character decides the rest (it knows what it faces).
        /// </summary>
        internal bool MayClimb(JoltCharacter pa, Vector3 heading, bool scriptMoved)
        {
            if (IsBot || m_isChildAgent || IsInTransit || IsInTransitOnPrim)
                return false;
            if (m_posInfo.Parent != null || m_sittingGround || !m_allowMovement)
                return false;
            if (pa.Flying || m_forceFly)
                return false;
            if (scriptMoved || m_moveToPositionInProgress || pa.ConstantForce != Vector3.Zero)
                return false;
            return ClimbFootprintIsOpen(heading);
        }

        /// <summary>
        /// The land under a climb (ADR physics/0009 section 5): the bounding box of the rectangle from the avatar's axis to <see cref="CLIMB_FOOTPRINT_AHEAD"/> ahead and <see cref="CLIMB_FOOTPRINT_SIDE"/> to each side. Land is in 4 m
        /// cells, so every cell the rectangle touches holds a corner of its box: each of the four corners is asked, at the avatar's own height, the question a walk into it would meet (<see cref="Scene.TestBelowHeightLimit"/>:
        /// a ban, an access list, a group-only parcel), and a corner within <see cref="CLIMB_EDGE_MARGIN"/> of a region's edge refuses the climb. Conservative, and it needs no round trip from the physics thread.
        /// </summary>
        private bool ClimbFootprintIsOpen(Vector3 heading)
        {
            Vector3 position = AbsolutePosition;
            Vector3 side = new Vector3(-heading.Y, heading.X, 0f);
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach (float ahead in new[] { 0f, CLIMB_FOOTPRINT_AHEAD })
            {
                foreach (float across in new[] { -CLIMB_FOOTPRINT_SIDE, CLIMB_FOOTPRINT_SIDE })
                {
                    float x = position.X + heading.X * ahead + side.X * across;
                    float y = position.Y + heading.Y * ahead + side.Y * across;
                    minX = Math.Min(minX, x);
                    maxX = Math.Max(maxX, x);
                    minY = Math.Min(minY, y);
                    maxY = Math.Max(maxY, y);
                }
            }

            float edge = (float)Constants.RegionSize - CLIMB_EDGE_MARGIN;
            if (minX < CLIMB_EDGE_MARGIN || minY < CLIMB_EDGE_MARGIN || maxX > edge || maxY > edge)
                return false;

            ILandChannel land = m_scene.LandChannel;
            if (land == null)
                return true;
            foreach (float x in new[] { minX, maxX })
            {
                foreach (float y in new[] { minY, maxY })
                {
                    ILandObject parcel = land.GetLandObject(x, y);
                    if (parcel != null && m_scene.TestBelowHeightLimit(UUID, new Vector3(x, y, position.Z), parcel, out float _, out ParcelPropertiesStatus _))
                        return false;
                }
            }

            return true;
        }

        /// <summary>
        /// What a movement asks of the physics character (ADR physics/0007 item 8): the target velocity and a jump's take-off speed. Walking is sqrt(0.25 g L) for the avatar's hip height L (the character
        /// runs at twice that), flying the constant 15.36 m/s, both times a bot's speed modifier as the old walk was; a jump is a take-off speed of sqrt(2 g x 0.5 L) of its own, asked for when the key is down
        /// on the ground (or a bot is told to jump), and no vertical target is held: a walker's target is along the ground. The direction is the heading of the rotation (its yaw alone: the pitch and roll of a viewer's
        /// camera steer nothing, as in Second Life) for the horizontal keys, and the world's vertical for the up and down keys; the jump key is the share of the vector's own up part.
        /// The one exception (owner card 38) is <paramref name="followLook"/>, set for a flight in mouselook with a movement key down: the forward and back keys then go along the look direction (the heading turned up
        /// or down by the body's pitch, <see cref="LookPitch"/>), the strafe keys stay horizontal and the up and down keys stay the world's vertical, all normalised to the flight speed, so a pitch adds no speed.
        /// </summary>
        public Vector3 GaitTarget(Vector3 vec, Quaternion rotation, bool flying, bool onGround, out float jumpSpeed, bool followLook = false)
        {
            jumpSpeed = 0f;
            Vector3 heading = HeadingOf(rotation);
            Vector3 direc;
            if (flying && followLook)
            {
                LookPitch(rotation, out float pitchSine, out float pitchCosine);
                direc = FromLookFrame(vec, heading, pitchSine, pitchCosine);
            }
            else
            {
                direc = FromHeadingFrame(vec, heading);
            }
            float length = direc.Length();
            if (!(length > 0f)) direc = Vector3.Zero; else direc /= length;

            float gravity = JoltCharacter.GravityMagnitude;
            float hip = AvatarHipHeight;
            if (flying)
                return direc * (AvatarBody.FlySpeed * m_speedModifier);

            if ((onGround && direc.Z > JUMP_KEY_SHARE) || m_shouldJump)
            {
                jumpSpeed = AvatarBody.JumpSpeed(hip, gravity);
                m_shouldJump = false;
            }

            Vector3 along = direc.WithZ(0f);
            float alongLength = along.Length();
            if (!(alongLength > 0f)) return Vector3.Zero;
            return along / alongLength * (AvatarBody.WalkSpeed(hip, gravity) * m_speedModifier);
        }

        /// <summary>
        /// Rotate the avatar to the given rotation and apply a movement in the given relative vector
        /// </summary>
        /// <param name="vec">The vector in which to move.  Its horizontal part is relative to the yaw of the rotation argument (its pitch and roll are no part of a movement), its vertical part is the world's</param>
        /// <param name="rotation">The direction in which this avatar should now face.</param>
        /// <param name="followLook">A flight in mouselook with a movement key down: the forward and back keys follow the look direction, the pitch included (see <see cref="GaitTarget"/>). Never for an autopilot's control.</param>
        public void AddNewMovement(Vector3 vec, Quaternion rotation, bool followLook = false)
        {
            if (m_isChildAgent && m_provisional == null)
            {
                m_log.Debug("[SCENE PRESENCE]: AddNewMovement: child agent");
                return;
            }

            m_perfMonMS = Environment.TickCount;

            m_rotation = rotation;
            JoltCharacter pa = PhysicsActor;
            bool flying = pa != null && pa.Flying;
            bool onGround = pa != null && !pa.Flying && pa.IsColliding;
            Vector3 direc = GaitTarget(vec, rotation, flying, onGround, out float jumpSpeed, followLook);
            bool keyEdge = m_jumpKeyEdge;
            bool scriptMoved = m_jumpKeyEdgeWhileScriptMoved;
            m_jumpKeyEdge = false;
            m_jumpKeyEdgeWhileScriptMoved = false;
            if (pa != null && jumpSpeed > 0f)
            {
                // brief 113: the jump key's edge at a ledge is a climb when everything the presence checks allows it, and the jump of brief 112 everywhere else (the character says which, as it knows what it faces)
                bool climb = keyEdge && MayClimb(pa, HeadingOf(rotation), scriptMoved);
                // The land and the region's edge were tested at this place, now: the character gives the request up as the jump if the avatar is put somewhere else before it resolves it (a teleport, a relocation)
                pa.JumpOrClimb(jumpSpeed, HeadingOf(rotation), climb, pa.Position);
                m_animPersistUntil = 0;    // abort any timed animation
                if (m_movementAnimation != "JUMP")
                    TrySetMovementAnimation("PREJUMP");
                TrySetMovementAnimation("JUMP");
            }

            lock (m_forcesList)
            {
                m_forcesList.Add(direc);
            }

            m_scene.StatsReporter.AddAgentTime(Environment.TickCount - m_perfMonMS);
        }

#endregion

#region Overridden Methods

        public override void Update()
        {
            if (!m_isChildAgent)
                RefreshPrivacy();   // the zone, once a frame (ADR 0049 point 1): from the position, the line and the land as they are now

            if (m_sceneView != null)
                m_sceneView.SendPrimUpdates();

            if (m_held != null)
            {
                // No border crossing and no parcel or module updates for a held avatar (ADR 0048 point 3): its time is watched, and standing it is kept inside the region.
                UpdateHeld();
                return;
            }

            if ((!IsChildAgent) && !(IsInTransit))
            {
                UpdateTimedMovementAnimations();
                UpdateAutoWalk();

                if (m_movementflag != 0) // scripted movement (?)
                {
                    lock (m_posInfo)
                    {
                        if (m_posInfo.Parent != null)   // seated?
                        {   // this is the last update unless something else changes
                            m_movementflag = 0;
                        }
                    }
                }

                // followed suggestion from mic bowman. reversed the two lines below.
                CheckForBorderCrossing();
                CheckForSignificantMovement(); // sends update to the modules.
            }
            else if (m_provisional != null)
            {
                // No border crossing and no parcel or module updates for an avatar the viewer has not arrived with (ADR 0045 point 2): it is kept inside the region, and removed if its viewer does not come.
                UpdateProvisional();
            }
            else if (m_arrivalWatch != null)
            {
                UpdateArrivalWatch();   // an acknowledged crossing that runs no avatar here: the same time-out
            }
        }

#endregion

#region Update Client(s)

        /// <summary>
        /// Sends a location update to the client connected to this scenePresence
        /// </summary>
        /// <param name="remoteClient"></param>
        public void SendTerseUpdateToClient(ScenePresence presence)
        {
            if (m_isChildAgent)
                return;   // a child's viewer is in another region, or none is attached yet (a provisional avatar): the viewers are told of the avatar from its root

            // If the client is inactive, it's getting its updates from another
            // server.
            if (!presence.ControllingClient.IsActive)
                return;

            presence.SceneView.SendAvatarTerseUpdate(this);
        }

        public void RecalcVisualPosition(out Vector3 vPos, out Quaternion vRot, out uint vParentID)
        {
            // Grab the current avatar values as the default starting points
            SceneObjectPart parent;
            Vector3 pos;
            Quaternion rot;
            lock (m_posInfo)
            {   // collect the position info inside the lock so it's consistent
                parent = m_posInfo.Parent;
                pos = m_posInfo.Position;
                rot = m_bodyRot;
            }

            // Viewer-ready variables to send
            vParentID = (parent == null) ? 0 : parent.LocalId;  // parent localID to send to viewer
            vPos = pos;     // viewer position of avatar relative to root prim
            // viewer rotation of avatar relative to root prim. A standing avatar is sent upright, its yaw alone: the viewer builds an upright body from the yaw, and a rotation with the pitch of its own third-person
            // frame, sent back, starts the Standing Up landing motion tilted (owner card 37, check 64). In mouselook it is the yaw plus the look pitch, as Second Life reports it (check 112). A seated avatar's is the seat's, below.
            vRot = (parent == null) ? ReportedRotationOf(rot) : rot;

            SceneObjectPart part = parent;
            SceneObjectPart rootPart = (part == null) ? null : part.ParentGroup.RootPart;

            if (!this.AvatarMovesWithPart)
            {   // avatar-as-a-prim mode
                return;
            }

            if (m_sitTargetCorrectionMode == SitTargetCorrectionMode.Legacy)
            {
                // Viewer seems to draw the avatar based on the hip position.
                // If you don't include HipOffset (which is raising the avatar 
                // since it's normally negative), then the viewer will draw 
                // the avatar walking with toes underground/inside prim.
                // Full updates were missing this, so a rebake would reproduce it.
                // This adjustment gives the viewer the position it expects.
                vPos = vPos.WithZ(vPos.Z - m_appearance.HipOffset);
            }

            // Actual rotation is rootPart.RotationOffset * part.RotationOffset * part.SitTargetOrientation
            // but we need to specify it relative to the root prim.

            if (rootPart != null)
            {
                // Avatar is seated on a prim. Send viewer root-relative info.
                vParentID = rootPart.LocalId;   // Viewer parent ID always the root prim.
                SitTargetInfo sitInfo = part.ParentGroup.SitTargetForPart(part.UUID);
                if (sitInfo.Offset != Vector3.Zero)
                {
                    vPos = sitInfo.Offset;  // start with the sit target position
                    if (m_sitTargetCorrectionMode == SitTargetCorrectionMode.Legacy)
                    {
                        vPos = vPos.WithZ(vPos.Z - m_appearance.HipOffset);   // reapply correction
                    }
                    vPos += m_sitTargetCorrectionPrimSpaceOffset + m_sitTargetCorrectionAgentSpaceOffset * sitInfo.Rotation;

                    if (part != rootPart)      // sitting on a child prim
                    {
                        // if the part is rotated compared to the root prim, adjust relative pos/rot
                        vPos *= part.RotationOffset;
                        vPos += part.OffsetPosition;
                        vRot = part.RotationOffset * sitInfo.Rotation;
                    }
                    else
                        vRot = sitInfo.Rotation;
                }
                else
                {
                    // no sit target
                    vPos = VIEWER_DEFAULT_OFFSET;
                    vPos = vPos.WithZ(vPos.Z - m_appearance.HipOffset);
                    // make up a default rotation -- aligned with the prim for now
                    Quaternion defaultRot = Quaternion.Identity;

                    if (part != rootPart)      // sitting on a child prim
                    {
                        // adjust to be relative to root prim
                        vPos *= part.RotationOffset;
                        vPos += part.OffsetPosition;
                        vRot = part.RotationOffset * defaultRot;
                    }
                    else
                        vRot = defaultRot;
                }
            }
        }

        /// <summary>
        /// Send a location/velocity/accelleration update to all agents in scene
        /// </summary>
        public void SendTerseUpdateToAllClients()
        {
            if (m_isChildAgent)
                return;   // the viewers are told nothing of an avatar that has no root here yet (ADR 0045 point 2)

            RefreshPrivacy();   // no update leaves with a position whose zone was not looked at (ADR 0049 point 1)

            m_perfMonMS = Environment.TickCount;

            m_scene.Broadcast(SendTerseUpdateToClient);

            m_scene.StatsReporter.AddAgentTime(Environment.TickCount - m_perfMonMS);
        }

        /// <summary>
        /// The physics actor asks for a terse update (its velocity changed, an avatar hit or left
        /// something): the update carries the actor's position as of now, not as of the scene's
        /// last heartbeat. The scene copies the actor's position into the presence once per
        /// heartbeat (31 ms), so an update sent from the physics step carried a position up to a
        /// heartbeat old with a velocity that was current: an avatar that hit a wall was reported
        /// stopped short of it by up to a heartbeat of its speed (0.24 m at a run), a position the
        /// viewer then keeps, as nothing is sent again while it stands there.
        /// </summary>
        public void SendPhysicsTerseUpdate()
        {
            CopyPositionFromPhysics();
            SendTerseUpdateToAllClients();
        }

        /// <summary>
        /// Brings the presence's position up to the physics actor's, as the heartbeat does, but
        /// without its parcel checks (those stay with the heartbeat, which compares against the
        /// position it saw last).
        /// </summary>
        internal void CopyPositionFromPhysics()
        {
            JoltCharacter pa = PhysicsActor;
            if (pa == null || IsInTransit)
                return;

            Vector3 ppos = pa.Position;
            lock (m_posInfo)
            {
                if (m_posInfo.Parent != null)
                    return;     // seated: the position is relative to the prim

                m_posInfo.SetPosition(ppos.X, ppos.Y, ppos.Z);
            }
        }

        public void SendCoarseLocations(List<Vector3> CoarseLocations, List<UUID> AvatarUUIDs)
        {
            m_perfMonMS = Environment.TickCount;

            DoSendCoarseLocationUpdates(CoarseLocations, AvatarUUIDs);

            m_scene.StatsReporter.AddAgentTime(Environment.TickCount - m_perfMonMS);
        }

        public static void CollectCoarseLocations(Scene scene, out List<Vector3> CoarseLocations, out List<UUID> AvatarUUIDs, out List<UUID> Zones)
        {
            CoarseLocations = new List<Vector3>();
            AvatarUUIDs = new List<UUID>();
            Zones = new List<UUID>();   // the privacy zone of each (ADR 0049 point 2): a viewer is sent the entries of the avatars it may see
            lock (scene.SyncRoot)
            {
                List<ScenePresence> avatars = scene.GetAvatars();
                foreach (ScenePresence avatar in avatars)
                {
                    lock (avatar.m_posInfo)
                    {
                        if (avatar.IsInTransit || avatar.IsDeleted)
                            continue;
                        SceneObjectPart sop = avatar.m_posInfo.Parent;
                        if (sop != null)    // is seated?
                            if (sop.ParentGroup.InTransit)    // and in transit
                                continue;        // skip this one since we don't have a reliable position

                        CoarseLocations.Add(avatar.AbsolutePosition);
                    }
                    AvatarUUIDs.Add(avatar.UUID);
                    Zones.Add(avatar.Privacy.Zone);   // looked at before the lock (Scene.UpdateCoarseLocations)
                }
            }
        }

        private void DoSendCoarseLocationUpdates(List<Vector3> CoarseLocations, List<UUID> AvatarUUIDs)
        {
            m_controllingClient.SendCoarseLocationUpdate(AvatarUUIDs, CoarseLocations);
        }

        public void SendAvatarData(IClientAPI client, bool immediate)
        {
            ulong regionHandle = this.RegionHandle;
            string firstName = this.Firstname;
            string lastName = this.Lastname;
            string grouptitle = this.Grouptitle;
            UUID avatarID = this.UUID;
            uint avatarLocalID = this.LocalId;
            byte[] textureEntry = m_appearance.Texture.GetBytes();
            JoltCharacter physActor = this.PhysicsActor;
            Vector4 collisionPlane = physActor != null ? physActor.CollisionPlane : Vector4.UnitW;

            Vector3 vPos;
            Quaternion vRot;
            uint vParentID;
            RecalcVisualPosition(out vPos, out vRot, out vParentID);

            //m_log.WarnFormat("[SP]: Sending full avatar update for {0} to {1}. Face[0]: {2}, Pos: {3}, Parent: {4}", this.Name, client.Name,
            //    m_appearance.Texture.FaceTextures[0] != null ? m_appearance.Texture.FaceTextures[0].TextureID.ToString() : "null",
            //    vPos, vParentID);

            client.SendAvatarData(regionHandle, firstName, lastName, grouptitle, avatarID,
                            avatarLocalID, vPos, textureEntry, vParentID, vRot, collisionPlane,
                            Velocity, immediate);
            m_scene.StatsReporter.AddAgentUpdates(1);
        }

        /// <summary>
        /// Tell the client for this scene presence what items it should be wearing now
        /// </summary>
        public void SendWearables()
        {   
            ControllingClient.SendWearables(m_appearance.GetWearables().ToArray(), m_appearance.Serial);
        }

        /// <summary>
        ///
        /// </summary>
        public void SendAppearanceToAllOtherAgents()
        {
            m_perfMonMS = Environment.TickCount;

            m_scene.ForEachScenePresence(delegate(ScenePresence scenePresence)
                                         {
                                             if (scenePresence.UUID != UUID)
                                             {
                                                 SendAppearanceToOtherAgent(scenePresence);
                                             }
                                         });
            
            m_scene.StatsReporter.AddAgentTime(Environment.TickCount - m_perfMonMS);
        }

        /// <summary>
        /// Send MY appearance data to ANOTHER different avatar (that isn't this one).
        /// </summary>
        /// <param name="otherAvatar"></param>
        public void SendAppearanceToOtherAgent(ScenePresence otherAvatar)
        {
            //m_log.WarnFormat("[SP]: Sending avatar appearance for {0} to {1}. Face[0]: {2}, Owner: {3}", this.Name, avatar.Name,
            //    m_appearance.Texture.FaceTextures[0] != null ? m_appearance.Texture.FaceTextures[0].TextureID.ToString() : "null", m_appearance.Owner);

            if (!ParcelPrivacy.MaySee(otherAvatar, this))
                return;   // a viewer that may not see the avatar is not told how it looks (ADR 0049 point 2)

            float hover = (this.AgentPrefs != null) ? (float)this.AgentPrefs.HoverHeight : 0.0f;
            otherAvatar.ControllingClient.SendAppearance(m_appearance, new Vector3(0.0f, 0.0f, (float)hover));
        }

        internal void InitialAttachmentRez()
        {
            //retrieve all attachments
            List<AvatarAttachment> attachments = m_appearance.GetAttachments();
            // The live list is cleared so that each item rezzes (an item in it counts as already attached) and is rebuilt as they do. The list the store gets is not that one:
            // a save falls where it falls (the appearance is saved after a delay, from this object; the viewer's own appearance message queues one) and, with the
            // items still to come missing, would overwrite the stored list with what was rebuilt so far. The items not yet processed are held (they are part of what is saved, not of the live
            // list), each released when its turn is done, and what a rez that was cut short leaves is put back (issue #62).
            m_appearance.HoldAttachments(attachments);
            m_appearance.ClearAttachments();
            bool updated = false;

            m_log.DebugFormat("[SCENE PRESENCE]: InitialAttachmentRez for {0} attachments", attachments.Count);

            try
            {
                CachedUserInfo userInfo = m_scene.CommsManager.UserService.GetUserDetails(m_uuid);
                HashSet<UUID> done = new HashSet<UUID>();
                foreach (AvatarAttachment attachment in attachments)
                {
                    if (attachment.ItemID == UUID.Zero || !done.Add(attachment.ItemID))
                    {
                        // no item to rez, or the item was in the list twice and has had its turn
                        m_appearance.ReleaseHeldAttachment(attachment.ItemID);
                        continue;
                    }

                    // intial rez always appends
                    SceneObjectGroup sog =
                        m_scene.RezSingleAttachmentSync(ControllingClient, attachment.ItemID, (uint)attachment.AttachPoint, true);
                    if (sog != null)
                    {
                        updated = true;
                    }
                    else if (userInfo == null || !userInfo.IsItemMissing(attachment.ItemID))
                    {
                        // An attachment that did not rez (the inventory or the asset store was slow or away, a rule refused it) would be dropped from the list for
                        // good, and the resident would find the item in the inventory, not worn, at the next login (issues #62; one of ten came back).
                        // It stays in the list unless the inventory says the item is gone.
                        m_log.WarnFormat("[SCENE PRESENCE]: Attachment item {0} of {1} did not rez at login; it stays in the worn list", attachment.ItemID, m_uuid);
                        m_appearance.SetAttachment(attachment.AttachPoint, true, attachment.ItemID, attachment.AssetID);
                        updated = true;
                    }

                    m_appearance.ReleaseHeldAttachment(attachment.ItemID);
                }
            }
            finally
            {
                m_appearance.ReleaseHeldAttachments();
            }

            if (updated)
            {
                IAvatarFactory ava = m_scene.RequestModuleInterface<IAvatarFactory>();
                if ((ava != null) && ((ControllingClient != null) && ControllingClient.IsActive))
                    ava.UpdateDatabase(ControllingClient.AgentId, Appearance, null, null);
            }
        }

        /// <summary>
        /// Set appearance data (textureentry and slider settings) received from the client
        /// </summary>
        /// <param name="texture"></param>
        /// <param name="visualParam"></param>
        public void SetAppearance(byte[] texture, List<byte> visualParam, WearableCache[] cachedItems, uint serial)
        {
            // A viewer that has not finished baking sends an empty texture entry, and the viewer's own comment says what that means: "the baked
            // texture IDs on the server will be untouched" (llagent.cpp, LLAgent::sendAgentSetAppearance). An empty entry read as a real one would
            // blank every bake the avatar has, the eleven of Bakes on Mesh among them, until the next full message.
            if (texture != null && texture.Length > 0)
            {
                Primitive.TextureEntry textureEnt = new Primitive.TextureEntry(texture, 0, texture.Length);
                m_appearance.SetAppearance(textureEnt, visualParam.ToArray());
            }
            else
            {
                m_appearance.SetVisualParams(visualParam.ToArray());
                m_appearance.SetHeight();
            }
            if (m_appearance.AvatarHeight > 0)
                SetHeight(m_appearance.AvatarHeight);

            Dictionary<UUID, UUID> bakedTextures = new Dictionary<UUID,UUID>();
            foreach (WearableCache cache in cachedItems)
            {
                //V2 changed to send the actual texture index, and not the baked texture index
                int index = cache.TextureIndex >= 5 ? cache.TextureIndex :
                    (int)AppearanceManager.BakeTypeToAgentTextureIndex((BakeType)cache.TextureIndex);

                // Only a baked slot goes into the cache the whole grid reads (a client could name any entry and any cache id), and a cache id is held once.
                if (!AvatarAppearance.IsBakeIndex(index))
                    continue;

                // A slot that holds nothing (the default avatar texture, or no id) is not a bake to remember: the grid would hand it to everyone with that hash.
                if (m_appearance.Texture != null && m_appearance.Texture.FaceTextures[index] != null
                    && m_appearance.Texture.FaceTextures[index].TextureID != UUID.Zero
                    && m_appearance.Texture.FaceTextures[index].TextureID != AppearanceManager.DEFAULT_AVATAR_TEXTURE)
                    bakedTextures[cache.CacheID] = m_appearance.Texture.FaceTextures[index].TextureID;
            }

            // Cof version number.
            m_appearance.Serial = (int)serial;

            if (!this.IsInTransit)
            {
                // Don't update the database with changes while a teleport/crossing is in progress.
                IAvatarFactory ava = m_scene.RequestModuleInterface<IAvatarFactory>();
                if (ava != null)
                {
                    ava.UpdateDatabase(m_uuid, m_appearance, SendAppearanceToAllOtherAgents, bakedTextures);
                }
            }

            if (!m_startAnimationSet)
            {
                UpdateMovementAnimations();
                m_startAnimationSet = true;
            }

            //
            // Handle initial attachment rez.  We need to do this for V1. V2 wants to manage its own
            // but we dont really have a good way to tell its a V2 client.
            //
            if (Interlocked.CompareExchange(ref _attachmentRezCalled, 1, 0) == 0)
            {
                //retrieve all attachments
                CachedUserInfo userInfo = m_scene.CommsManager.UserService.GetUserDetails(m_uuid);
                if (userInfo == null)
                    return;
                // If this is after a login in this region and not done yet, add the initial attachments
                if (ScenePresence.CheckNeedsInitialAttachmentRezAndReset(m_uuid))
                {
                    if (!IsChildAgent && (HasAttachments() == false))
                    {
                        ControllingClient.RunAttachmentOperation(() =>
                        {
                            this.InitialAttachmentRez();
                        });
                    }
                }
            }

            if (!IsBot)
                SendAvatarData(m_controllingClient, false);
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="animations"></param>
        /// <param name="seqs"></param>
        /// <param name="objectIDs"></param>
        public void SendAnimPack(UUID[] animations, int[] seqs, UUID[] objectIDs)
        {
            if (m_isChildAgent)
                return;
            // this should be sent when the initial data is also sent, which matches when culling is ready to send (IsFullyInRegion).
            if (!this.IsFullyInRegion)
            {
//                m_log.WarnFormat("[SCENE PRESENCE]: NOT sending anim pack to {0}: avatar not yet in region.", this.Name);
                return;
            }

//            m_log.WarnFormat("[SCENE PRESENCE]: Sending anim pack to {0}.", this.Name);
            RefreshPrivacy();
            m_scene.Broadcast(
                delegate(ScenePresence observer)
                {
                    // only to the viewers that may see the avatar (ADR 0049 point 2)
                    if (ParcelPrivacy.MaySee(observer, this))
                        observer.ControllingClient.SendAnimations(animations, seqs, m_controllingClient.AgentId, objectIDs);
                });
        }

        public void SendAnimPackToClient(IClientAPI client)
        {
            if (m_isChildAgent)
                return;
            UUID[] animIDs;
            int[] sequenceNums;
            UUID[] objectIDs;

            m_animations.GetArrays(out animIDs, out sequenceNums, out objectIDs);

            client.SendAnimations(animIDs, sequenceNums, m_controllingClient.AgentId, objectIDs);
        }

        

        /// <summary>
        /// Send animation information about this avatar to all clients.
        /// </summary>
        public void SendAnimPack()
        {
            //m_log.Debug("[SCENE PRESENCE]: Sending animation pack to all");
            
            if (m_isChildAgent)
                return;

            UUID[] animIDs;
            int[] sequenceNums;
            UUID[] objectIDs;

            m_animations.GetArrays(out animIDs, out sequenceNums, out objectIDs);

            SendAnimPack(animIDs, sequenceNums, objectIDs);
        }


#endregion

#region Significant Movement Method

        /// <summary>
        /// This checks for a significant movement and sends a courselocationchange update
        /// </summary>
        protected void CheckForSignificantMovement()
        {
            float childAgentUpdateDistance = 32;
            Vector3 pos = _GetPosition(true, true); // check for parcel changes and updates from physics

            if (Util.GetDistanceTo(pos, posLastSignificantMove) > 0.5)
            {
                posLastSignificantMove = pos;
                m_scene.EventManager.TriggerSignificantClientMovement(m_controllingClient);
            }

            if (m_sceneView != null && m_sceneView.UseCulling)
            {
                //Check to see if the agent has moved enough to warrent another culling check
                if ((!IsBot) && (Util.GetDistanceTo(pos, posLastCullCheck) > m_sceneView.DistanceBeforeCullingRequired))
                {
                    posLastCullCheck = pos;
                    m_sceneView.CheckForDistantEntitiesToShow();
                }
                childAgentUpdateDistance = m_sceneView.DistanceBeforeCullingRequired;
            }

            if (Util.GetDistanceTo(pos, m_LastChildAgentUpdatePosition) >= childAgentUpdateDistance)
                SendChildAgentUpdate();
        }

        public void SendChildAgentUpdate()
        {
            Vector3 pos = AbsolutePosition;
            m_LastChildAgentUpdatePosition = m_LastChildAgentUpdatePosition.WithX(pos.X);
            m_LastChildAgentUpdatePosition = m_LastChildAgentUpdatePosition.WithY(pos.Y);
            m_LastChildAgentUpdatePosition = m_LastChildAgentUpdatePosition.WithZ(pos.Z);

            float multiplier = CalculateNeighborBandwidthMultiplier();
            //m_log.Info("[NeighborThrottle]: " + m_scene.GetInaccurateNeighborCount().ToString() + " - m: " + multiplier.ToString());

            ChildAgentDataUpdate cadu = new ChildAgentDataUpdate
            {
                ActiveGroupID = UUID.Zero.Guid,
                AgentID = UUID.Guid,
                alwaysrun = m_setAlwaysRun,
                AVHeight = m_avHeight,
                cameraPosition = new sLLVector3(new Vector3(m_CameraCenter.X, m_CameraCenter.Y, m_CameraCenter.Z)),
                drawdistance = m_DrawDistance,
                GroupAccess = 0,
                Position = new sLLVector3(pos),
                regionHandle = m_scene.RegionInfo.RegionHandle,
                throttles = ControllingClient.GetThrottlesPacked(multiplier),
                Velocity = new sLLVector3(Velocity),
            };
            if (!this.IsBot) // bots don't need IsGod checks
            {
                if (m_scene.Permissions?.IsGod(new UUID(cadu.AgentID)) ?? false)
                {
                    cadu.godlevel = m_godlevel;
                }
            }

            AgentPosition agentpos = new AgentPosition();
            agentpos.CopyFrom(cadu);
            if (!m_isChildAgent)
                agentpos.ParcelPrivacy = Privacy.ToReport();   // the zone this avatar is in and its parcel's avatar sound options: the neighbours hold it for its child agents (ADR 0049 point 6)

            m_scene.SendOutChildAgentUpdates(agentpos, this);
        }

        // Neighbor regions bandwidth percentage (as float).
        private const float NEIGHBORS_BANDWIDTH_PERCENTAGE = 0.60f;
        private const float MINIMUM_BANDWIDTH_PERCENTAGE = 0.10f;
        private float CalculateNeighborBandwidthMultiplier()
        {
            int innacurateNeighbors = this.m_remotePresences.GetRemotePresenceCount();

            if (innacurateNeighbors != 0)
            {
                //only allow a percentage of our bandwidth to be used for neighbor regions
                float multiplier = NEIGHBORS_BANDWIDTH_PERCENTAGE / (float)innacurateNeighbors;
                return (multiplier < MINIMUM_BANDWIDTH_PERCENTAGE) ? MINIMUM_BANDWIDTH_PERCENTAGE : multiplier;
            }
            else
            {
                return NEIGHBORS_BANDWIDTH_PERCENTAGE;
            }
        }

#endregion
#region Border Crossing Methods

        /// <summary>
        /// Checks to see if the avatar is in range of a border and calls CrossToNewRegion
        /// </summary>
        protected void CheckForBorderCrossing()
        {
            int neighbor = 0;
            Vector3 pos;
            Vector3 pos2;
            float[] fix = new float[2];

            lock (m_posInfo)
            {
                if (IsChildAgent)
                    return;
                if (IsBot)
                    return;
                if (IsInTransit)
                    return;
                if (RideAlongInProgress != null)
                    return;   // its ride's crossing carries it (ADR 0050 point 8): a ride-along holds the lock as any transit does
                if (m_posInfo.Parent != null)
                    return;   // let the prim we're sitting on drag the presence across

                // The position as the physics has it, like the velocity: the scene's copy is made after this check (CheckForSignificantMovement), so it is a heartbeat old,
                // and a crossing read from it starts a heartbeat late (docs/legacy-comparison.md, "Diagnosed").
                Vector3 vel = Velocity;
                JoltCharacter pa = PhysicsActor;
                pos = (pa != null) ? pa.Position : m_posInfo.Position;
                pos2 = pos;

                // This is an emergency position to restore if a crossing fails, so put it a bit safely inside
                m_LastRegionPosition = pos2;
                if (m_LastRegionPosition.X < 1.0f)
                    m_LastRegionPosition = m_LastRegionPosition.WithX(1.0f);
                if (m_LastRegionPosition.Y < 1.0f)
                    m_LastRegionPosition = m_LastRegionPosition.WithY(1.0f);
                if (m_LastRegionPosition.X > 255.0f)
                    m_LastRegionPosition = m_LastRegionPosition.WithX(255.0f);
                if (m_LastRegionPosition.Y > 255.0f)
                    m_LastRegionPosition = m_LastRegionPosition.WithY(255.0f);

                //add frames of interpolation
                float timeStep = 0.0156f * 2.0f; //TODO: This should be based on the phyiscs constant for min timestep
                //the remainder of dynamic interpolation will be done by the receiving side

                pos2 = pos2.WithX(pos2.X + (vel.X * timeStep));
                pos2 = pos2.WithY(pos2.Y + (vel.Y * timeStep));
                pos2 = pos2.WithZ(pos2.Z + (vel.Z * timeStep));
            }
            // Meaty call below so do this outside the lock above.

            ulong neighborHandle = 0;
            SimpleRegionInfo neighborInfo = null;

            // A rider that its ride carries over the line, within the reach and where the neighbour's copy lets it be, starts no crossing of its own: the ride's crossing takes it (ADR 0050 points 5 and 8). Any of the
            // three ending (the ride, the reach, the permission) starts it, in this heartbeat, as for any avatar: the region entered answers it as a walker.
            UpdateRide();
            WarmAccessFacts();
            if (m_ride != null && !Util.IsValidRegionXY(pos2) && MayStayOutside(pos2) && MayStayOutside(pos))
                return;

            // Checks if where it's headed exists a region
            neighbor = FindNeighbourAcrossBorder(pos2, ref fix, ref neighborHandle, ref neighborInfo);

            // Makes sure avatar does not end up outside region
            if (PhysicsActor != null)
            {
                if (neighbor < 0)
                {
                    AbsolutePosition = new Vector3(
                                                    pos.X + 3 * fix[0],
                                                    pos.Y + 3 * fix[1],
                                                    pos.Z);
                    PhysicsActor.ClearCarriedVelocity();     // bounced back from an edge with no neighbour: as a teleport
                }
            }

            // Makes sure avatar does not end up outside region
            if (PhysicsActor != null)
            {
                if (neighbor > 0)
                {
                    pos2 = pos2.WithX(pos2.X + fix[0]);
                    pos2 = pos2.WithY(pos2.Y + fix[1]);

                    Interlocked.Increment(ref m_crossingsStartedByPosition);
                    CrossToNewRegion(neighborHandle, neighborInfo, pos2);
                }
            }
        }

        /// <summary>
        /// Where a position the avatar is headed to lies in relation to this region: 0 when it is inside, the direction (<see cref="Cardinals"/>) of the neighbour when it is outside and there is a region there, and
        /// the same direction negated when it is outside and there is none (<c>HaveNeighbor</c>). Shared by the root's crossing (<see cref="CheckForBorderCrossing"/>) and the held avatar on foot's (ADR 0048 point 12).
        /// </summary>
        private int FindNeighbourAcrossBorder(Vector3 pos2, ref float[] fix, ref ulong neighborHandle, ref SimpleRegionInfo neighborInfo)
        {
            int neighbor = 0;
            if (pos2.X < 0)
            {
                if (pos2.Y < Constants.OUTSIDE_REGION_NEGATIVE_EDGE)
                    neighbor = HaveNeighbor(Cardinals.SW, ref fix, ref neighborHandle, ref neighborInfo);
                else if (pos2.Y >= Constants.OUTSIDE_REGION)
                    neighbor = HaveNeighbor(Cardinals.NW, ref fix, ref neighborHandle, ref neighborInfo);
                else
                    neighbor = HaveNeighbor(Cardinals.W, ref fix, ref neighborHandle, ref neighborInfo);
            }
            else if (pos2.X >= Constants.OUTSIDE_REGION)
            {
                if (pos2.Y < Constants.OUTSIDE_REGION_NEGATIVE_EDGE)
                    neighbor = HaveNeighbor(Cardinals.SE, ref fix, ref neighborHandle, ref neighborInfo);
                else if (pos2.Y >= Constants.OUTSIDE_REGION)
                    neighbor = HaveNeighbor(Cardinals.NE, ref fix, ref neighborHandle, ref neighborInfo);
                else
                    neighbor = HaveNeighbor(Cardinals.E, ref fix, ref neighborHandle, ref neighborInfo);
            }
            else if (pos2.Y < Constants.OUTSIDE_REGION_NEGATIVE_EDGE)
            {
                neighbor = HaveNeighbor(Cardinals.S, ref fix, ref neighborHandle, ref neighborInfo);
            }
            else if (pos2.Y >= Constants.OUTSIDE_REGION)
            {
                neighbor = HaveNeighbor(Cardinals.N, ref fix, ref neighborHandle, ref neighborInfo);
            }

            return neighbor;
        }

        protected int HaveNeighbor(Cardinals car, ref float[] fix, ref ulong neighborHandle, ref SimpleRegionInfo neighborInfo)
        {
            uint neighbourx = m_scene.RegionInfo.RegionLocX;   // the scene's own record: the presence of a child (a provisional avatar's) has not been given its region's
            uint neighboury = m_scene.RegionInfo.RegionLocY;

            float fixX = 0;
            float fixY = 0;

            int dir = (int)car;

            if (dir > 1 && dir < 5) //Heading East
            {
                neighbourx++;
                fixX -= (float)Constants.RegionSize;
            }
            else if (dir > 5) // Heading West
            {
                neighbourx--;
                fixX += (float)Constants.OUTSIDE_REGION_POSITIVE_EDGE;
            }

            if (dir < 3 || dir == 8) // Heading North
            {
                neighboury++;
                fixY -= (float)Constants.RegionSize;
            }
            else if (dir > 3 && dir < 7) // Heading Sout
            {
                neighboury--;
                fixY += (float)Constants.OUTSIDE_REGION_POSITIVE_EDGE;
            }

            neighborHandle = Util.RegionHandleFromLocation(neighbourx, neighboury);
            neighborInfo = m_scene.RequestNeighbouringRegionInfo(neighborHandle);

            if (neighborInfo == null)
            {

                fix[0] = (float)(int)(m_scene.RegionInfo.RegionLocX - neighbourx);
                fix[1] = (float)(int)(m_scene.RegionInfo.RegionLocY - neighboury);
                
                return dir * (-1);
            }
            else
            {
                fix[0] = fixX;
                fix[1] = fixY;
                return dir;
            }
        }

        /// <summary>
        /// Moves the agent outside the region bounds
        /// Tells neighbor region that we're crossing to it
        /// If the neighbor accepts, remove the agent's viewable avatar from this scene
        /// set them to a child agent.
        /// </summary>
        protected void CrossToNewRegion(ulong neighborHandle, SimpleRegionInfo neighborInfo, Vector3 positionInNewRegion)
        {
            ulong started = Util.GetLongTickCount();

            lock (m_posInfo)    // SetInTransit and AbsolutePosition will grab this
            {
                if (PhysicsActor == null)
                {
                    //when a user is crossing on a border due to being attached to a moving object
                    //they will have no physics actor. This is our signal to let the object
                    //do the crossing for us
                    return;
                }
            }

            m_scene.CrossWalkingOrFlyingAgentToNewRegion(this, neighborHandle, neighborInfo, positionInNewRegion);

            m_log.InfoFormat("[SCENE]: Crossing for avatar took {0} ms for {1}.", Util.GetLongTickCount()-started, this.Name);
        }

        public Task CrossIntoNewRegionWithGroup(SceneObjectGroup sceneObjectGroup, SceneObjectPart part, ulong newRegionHandle)
        {
            return m_scene.CrossSittingAgentToNewRegion(this, sceneObjectGroup, part, newRegionHandle);
        }

        // Figure out if this agent is supposed to have a physics actor or not

        public void Reset(SimpleRegionInfo destinationRegion)
        {
            m_scene.SendKillObject(m_localId, destinationRegion);
            ResetAnimations();
        }

        public void ResetAnimations()
        {
            bool bSitting = (m_posInfo.Parent != null);
            m_animations.Clear(bSitting);
        }

#endregion

        /// <summary>
        /// This allows the Sim owner the abiility to kick users from their sim currently.
        /// It tells the client that the agent has permission to do so.
        /// </summary>
        public void GrantGodlikePowers(UUID agentID, UUID sessionID, UUID token, bool godStatus)
        {
            if (godStatus)
            {
                // For now, assign god level 200 to anyone
                // who is granted god powers, but has no god level set.
                //
                UserProfileData profile = m_scene.CommsManager.UserService.GetUserProfile(agentID);
                if (profile.GodLevel > 0)
                    m_godlevel = profile.GodLevel;
                else
                    m_godlevel = 200;
            }
            else
            {
                m_godlevel = 0;
            }

            ControllingClient.SendAdminResponse(token, (uint)m_godlevel);
        }

#region Child Agent Updates

        public void ChildAgentDataUpdate(AgentData cAgentData)
        {
            // m_log.Debug("[SCENE PRESENCE]: >>> ChildAgentDataUpdate <<< " + Scene.RegionInfo.RegionName);
            if (!IsChildAgent)
                return;

            CopyFrom(cAgentData);
        }

        private ulong _childAgentUpdateTime = 0;
        private float m_crossingSuspendedMilliseconds;

        /// <summary>The clock (milliseconds) the time since a child agent update was received is read from; tests set a fixed one.</summary>
        internal Func<ulong> CrossingClock = Util.GetLongTickCount;

        public void ChildAgentDataUpdate2(AgentData cAgentData)
        {
            if (!IsChildAgent)
                return;

            _childAgentUpdateTime = cAgentData.AgentDataCreatedOn;
            if ((cAgentData.LocomotionFlags & (AgentLocomotionFlags.Crossing | AgentLocomotionFlags.Teleport)) != 0)
            {
                // A new crossing or teleport of the avatar to this region: what it passed on earlier is over. The pointer is kept aside, for a hold that this update leads to and that is then cancelled (ScenePresence.Held.cs).
                lock (m_posInfo)
                {
                    bool wasPassedOn = m_passedOn;
                    m_passedOn = false;
                    ForwardPointer removed = m_scene.ForwardPointers.Remove(UUID);
                    if (removed != null || wasPassedOn)
                    {
                        m_forgottenPointer = removed;
                        m_forgottenPassedOn = wasPassedOn || removed != null;
                    }
                }
            }
            m_crossingSuspendedMilliseconds = (cAgentData.LocomotionFlags & AgentLocomotionFlags.Crossing) != 0 ? cAgentData.SuspendedMilliseconds : 0f;
            CopyFrom(cAgentData);
        }

        private static Vector3 NO_POSITION = new Vector3(-1, -1, -1);
        /// <summary>
        /// This updates important decision making data about a child agent
        /// The main purpose is to figure out what objects to send to a child agent that's in a neighboring region
        /// </summary>
        public void ChildAgentPositionUpdate(AgentPosition cAgentData, uint tRegionX, uint tRegionY, uint rRegionX, uint rRegionY)
        {
            // m_log.Warn("[SCENE PRESENCE]: >>> ChildAgentPositionUpdate (" + rRegionX + "," + rRegionY+") at "+cAgentData.Position.ToString());
            int shiftx = ((int)rRegionX - (int)tRegionX) * (int)Constants.RegionSize;
            int shifty = ((int)rRegionY - (int)tRegionY) * (int)Constants.RegionSize;

            // m_log.ErrorFormat("[SCENE PRESENCE]: SP.ChildAgentPositionUpdate for R({0},{1}) T({2},{3}) at {4}+{5},{6}+{7},{8}",
            //          rRegionX.ToString(), rRegionY.ToString(), tRegionX.ToString(), tRegionY.ToString(),
            //          cAgentData.Position.X.ToString(), shiftx.ToString(), cAgentData.Position.Y.ToString(), shifty, cAgentData.Position.Z.ToString());

            if (!IsChildAgent)
            {
                m_log.Error("[SCENE PRESENCE]: ChildAgentPositionUpdate is NOT child agent - refused.");
                return;
            }
            if (IsInTransit)
            {
                m_log.Info("[SCENE PRESENCE]: ChildAgentPositionUpdate while in transit - ignored.");
                return;
            }

            // The zone the root region says its avatar is in (ADR 0049 point 6): none is the open zone, as an update of a region of the previous minor says. A change is applied at once: this region shows
            // the viewer what its zone allows from this moment.
            ReportPrivacy(cAgentData.ParcelPrivacy == null ? null : PrivacyRecord.FromReport(cAgentData.ParcelPrivacy));
            if (cAgentData.Position != NO_POSITION) // if valid, use it.
            {
                lock (m_posInfo)
                {
                    // if (cAgentData.Position.CompareTo(m_posInfo.m_pos) != 0)
                    //    m_log.Warn("[SCENE PRESENCE]: >>> ChildAgentPositionUpdate (" + rRegionX + "," + rRegionY + ") at " + cAgentData.Position.ToString());
                    if (m_posInfo.Parent != null)
                    {
                        m_log.InfoFormat("[SCENE PRESENCE]: ChildAgentPositionUpdate move to {0} refused for agent already sitting at {1}.",
                                        cAgentData.Position.ToString(), cAgentData.Position.ToString());
                        return;
                    }
                    AbsolutePosition = new Vector3(cAgentData.Position.X + shiftx, cAgentData.Position.Y + shifty, cAgentData.Position.Z);
                }
            }

            // Do this after updating the position!
            m_DrawDistance = cAgentData.Far;    // update the SP draw distance *before* checking culling
            if (m_sceneView != null && m_sceneView.UseCulling)
            {
                //Check for things that may have just entered the draw distance of the user
                m_sceneView.CheckForDistantEntitiesToShow();
            }

            m_CameraCenter = new Vector3(cAgentData.Center.X + shiftx, cAgentData.Center.Y + shifty, cAgentData.Center.Z);

            m_avHeight = cAgentData.Size.Z;
            //SetHeight(cAgentData.AVHeight);

            if ((cAgentData.Throttles != null) && cAgentData.Throttles.Length > 0)
                ControllingClient.SetChildAgentThrottle(cAgentData.Throttles);
        }

        /// <summary>
        /// Returns this presense's raw stored position or position offset
        /// </summary>
        /// <returns></returns>
        public Vector3 GetRawPosition()
        {
            lock (m_posInfo)
            {
                return m_posInfo.Position;
            }
        }

        public void CopyToForRootAgent(AgentData cAgent)
        {
            cAgent.AgentID = UUID;
            cAgent.RegionHandle = m_scene.RegionInfo.RegionHandle;

            lock (m_posInfo)
            {
                // m_log.WarnFormat("[PRESENCE]: CopyToForRootAgent for {0} position {1} was {2}", cAgent.AgentID, m_posInfo.Position, cAgent.Position);

                cAgent.AvatarAsAPrim = !AvatarMovesWithPart;    // default (false) in protocol is legacy value (AvatarMovesWithPart==true).

                cAgent.Position = m_posInfo.Position;
                cAgent.Velocity = Velocity;
                cAgent.Center = m_CameraCenter;
                cAgent.Size = new Vector3(0, 0, m_avHeight);
                cAgent.AtAxis = m_CameraAtAxis;
                cAgent.LeftAxis = m_CameraLeftAxis;
                cAgent.UpAxis = m_CameraUpAxis;

                cAgent.Far = m_DrawDistance;

                cAgent.HeadRotation = m_headrotation;
                cAgent.BodyRotation = m_bodyRot;
                cAgent.ControlFlags = m_AgentControlFlags;
                cAgent.AlwaysRun = m_setAlwaysRun;

                // An avatar in transit has been given no update to apply, but the viewer went on sending: the freshest of what it said goes in the update (ADR 0045 point 3, handoff brief 63c-2).
                ControlsSnapshot kept = TakeKeptControlsForUpdate();
                if (kept != null)
                {
                    cAgent.HeadRotation = kept.HeadRotation;
                    cAgent.BodyRotation = kept.BodyRotation;
                    cAgent.ControlFlags = kept.ControlFlags;
                    cAgent.Center = kept.CameraCenter;
                    cAgent.AtAxis = kept.CameraAtAxis;
                    cAgent.LeftAxis = kept.CameraLeftAxis;
                    cAgent.UpAxis = kept.CameraUpAxis;
                    cAgent.Far = kept.Far;
                }

                if (m_posInfo.Parent != null)
                {
                    cAgent.SatOnPrimOffset = m_posInfo.Position;
                    cAgent.SatOnPrim = m_posInfo.Parent.UUID;
                    cAgent.SatOnGroup = m_posInfo.Parent.ParentGroup.UUID;
                }
            }

            // Throttles
            cAgent.Throttles = ControllingClient.GetThrottlesPacked(1.0f);

            cAgent.PresenceFlags = 0;
            if (ControllingClient.NeighborsRange == 1)
                cAgent.PresenceFlags |= (ulong)PresenceFlags.LimitNeighbors;
            if (ControllingClient.DebugCrossings)
                cAgent.PresenceFlags |= (ulong)PresenceFlags.DebugCrossings;
            if (m_seatedByScript && cAgent.SatOnPrim != UUID.Zero)
                cAgent.PresenceFlags |= (ulong)PresenceFlags.SeatedByScript;   // optional: a region of 10.0.x ignores the bit (ADR scripting/0008 point 9)
            if (m_scene.Permissions.IsGod(cAgent.AgentID))
                cAgent.GodLevel = (byte)m_godlevel;
            else 
                cAgent.GodLevel = (byte) 0;

            cAgent.Appearance = new AvatarAppearance(m_appearance);
            cAgent.AgentPrefs = new AgentPreferencesData(m_agentPrefs);

            // Animations
            try
            {
                cAgent.Anims = m_animations.ToArray();
            }
            catch { }
            cAgent.AnimationOverrides = m_animationOverrides.ToArray();   // null with none: the message has no field

            List<RemotePresenceInfo> presInfo 
                = new List<RemotePresenceInfo>(m_remotePresences.GetRemotePresenceList().Select((AvatarRemotePresence pres) => { return pres.PresenceInfo; }));

            //add THIS presence since on another sim it will be remote
            presInfo.Add(new RemotePresenceInfo { CapsPath = m_connection.CircuitData.CapsPath, RegionInfo = m_scene.RegionInfo });

            cAgent.RemoteAgents = presInfo;

            JoltCharacter pa = PhysicsActor;
            if (pa != null)
            {
                cAgent.ConstantForces = pa.ConstantForce;
                cAgent.ConstantForcesAreLocal = pa.ConstantForceIsLocal;

                // What its controls do not give it crosses too (ADR 0050 point 9). Zero is not written, and a region of the previous minor ignores it.
                if (cAgent.SatOnPrim == UUID.Zero)
                {
                    cAgent.OwnVelocity = pa.CrossingOwnVelocity;
                    cAgent.FloorVelocity = pa.CrossingFloorVelocity;
                    FillRide(cAgent);   // the link set it stands on and where on it (ADR 0050 point 2): nothing when it rides nothing
                }
            }

            //group data
            List<AgentGroupData> groupPowers = m_controllingClient.GetAllGroupPowers();
            if (groupPowers != null && groupPowers.Count > 0)
            {
                cAgent.Groups = groupPowers.ToArray();
            }

            cAgent.ActiveGroupID = m_controllingClient.ActiveGroupId;
        }

        /// <summary>
        /// An update that expects a release call (it names a callback) names the region the avatar came from: this region resolves it now, while the grid server is there to ask, and keeps its own
        /// record for the release. A region that is already a known neighbour costs nothing; any other is asked about in the background, so the update is not held up by the grid server.
        /// </summary>
        private bool GroupRefreshIsDue()
        {
            long now = Environment.TickCount64;
            if (m_lastGroupRefresh != long.MinValue && now - m_lastGroupRefresh < (long)GroupRefreshInterval.TotalMilliseconds)
                return false;
            m_lastGroupRefresh = now;
            return true;
        }

        internal void ExpectRelease(ulong regionHandle, string callbackUri)
        {
            m_rootRegionHandle = regionHandle;
            m_callbackURI = callbackUri;
            m_callbackTime = Util.GetLongTickCount();
            m_departingRegion = null;
            if (IsBot || String.IsNullOrEmpty(callbackUri) || regionHandle == 0)
                return;

            SimpleRegionInfo known = m_scene.GetKnownRegion(regionHandle);
            if (known != null)
            {
                m_departingRegion = known;
                return;
            }

            Util.FireAndForget(delegate (object o)
            {
                SimpleRegionInfo resolved = m_scene.ResolveRegisteredRegion(regionHandle);
                if (m_rootRegionHandle == regionHandle)
                    m_departingRegion = resolved;
            });
        }

        public void CopyFrom(AgentData cAgent)
        {
            SceneObjectPart satOnPart = null;
            if (cAgent.SatOnPrim != UUID.Zero)
                satOnPart = m_scene.GetSceneObjectPart(cAgent.SatOnPrim);

            AvatarMovesWithPart = !cAgent.AvatarAsAPrim;    // default (false) in protocol is legacy value (AvatarMovesWithPart==true).

            ExpectRelease(cAgent.RegionHandle, cAgent.CallbackURI);

            lock(m_posInfo)
            {
                // The update is the word on this avatar's seating: a mark left from an earlier ride (a hold that was cancelled or passed on) is not part of it, whichever branch follows.
                ClearSeatMark();

                // Now handle position info first, and other quick fields inside the lock
                if (satOnPart != null)
                {
                    m_arrivalRide = UUID.Zero;   // a seated avatar rides what it sits on: seated riders keep today's rules
                    m_requestedSitTargetID = satOnPart.LocalId;
                    m_requestedSitTargetUUID = cAgent.SatOnPrim;
                    m_requestedSitTargetOffset = cAgent.SatOnPrimOffset;
                    m_arrivingSeatedByScript = (cAgent.PresenceFlags & (ulong)PresenceFlags.SeatedByScript) != 0;   // restored when the avatar is seated again (ContinueSitAsRootAgent)

                    if (cAgent.Anims == null || cAgent.Anims.Length == 0)
                    {
                        UUID animID = m_controllingClient.GetDefaultAnimation("SIT");
                        this.AddAnimation(animID, m_requestedSitTargetUUID);
                    }
                    m_posInfo.Set(cAgent.SatOnPrimOffset, satOnPart, satOnPart.AbsolutePosition);
                }
                else
                {
                    cAgent.SatOnGroup = UUID.Zero;
                    m_requestedSitTargetID = 0;
                    m_requestedSitTargetUUID = UUID.Zero;
                    m_arrivingSeatedByScript = false;
                    m_posInfo.Set(cAgent.Position, null, Vector3.Zero);
                    m_arrivalRide = cAgent.StandingOnGroup;   // put on at the provisional root (BeginProvisionalRoot), if it is there
                    m_arrivalPlace = cAgent.StandingOffset;
                }

                // Velocity = Vector3.Zero;
                Velocity = cAgent.Velocity;

                m_headrotation = cAgent.HeadRotation;
                m_bodyRot = cAgent.BodyRotation;
                HeadingOf(m_bodyRot);   // the heading a crossing keeps, for the rotation that gives none
                m_AgentControlFlags = cAgent.ControlFlags; 
                m_avHeight = cAgent.Size.Z;

                m_CameraCenter = cAgent.Center;
                m_CameraAtAxis = cAgent.AtAxis;
                m_CameraLeftAxis = cAgent.LeftAxis;
                m_CameraUpAxis = cAgent.UpAxis;

                m_DrawDistance = cAgent.Far;

                m_setAlwaysRun = cAgent.AlwaysRun;

                m_restoredConstantForce = cAgent.ConstantForces;
                m_restoredConstantForceIsLocal = cAgent.ConstantForcesAreLocal;
                m_restoredOwnVelocity = cAgent.OwnVelocity;
                m_restoredFloorVelocity = cAgent.FloorVelocity;
            }
            if ((cAgent.Throttles != null) && cAgent.Throttles.Length > 0)
                ControllingClient.SetChildAgentThrottle(cAgent.Throttles);

            ControllingClient.DebugCrossings = (cAgent.PresenceFlags & (ulong)PresenceFlags.DebugCrossings) != 0;
            ControllingClient.NeighborsRange = ((cAgent.PresenceFlags & (ulong)PresenceFlags.LimitNeighbors) != 0) ? 1U : 2U;

            // The god level in the message is the sender's word: it is kept only for an account the permissions module says is a god, and only up to the level the user server has for it.
            // An account the user server cannot produce is no god (handoff brief 64 stage b, item 2).
            if (m_scene.Permissions.IsGod(cAgent.AgentID))
            {
                UserProfileData godProfile = m_scene.CommsManager.UserService.GetUserProfile(cAgent.AgentID);
                m_godlevel = godProfile == null ? 0 : Math.Min((float)cAgent.GodLevel, (float)godProfile.GodLevel);
            }

            m_appearance = new AvatarAppearance(cAgent.Appearance);
            m_agentPrefs = new AgentPreferencesData(cAgent.AgentPrefs);

            // Animations
            try
            {
                m_animations.Clear(cAgent.SatOnGroup != UUID.Zero);
                m_animations.FromArray(cAgent.Anims);
            }
            catch {  }
            // A region of the previous minor sends none: the avatar then has none here (ADR 0047).
            m_animationOverrides.Restore(cAgent.AnimationOverrides);

            // The group powers in the message are the sender's word and are never applied: this region's own groups service gave the client its table (when it connected). The active group the
            // message names is taken only when the avatar is a member, with the powers the service gave; an avatar who joined a moment ago is found by one re-read (handoff brief 64 stage b, item 2).
            if (cAgent.ActiveGroupID != UUID.Zero)
            {
                ulong? powers = m_controllingClient.GetGroupPowersOrNull(cAgent.ActiveGroupID);
                if (powers == null && GroupRefreshIsDue())
                {
                    // A read of the groups database: at most one per GroupRefreshInterval for this avatar, and a failure of it (the table is only replaced once a read has succeeded) keeps the table
                    // the client has and does not fail the rest of the update.
                    try
                    {
                        m_controllingClient.RefreshGroupMembership();
                        powers = m_controllingClient.GetGroupPowersOrNull(cAgent.ActiveGroupID);
                    }
                    catch (Exception e) when (!(e is OutOfMemoryException))
                    {
                        m_log.WarnFormat("[SCENE PRESENCE]: The group membership of {0} could not be re-read for a child agent update ({1}): the table it has is kept", UUID, e.GetType().Name);
                    }
                }

                if (powers != null)
                    m_controllingClient.SetActiveGroupInfo(new AgentGroupData(cAgent.ActiveGroupID, powers.Value, false));
                else
                    m_log.InfoFormat("[SCENE PRESENCE]: The active group in the child agent update of {0} is not one the groups service has the avatar in: not taken", UUID);
            }

            m_serializedAttachmentData = cAgent.SerializedAttachments;
            // At most as many entries as attachments are considered (RemoteObjectRules.MaxAttachments).
            m_attachmentsStoppedBySender = cAgent.AttachmentStoppedMilliseconds != null && cAgent.AttachmentStoppedMilliseconds.Count > RemoteObjectRules.MaxAttachments
                ? cAgent.AttachmentStoppedMilliseconds.GetRange(0, RemoteObjectRules.MaxAttachments)
                : cAgent.AttachmentStoppedMilliseconds;
            if (cAgent.SerializedAttachments != null)
                m_attachmentsReceivedTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
            m_locomotionFlags = cAgent.LocomotionFlags;

            if (cAgent.RemoteAgents != null && !IsBot)
            {
                m_remotePresences.SetInitialPresences(cAgent.RemoteAgents);
            }
        }

#endregion Child Agent Updates

        /// <summary>
        /// Handles part of the PID controller function for moving an avatar.
        /// </summary>
        public override void UpdateMovement()
        {
            lock (m_forcesList)
            {
                if (_nudgeStart != 0 && (uint)Environment.TickCount - _nudgeStart >= _nudgeDuration)
                {
                    //the nudge is over
                    m_forcesList.Add(Vector3.Zero);
                    _nudgeStart = 0;
                }

                if (m_forcesList.Count > 0)
                {
                    for (int i = 0; i < m_forcesList.Count; i++)
                    {
                        Vector3 force = m_forcesList[i];

                        m_updateflag = true;
                        try
                        {
                            movementvector = force;
                            Velocity = movementvector;
                        }
                        catch (NullReferenceException)
                        {
                            // Under extreme load, this returns a NullReference Exception that we can ignore.
                            // Ignoring this causes no movement to be sent to the physics engine...
                            // which when the scene is moving at 1 frame every 10 seconds, it doesn't really matter!
                        }
                    }

                    m_forcesList.Clear();
                }
            }
        }

        static ScenePresence()
        {
            Primitive.TextureEntry textu = AvatarAppearance.GetDefaultTexture();
            DefaultTexture = textu.GetBytes();
            
        }

        public override void SetText(string text, Vector3 color, double alpha)
        {
            throw new Exception("Can't set Text on avatar.");
        }

        /// <summary>
        /// Adds a physical representation of the avatar to the Physics plugin
        /// </summary>
        public void AddToPhysicalScene(bool isFlying, JoltPrim rideOn = null)
        {
            if (PhysicsActor != null)
            {
                DumpDebug("AddToPhysicalScene(existing)", "n/a");
                RemoveFromPhysicalScene();
            }
            DumpDebug("AddToPhysicalScene(clean)", "n/a"); 

            JoltScene scene = m_scene.PhysicsScene;

            LibreMetaverse.Vector3 pVec =
                new LibreMetaverse.Vector3(AbsolutePosition.X, AbsolutePosition.Y,
                                    AbsolutePosition.Z);
            LibreMetaverse.Quaternion pRot = Rotation;
            TakeArrivalVelocity(Velocity, out Vector3 command, out Vector3 ownVelocity, out Vector3 floorVelocity);
            JoltCharacter pa = scene.AddAvatar(Firstname + "." + Lastname, pVec, pRot,
                                                new Vector3(0, 0, m_avHeight), isFlying,
                                                command, AvatarMass, AvatarHipHeight, ownVelocity, floorVelocity, rideOn);

            PhysicsActor = pa;

            // The run state lives on the presence (it travels in AgentData.AlwaysRun, and a SetAlwaysRun can arrive before there is a character):
            // a new character is told it, or an avatar that ran drops to walking speed at a region border (brief 63a2).
            pa.SetAlwaysRun = m_setAlwaysRun;
            pa.GroundSitHeld = m_sittingGround;

            pa.OnRequestTerseUpdate += SendPhysicsTerseUpdate;
            pa.OnPositionUpdate += new PositionUpdate(m_physicsActor_OnPositionUpdate);
            pa.OnCollisionUpdate += PhysicsCollisionUpdate;
            pa.SubscribeCollisionEvents(1000);
            pa.LocalID = LocalId;

            pa.AddForce(m_restoredConstantForce, m_restoredConstantForceIsLocal ? ForceType.ConstantLocalLinearForce : ForceType.ConstantGlobalLinearForce);
            m_restoredConstantForce = Vector3.Zero;
            m_restoredConstantForceIsLocal = false;

            // We have a new physActor... force agent update
            m_newPhysActorNeedsUpdate = true;
        }

        void m_physicsActor_OnPositionUpdate()
        {
        }

        /// <summary>
        /// What the character of an avatar that arrives from another region is made with (ADR 0050 point 9): the command of its controls, its own velocity and the floor's share of it. The command is the whole velocity less
        /// what is its own: field 6 of the message holds the avatar's velocity as the sender's character reported it, which has all of its own velocity in it (the speed of a floor under its feet too: the report adds what the
        /// floor's carry moved it by). An update with no own velocity (the previous minor, an avatar with none) gives today's seed: the whole velocity is the command. What the update carried is taken once.
        /// </summary>
        private void TakeArrivalVelocity(Vector3 whole, out Vector3 command, out Vector3 own, out Vector3 floor)
        {
            own = m_restoredOwnVelocity;
            floor = m_restoredFloorVelocity;
            m_restoredOwnVelocity = Vector3.Zero;
            m_restoredFloorVelocity = Vector3.Zero;

            command = whole;
            if (own == Vector3.Zero)
            {
                floor = Vector3.Zero;
                return;
            }

            command = whole - own;

            if (m_ride != null)
            {
                // An avatar put on its ride (ADR 0050 point 6): the deck gives its speed each step, and the own velocity the sender reported has that speed in it (the floor's share); seeded as it is the floor would be counted twice.
                // What is left is the avatar's own on the deck, and nothing is taken from a floor.
                own = own - floor.WithZ(0f);
                floor = Vector3.Zero;
            }

            // What is left of a component that is the controls' is what the controls gave; a few centimetres a second is the reported velocity's own noise (the character does not report less than 0.05 m/s of shortfall).
            const float Noise = 0.05f;
            if (Math.Abs(command.X) < Noise) command = command.WithX(0f);
            if (Math.Abs(command.Y) < Noise) command = command.WithY(0f);
            if (Math.Abs(command.Z) < Noise) command = command.WithZ(0f);
        }

        /// <summary>
        /// Causes collision events for the avatar to be sent to the grp
        /// </summary>
        /// <param name="grp"></param>
        public void RegisterGroupToCollisionUpdates(SceneObjectGroup grp)
        {
            lock (m_groupsRegisteredForCollisionEvents)
            {
                if (m_groupsRegisteredForCollisionEvents.Contains(grp.UUID))
                    return;
                m_groupsRegisteredForCollisionEvents.Add(grp.UUID);
            }
        }

        /// <summary>
        /// Stops collision events for the avatar to be sent to the grp
        /// </summary>
        /// <param name="grp"></param>
        public void DeregisterGroupFromCollisionUpdates(SceneObjectGroup grp)
        {
            lock (m_groupsRegisteredForCollisionEvents)
            {
                if (!m_groupsRegisteredForCollisionEvents.Contains(grp.UUID))
                    return;
                m_groupsRegisteredForCollisionEvents.Remove(grp.UUID);
            }
        }

        /// <summary>
        /// Gets a list of all groups that are listening to this avatar's collision events
        /// </summary>
        /// <returns></returns>
        private List<SceneObjectGroup> GetGroupsRegisteredForCollisionUpdates()
        {
            List<SceneObjectGroup> grps = new List<SceneObjectGroup>();

            lock (m_groupsRegisteredForCollisionEvents)
            {
                foreach (UUID id in m_groupsRegisteredForCollisionEvents)
                {
                    SceneObjectPart prt = m_scene.GetSceneObjectPart(id);
                    if (prt == null)
                        continue;
                    if (prt.GetRootPartUUID() == id)
                        grps.Add(prt.ParentGroup);
                }
            }
            return grps;
        }

        // Event called by the physics plugin to tell the avatar about a collision.
        private void PhysicsCollisionUpdate(EventArgs e)
        {
            CollisionEventUpdate collisionData = (CollisionEventUpdate)e;

            List<SceneObjectGroup> attList = this.GetAttachments();
            attList.AddRange(GetGroupsRegisteredForCollisionUpdates());

            switch (collisionData.Type)
            {
                case CollisionEventUpdateType.CollisionBegan:
                    SceneObjectPart part = m_scene.SceneGraph.GetPrimByLocalId(collisionData.OtherColliderLocalId);

                    if (part != null)
                    {
                        HandleDamage(part);
                    }
                    
                    foreach (SceneObjectGroup group in attList)
                    {
                        if (group.WantsCollisionEvents)
                        {
                            group.RootPart.PhysicsCollision(e);
                        }
                    }
                    
                    break;

                case CollisionEventUpdateType.CollisionEnded:
                case CollisionEventUpdateType.LandCollisionBegan:
                case CollisionEventUpdateType.LandCollisionEnded:
                case CollisionEventUpdateType.CharacterCollisionBegan:
                case CollisionEventUpdateType.CharacterCollisionEnded:
                    foreach (SceneObjectGroup group in attList)
                    {
                        if (group.WantsCollisionEvents)
                        {
                            group.RootPart.PhysicsCollision(e);
                        }
                    }
                    break;

                case CollisionEventUpdateType.LandCollisionContinues:
                case CollisionEventUpdateType.CollisionContinues:
                case CollisionEventUpdateType.CharacterCollisionContinues:
                    foreach (SceneObjectGroup group in attList)
                    {
                        if (group.WantsRepeatingCollisionEvents)
                        {
                            group.RootPart.PhysicsCollision(e);
                        }
                    }
                    break;
            }

            UpdateMovementAnimations();
        }

        private void HandleDamage(SceneObjectPart part)
        {
            float starthealth = m_health;
            uint killerObj = 0;

            if (CanBeDamaged)
            {
                m_health -= CalculateDamage(part);

                if (m_health <= 0)
                {
                    killerObj = part.LocalId;
                }

                if (starthealth != m_health)
                {
                    //we can not fire TriggerAvatarKill from this thread because we're 
                    //inside the physics thread and some of the actions that need to 
                    //happen for an avatar kill are physics related. This will cause 
                    //the physics thread to wait on itself
                    Util.FireAndForget(delegate(object o)
                    {
                        ControllingClient.SendHealth(m_health);

                        if (m_health <= 0)
                        {
                            m_scene.EventManager.TriggerAvatarKill(killerObj, this);
                        }
                    });
                }
            }
        }

        private float CalculateDamage(SceneObjectPart part)
        {
            //sort of a guesstimate on a reasonable amount of total force for an instant kill
            const float KILL_FORCE = 3000;

            SceneObjectPart parentPart = part.ParentGroup.RootPart;
            JoltPrim grpActor = parentPart.PhysActor;

            if (grpActor != null)
            {
                float force = Vector3.Mag(grpActor.Velocity) * grpActor.Mass;
                float damage = (force / KILL_FORCE) * 100;

                if (damage < 1.0f) return 0;
                else return damage;
            }

            return 0.0f;
        }

        public void Close()
        {
            m_remotePresences.OnScenePresenceClosed();
            m_remotePresences = null;

            List<SceneObjectGroup> attList = GetAttachments();

            // Save and Delete attachments from scene only if we're a root and not a bot
            if (!IsChildAgent)
            {
                foreach (SceneObjectGroup grp in attList)
                {
                    if (IsBot)
                        m_scene.DeleteAttachment(grp);
                    else
                        m_scene.SaveAndDeleteAttachment(null, grp, grp.GetFromItemID(), grp.OwnerID);
                }
            }

            lock (m_attachments)
            {
                m_attachments.Clear();
            }
            
            m_provisional = null;
            m_arrivalWatch = null;
            m_held = null;
            m_parkedClient = null;
            ReleaseHeldSlotOnce();
            m_characterIsProvisional = false;
            RemoveFromPhysicalScene();

            if (!IsBot)
                m_scene.CommsManager.UserService.UnmakeLocalUser(m_uuid); 
            
            m_closed = true;

            ClearSceneView();
            SceneView.ClearAllTracking();
            m_sceneView = null; // free the reference
            m_controllingClient = null;
        }

        /// <summary>
        /// Ctor used for unit tests only
        /// </summary>
        public ScenePresence(Scene currentRegion, float drawDistance, IClientAPI mockClient)
        {
            m_scene = currentRegion;

            if (DefaultTexture == null)
            {
                Primitive.TextureEntry textu = AvatarAppearance.GetDefaultTexture();
                DefaultTexture = textu.GetBytes();
            }

            m_remotePresences = new AvatarRemotePresences(currentRegion, this);
            m_DrawDistance = drawDistance;
            m_controllingClient = mockClient;
            m_uuid = mockClient.AgentId;
            SetDirectionVectors();
            SetDirectionFlags();
        }

        public IEnumerable<UUID> CollectAttachmentItemIds()
        {
            List<UUID> itemIds = new List<UUID>();
            lock (m_attachments)
            {
                foreach (SceneObjectGroup grp in m_attachments)
                {
                    itemIds.Add(grp.GetFromItemID());
                }
            }

            return itemIds;
        }

        public IEnumerable<UUID> CollectVisibleAttachmentIds()
        {
            List<UUID> itemIds = new List<UUID>();
            lock (m_attachments)
            {
                foreach (SceneObjectGroup grp in m_attachments)
                {
                    if (!grp.IsAttachedHUD)
                        itemIds.Add(grp.UUID);
                }
            }

            return itemIds;
        }


        /// <summary>
        /// Thread safe getting of attachments
        /// </summary>
        /// <returns></returns>
        public List<SceneObjectGroup> GetAttachments()
        {
            List<SceneObjectGroup> grp;
            lock (m_attachments)
            {
                grp = new List<SceneObjectGroup>(m_attachments);
            }

            return grp;
        }

        public void AddAttachment(SceneObjectGroup gobj)
        {
            lock (m_attachments)
            {
                m_attachments.Add(gobj);
            }
        }

        public bool HasAttachments()
        {
            return m_attachments.Count > 0;   
        }

        public bool HasScriptedAttachments()
        {
            lock (m_attachments)
            {
                foreach (SceneObjectGroup gobj in m_attachments)
                {
                    if (gobj != null)
                    {
                        if (gobj.RootPart.Inventory.ContainsScripts())
                            return true;
                    }
                }
            }
            return false;
        }

        public SceneObjectGroup GetAttachmentByItemID(UUID itemID)
        {
            lock (m_attachments)
            {
                foreach (SceneObjectGroup grp in m_attachments)
                {
                    if (grp.GetFromItemID() == itemID)
                        return grp;
                }
            }
            return null;
        }

        public void RemoveAttachment(SceneObjectGroup gobj)
        {
            lock (m_attachments)
            {
                m_attachments.Remove(gobj);
            }
        }

        /// <summary>An agent may activate no group (to clear it) or a group they are in, as their own client knows it.</summary>
        internal static bool MayActivateGroup(IClientAPI client, UUID groupID)
        {
            return groupID == UUID.Zero || (client != null && client.IsGroupMember(groupID));
        }

        public void HandleActivateGroup(IClientAPI remoteClient, UUID groupID)
        {
            if (IsChildAgent)
                return;

            // Defence in depth: the packet handler checks too. A group the agent is not in is not put on their attachments.
            if (!MayActivateGroup(remoteClient, groupID))
                return;

            lock (m_attachments)
            {
                foreach (SceneObjectGroup gobj in m_attachments)
                {
                    if (gobj != null)
                    {
                        gobj.SetGroup(groupID, remoteClient);
                    }
                }
            }
        }

        /// <summary>
        /// Sends a full update for all attachments on us to presence
        /// 
        /// SHOULD ONLY BE CALLED FROM SCENEVIEW
        /// </summary>
        /// <param name="presence"></param>
        public void SendFullUpdateForAttachments(ScenePresence presence)
        {
            if (!ParcelPrivacy.MaySee(presence, this))
                return;   // an attachment takes its wearer's zone (ADR 0049 point 2)

            List<SceneObjectGroup> attachments = GetAttachments();

            // Validate
            foreach (SceneObjectGroup gobj in attachments)
            {
                if (gobj == null)
                    continue;

                if (gobj.IsDeleted)
                    continue;

                if (gobj.IsAttachedHUD)
                    continue;

                //Send an immediate update
                presence.SceneView.SendGroupUpdate(gobj, PrimUpdateFlags.ForcedFullUpdate);
            }
        }

        internal void AttachmentsCrossedToNewRegion()
        {
            List<SceneObjectGroup> attachments = this.GetAttachments();

            foreach (SceneObjectGroup gobj in attachments)
            {
                m_scene.DeleteSceneObject(gobj, true, true, true);
            }

            lock (m_attachments)
            {
                m_attachments.Clear();
            }
        }

        /// <summary>The given attachments, and only those, are deleted from the scene and the presence's list: the old copies a crossing left behind when the avatar has come back with its own.</summary>
        internal void AttachmentsCrossedToNewRegion(List<SceneObjectGroup> only)
        {
            foreach (SceneObjectGroup gobj in only)
            {
                m_scene.DeleteSceneObject(gobj, true, true, true);
            }

            lock (m_attachments)
            {
                foreach (SceneObjectGroup gobj in only)
                    m_attachments.Remove(gobj);
            }
        }

        public List<SceneObjectGroup> CollectAttachmentsForCrossing()
        {
            List<SceneObjectGroup> attachments = new List<SceneObjectGroup>();
            lock (m_attachments)
            {
                // Validate
                foreach (SceneObjectGroup gobj in m_attachments)
                {
                    if (gobj == null || gobj.IsDeleted)
                        continue;

                    // Set the parent localID to 0 so it transfers over properly.
                    gobj.RootPart.SetParentLocalId(0);
                    gobj.RootPart.SavedAttachmentPoint = (byte)gobj.RootPart.AttachmentPoint;
                    gobj.RootPart.SavedAttachmentPos = gobj.RootPart.AttachedPos;
                    gobj.RootPart.SavedAttachmentRot = gobj.RootPart.RotationOffset;

                    attachments.Add(gobj);
                }
            }

            return attachments;
        }

        public void initializeScenePresence(IClientAPI client, RegionInfo region, Scene scene)
        {
            m_controllingClient = client;
            m_regionInfo = region;
            m_scene = scene;
        }

        internal void AddForce(LibreMetaverse.Vector3 force, ForceType ftype)
        {
            var phyActor = PhysicsActor;
            if (phyActor != null)
            {
                phyActor.AddForce(force, ftype);
            }
        }

        internal void AddAngularForce(LibreMetaverse.Vector3 force, ForceType ftype)
        {
            var pa = PhysicsActor;
            if (pa != null)
            {
                pa.AddAngularForce(force, ftype);
            }
        }

        CameraData physActor_OnPhysicsRequestingCameraData()
        {
            return new CameraData { Valid = true, CameraPosition = this.CameraPosition, CameraRotation = this.CameraRotation, MouseLook = this.m_mouseLook,
                                    HeadRotation = this.m_headrotation, BodyRotation = this.m_bodyRot };
        }

        /// <summary>
        /// This function adds the extra controls flags SL supplies in its ScriptControlChange packets to the viewer.
        /// </summary>
        /// <param name="controls">The raw controls request from the script.</param>
        /// <returns>The corresponding full mask with additional nudge flags to pass to the viewer.</returns>
        int AdjustControlsForNudges(int controls)
        {
            if ((controls & (int)ScriptControlled.CONTROL_FWD) != 0)
                controls |= (int)ScriptControlled.CONTROL_NUDGE_AT_POS;
            if ((controls & (int)ScriptControlled.CONTROL_BACK) != 0)
                controls |= (int)ScriptControlled.CONTROL_NUDGE_AT_NEG;
            if ((controls & (int)ScriptControlled.CONTROL_LEFT) != 0)
                controls |= (int)ScriptControlled.CONTROL_NUDGE_LEFT_POS;
            if ((controls & (int)ScriptControlled.CONTROL_RIGHT) != 0)
                controls |= (int)ScriptControlled.CONTROL_NUDGE_LEFT_NEG;
            return controls;
        }

        ///////////////////////////////////////////////////////////////////////////////////////////////
        // These ControlEvents functions below must only be called indirectly through LSLSystemAPI.cs 
        // via TriggerOnReleaseControls, so that the scripts there are also unhooked.
        public void RegisterControlEventsToScript(int controls, int accept, int pass_on, uint Obj_localID, UUID Script_item_UUID)
        {
            this.RegisterControlEventsToScript(-1, 0, controls, accept, pass_on, Obj_localID, Script_item_UUID, false);
        }

        public void RegisterControlEventsToScript(int oldControls, int oldPassOn, int controls, int accept, int pass_on, uint Obj_localID, UUID Script_item_UUID, bool silent)
        {
            ScriptControllers obj = new ScriptControllers();
            obj.ignoreControls = ScriptControlled.CONTROL_ZERO;
            obj.eventControls = ScriptControlled.CONTROL_ZERO;

            obj.itemID = Script_item_UUID;
            obj.objID = Obj_localID;

            SceneObjectPart part = m_scene.GetSceneObjectPart(Obj_localID);
            if (part == null)
            {
                m_log.ErrorFormat("[SCENE PRESENCE]: Could not register control events to script in object {0}. Object was not found in the scene", Obj_localID);
                return;
            }

            lock (m_scriptedcontrols)
            {
                if (pass_on == 0 && accept == 0)
                {
                    IgnoredControls |= (ScriptControlled)controls;
                    obj.ignoreControls = (ScriptControlled)controls;
                }

                if (pass_on == 0 && accept == 1)
                {
                    IgnoredControls |= (ScriptControlled)controls;
                    obj.ignoreControls = (ScriptControlled)controls;
                    obj.eventControls = (ScriptControlled)controls;
                }
                if (pass_on == 1 && accept == 1)
                {
                    IgnoredControls = ScriptControlled.CONTROL_ZERO;
                    obj.eventControls = (ScriptControlled)controls;
                    obj.ignoreControls = ScriptControlled.CONTROL_ZERO;
                }

                if (pass_on == 1 && accept == 0)
                {
                    IgnoredControls &= ~(ScriptControlled)controls;
                    RemoveScriptFromControlNotifications(Script_item_UUID, part);
                }
                else
                {
                    AddScriptToControlNotifications(Script_item_UUID, part, ref obj);
                }
            }

            if (!silent)
            {
                // SL includes these extra bits if you request FWD/BACK/LEFT/RIGHT
                oldControls = AdjustControlsForNudges(oldControls);
                controls = AdjustControlsForNudges(controls);
                
                if (accept == 0)
                {
                    if (pass_on == 0)   // a=false, p=false
                        ControllingClient.SendTakeControls2(oldControls, false, oldPassOn != 0, ~controls, true, false);
                    else   // false, true
                        ControllingClient.SendTakeControls2(oldControls, false, oldPassOn != 0, ~controls, true, true);
                }
                else
                {
                    if (pass_on == 0)   // a=true, p=false
                        ControllingClient.SendTakeControls2(oldControls, false, oldPassOn != 0, controls, true, false);
                    else   // true, true

                        ControllingClient.SendTakeControls2(oldControls, false, oldPassOn != 0, controls, true, true);
                }
            }
        }

        private void AddScriptToControlNotifications(LibreMetaverse.UUID Script_item_UUID, SceneObjectPart part, ref ScriptControllers obj)
        {
            m_scriptedcontrols[Script_item_UUID] = obj;

            JoltPrim physActor = part.ParentGroup.RootPart.PhysActor;
            if (physActor != null)
            {
                physActor.OnPhysicsRequestingCameraData -= physActor_OnPhysicsRequestingCameraData;
                physActor.OnPhysicsRequestingCameraData += physActor_OnPhysicsRequestingCameraData;
            }
        }

        private void RemoveScriptFromControlNotifications(LibreMetaverse.UUID Script_item_UUID, SceneObjectPart part)
        {
            m_scriptedcontrols.Remove(Script_item_UUID);

            if (part != null)
            {
                JoltPrim physActor = part.ParentGroup.RootPart.PhysActor;
                if (physActor != null)
                {
                    physActor.OnPhysicsRequestingCameraData -= physActor_OnPhysicsRequestingCameraData;
                }
            }
        }

        public void UnRegisterControlEventsToScript(uint Obj_localID, UUID Script_item_UUID)
        {
            UnRegisterControlEventsToScript(Obj_localID, Script_item_UUID, false);
        }

        public void UnRegisterControlEventsToScript(uint Obj_localID, UUID Script_item_UUID, bool silent)
        {
            SceneObjectPart part = m_scene.GetSceneObjectPart(Obj_localID);

            lock (m_scriptedcontrols)
            {
                int controls;
                bool accept;
                bool pass_on;
                if (m_scriptedcontrols.ContainsKey(Script_item_UUID))
                {
                    ScriptControllers takecontrolls = m_scriptedcontrols[Script_item_UUID];

                    if (m_isChildAgent)
                        m_log.InfoFormat("[SCENE PRESENCE]: UnRegisterControlEventsToScript2: Request({0}) from CHILD agent {1}", silent.ToString(), this.UUID.ToString());

                    if (takecontrolls.ignoreControls == ScriptControlled.CONTROL_ZERO)
                    {
                        // the only one with zero ignoreControls is a=true,p=true case
                        controls = (int)takecontrolls.eventControls;
                        accept = true;
                        pass_on = true;
                    } else
                    if (takecontrolls.eventControls == ScriptControlled.CONTROL_ZERO)
                    {
                        // the only one with zero eventControls is a=false,p=false case
                        controls = (int)takecontrolls.ignoreControls;
                        accept = false;
                        pass_on = false;
                    } else {
                        // that only leaves a=true,p=false case
                        controls = (int)takecontrolls.eventControls;    // also in ignoreControls
                        accept = true;
                        pass_on = false;
                    }

                    RemoveScriptFromControlNotifications(Script_item_UUID, part);

                    IgnoredControls = ScriptControlled.CONTROL_ZERO;
                    foreach (ScriptControllers scData in m_scriptedcontrols.Values)
                    {
                        IgnoredControls |= scData.ignoreControls;
                    }
                }
                else
                {
                    // the only one with no m_scriptedcontrols is a=false,p=true
                    controls = 0;
                    accept = false;
                    pass_on = true;
                }

                // SL includes these extra bits if you request FWD/BACK/LEFT/RIGHT
                controls = AdjustControlsForNudges(controls);

                // accept==false sends inverted controls bits
                if (accept == false)
                    controls = ~controls;

                if (!(silent || m_isChildAgent))  // don't notify the viewer if silent or child agent
                {
                    // accept isn't used in this case, always false on release
                    ControllingClient.SendTakeControls(controls, false, pass_on);
                }
            }
        }

        // These ControlEvents functions above must only be called indirectly through LSLSystemAPI.cs 
        // via TriggerOnReleaseControls, so that the scripts there are also unhooked.
        ///////////////////////////////////////////////////////////////////////////////////////////

        public void HandleForceReleaseControls(IClientAPI remoteClient, UUID agentID)
        {
            if (IsChildAgent)
            {
                m_log.Info("[SCENE PRESENCE]: HandleForceReleaseControls: Request from child agent - " + agentID.ToString());
                return;
            }
            List<ScriptControllers> scList;
            lock (m_scriptedcontrols)
            {
                scList = m_scriptedcontrols.Values.ToList<ScriptControllers>();
            }

            bool found = false;
            foreach (ScriptControllers scData in scList)
            {
                TaskInventoryItem item = null;
                SceneObjectPart part = m_scene.GetSceneObjectPart(scData.objID);
                if (part != null)
                    item = part.Inventory.GetInventoryItem(scData.itemID);
                if (item != null)
                {
                    TriggerOnReleaseControls(this, part, item, false);  // // handler checks first param for match
                    found = true;   // found at least one set of controls to release
                }
            }

            if (!SeatRefusesToLetGo())   // the controls above are released either way; a seat that holds the avatar keeps it (ADR scripting/0008 point 5)
                StandUp(false, true); // SL stands up the user on a forced controls release

            if (!found) // fail-safe... do *something* when this is called.
                ControllingClient.SendTakeControls2(-1, false, false, -1, false, true);
        }

        /// <summary>
        /// This function sends a new release/take combo packet for each script that has controls in a sat-upon prim.
        /// </summary>
        /// <param name="remoteClient"></param>
        /// <param name="agentID"></param>
        public void ResendVehicleControls()
        {
            // A held avatar's viewer is not attached to be sent it: it is sent at the takeover (ADR 0048 point 4).
            if (DeferResendVehicleControls())
                return;
            if (IsChildAgent)
            {
                m_log.Info("[SCENE PRESENCE]: ResendVehicleControls: Request from child agent - " + this.UUID.ToString());
                return;
            }
            List<ScriptControllers> scList;
            lock (m_scriptedcontrols)
            {
                scList = m_scriptedcontrols.Values.ToList<ScriptControllers>();
            }

            foreach (ScriptControllers scData in scList)
            {
                TaskInventoryItem item = null;
                SceneObjectPart part = m_scene.GetSceneObjectPart(scData.objID);
                if (part != null)
                    item = part.Inventory.GetInventoryItem(scData.itemID);
                if (item != null)
                {
                    if ((item.PermsGranter == this.UUID) && (scData.eventControls == scData.ignoreControls))    // true,false case
                    {
                        int controls = AdjustControlsForNudges((int)scData.eventControls);
                        this.ControllingClient.SendTakeControls2(controls, false, false, controls, true, false);
                    }
                }
            }
        }

        private uint m_LastControlsTime;
        private uint m_NextControlsTime;
        private uint m_LastControls;

        internal void SendControlToScripts(uint flags)
        {
            ScriptControlled allflags = ScriptControlled.CONTROL_ZERO;

            // The viewers send a stream of control flags repeatedly while there is movement. If no control is active, 
            // viewers send a CONTROL_NONE flag. This logic introduces a small repeat delay in controls to mimic the
            // behavior in SL and thus retain LSL script compatibility.
            //

            // If an active control flag is sent and it has been a while since the last one,
            // begin the delay interval.
            if (flags != (uint)AgentManager.ControlFlags.NONE)
            {
                if (((uint)Environment.TickCount - m_LastControlsTime) > CONTROLS_REPEAT_DELAY)
                {
                    m_NextControlsTime = 0;
                }
                m_LastControlsTime = (uint)Environment.TickCount;
            }

            // Let the first control event through, but set a delay interval.
            if (m_NextControlsTime == 0)
            {
                m_NextControlsTime = (uint)Environment.TickCount + CONTROLS_REPEAT_DELAY;
            }

            // Drop the events until either the delay ends or a different set of flags arrive.
            else if ((uint)Environment.TickCount < m_NextControlsTime && flags == m_LastControls)
            {
                // m_log.DebugFormat("[SCENE PRESENCE]: Skipped flags={0} now={1} next={2}", (AgentManager.ControlFlags)flags, Environment.TickCount, m_NextControlsTime);
                return;
            }
            m_LastControls = flags;
            // m_log.DebugFormat("[SCENE PRESENCE]: Processed flags={0} now={1} next={2}", (AgentManager.ControlFlags)flags, Environment.TickCount, m_NextControlsTime);

            if (MouseDown)
            {
                allflags = LastCommands & (ScriptControlled.CONTROL_ML_LBUTTON | ScriptControlled.CONTROL_LBUTTON);
                if ((flags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_LBUTTON_UP) != 0 || (flags & unchecked((uint)AgentManager.ControlFlags.AGENT_CONTROL_ML_LBUTTON_UP)) != 0)
                {
                    allflags = ScriptControlled.CONTROL_ZERO;
                    MouseDown = true;
                }
            }

            if ((flags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_ML_LBUTTON_DOWN) != 0)
            {
                allflags |= ScriptControlled.CONTROL_ML_LBUTTON;
                MouseDown = true;
            }
            if ((flags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_LBUTTON_DOWN) != 0)
            {
                allflags |= ScriptControlled.CONTROL_LBUTTON;
                MouseDown = true;
            }

            // find all activated controls, whether the scripts are interested in them or not
            if ((flags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_AT_POS) != 0 || (flags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_NUDGE_AT_POS) != 0)
            {
                allflags |= ScriptControlled.CONTROL_FWD;
            }
            if ((flags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_AT_NEG) != 0 || (flags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_NUDGE_AT_NEG) != 0)
            {
                allflags |= ScriptControlled.CONTROL_BACK;
            }
            if ((flags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_UP_POS) != 0 || (flags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_NUDGE_UP_POS) != 0)
            {
                allflags |= ScriptControlled.CONTROL_UP;
            }
            if ((flags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_UP_NEG) != 0 || (flags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_NUDGE_UP_NEG) != 0)
            {
                allflags |= ScriptControlled.CONTROL_DOWN;
            }
            if ((flags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_LEFT_POS) != 0 || (flags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_NUDGE_LEFT_POS) != 0)
            {
                allflags |= ScriptControlled.CONTROL_LEFT;
            }
            if ((flags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_LEFT_NEG) != 0 || (flags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_NUDGE_LEFT_NEG) != 0)
            {
                allflags |= ScriptControlled.CONTROL_RIGHT;
            }
            if ((flags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_YAW_NEG) != 0)
            {
                allflags |= ScriptControlled.CONTROL_ROT_RIGHT;
            }
            if ((flags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_YAW_POS) != 0)
            {
                allflags |= ScriptControlled.CONTROL_ROT_LEFT;
            }
            // optimization; we have to check per script, but if nothing is pressed and nothing changed, we can skip that
            if (allflags != ScriptControlled.CONTROL_ZERO || allflags != LastCommands)
            {
                UUID[] scripts;
                lock (m_scriptedcontrols)
                {
                    // Must not call TriggerControlEvent with thes controls locked (deadlocks with m_items iterations).
                    scripts = new UUID[m_scriptedcontrols.Count];
                    m_scriptedcontrols.Keys.CopyTo(scripts, 0);
                }
                foreach (UUID scriptUUID in scripts)
                {
                    ScriptControllers scriptControlData = m_scriptedcontrols[scriptUUID];
                    ScriptControlled localHeld = allflags & scriptControlData.eventControls;     // the flags interesting for us
                    ScriptControlled localLast = LastCommands & scriptControlData.eventControls; // the activated controls in the last cycle
                    ScriptControlled localChange = localHeld ^ localLast;                        // the changed bits
                    if (localHeld != ScriptControlled.CONTROL_ZERO || localChange != ScriptControlled.CONTROL_ZERO)
                    {
                        // only send if still pressed or just changed
                        m_scene.EventManager.TriggerControlEvent(scriptControlData.objID, scriptUUID, UUID, (uint)localHeld, (uint)localChange);
                    }
                }
            }

            LastCommands = allflags;
        }

        internal static uint RemoveIgnoredControls(uint flags, ScriptControlled Ignored)
        {
            if (Ignored == ScriptControlled.CONTROL_ZERO)
                return flags;
            if ((Ignored & ScriptControlled.CONTROL_BACK) != 0)
                flags &= ~((uint)AgentManager.ControlFlags.AGENT_CONTROL_AT_NEG | (uint)AgentManager.ControlFlags.AGENT_CONTROL_NUDGE_AT_NEG);
            if ((Ignored & ScriptControlled.CONTROL_FWD) != 0)
                flags &= ~((uint)AgentManager.ControlFlags.AGENT_CONTROL_NUDGE_AT_POS | (uint)AgentManager.ControlFlags.AGENT_CONTROL_AT_POS);
            if ((Ignored & ScriptControlled.CONTROL_DOWN) != 0)
                flags &= ~((uint)AgentManager.ControlFlags.AGENT_CONTROL_UP_NEG | (uint)AgentManager.ControlFlags.AGENT_CONTROL_NUDGE_UP_NEG);
            if ((Ignored & ScriptControlled.CONTROL_UP) != 0)
                flags &= ~((uint)AgentManager.ControlFlags.AGENT_CONTROL_NUDGE_UP_POS | (uint)AgentManager.ControlFlags.AGENT_CONTROL_UP_POS);
            if ((Ignored & ScriptControlled.CONTROL_LEFT) != 0)
                flags &= ~((uint)AgentManager.ControlFlags.AGENT_CONTROL_LEFT_POS | (uint)AgentManager.ControlFlags.AGENT_CONTROL_NUDGE_LEFT_POS);
            if ((Ignored & ScriptControlled.CONTROL_RIGHT) != 0)
                flags &= ~((uint)AgentManager.ControlFlags.AGENT_CONTROL_NUDGE_LEFT_NEG | (uint)AgentManager.ControlFlags.AGENT_CONTROL_LEFT_NEG);
            if ((Ignored & ScriptControlled.CONTROL_ROT_LEFT) != 0)
                flags &= ~((uint)AgentManager.ControlFlags.AGENT_CONTROL_YAW_NEG);
            if ((Ignored & ScriptControlled.CONTROL_ROT_RIGHT) != 0)
                flags &= ~((uint)AgentManager.ControlFlags.AGENT_CONTROL_YAW_POS);
            if ((Ignored & ScriptControlled.CONTROL_ML_LBUTTON) != 0)
                flags &= ~((uint)AgentManager.ControlFlags.AGENT_CONTROL_ML_LBUTTON_DOWN);
            if ((Ignored & ScriptControlled.CONTROL_LBUTTON) != 0)
                flags &= ~((uint)AgentManager.ControlFlags.AGENT_CONTROL_LBUTTON_UP | (uint)AgentManager.ControlFlags.AGENT_CONTROL_LBUTTON_DOWN);
                //DIR_CONTROL_FLAG_FORWARD = AgentManager.ControlFlags.AGENT_CONTROL_AT_POS,
                //DIR_CONTROL_FLAG_BACK = AgentManager.ControlFlags.AGENT_CONTROL_AT_NEG,
                //DIR_CONTROL_FLAG_LEFT = AgentManager.ControlFlags.AGENT_CONTROL_LEFT_POS,
                //DIR_CONTROL_FLAG_RIGHT = AgentManager.ControlFlags.AGENT_CONTROL_LEFT_NEG,
                //DIR_CONTROL_FLAG_UP = AgentManager.ControlFlags.AGENT_CONTROL_UP_POS,
                //DIR_CONTROL_FLAG_DOWN = AgentManager.ControlFlags.AGENT_CONTROL_UP_NEG,
                //DIR_CONTROL_FLAG_DOWN_NUDGE = AgentManager.ControlFlags.AGENT_CONTROL_NUDGE_UP_NEG
            return flags;
        }

        //
        //HACK HACK HACK
        // This is to get rid of a race condition in the user profile cache.
        // we were storing whether or not the user needs an initial attachment rez
        // inside the profile which uses a timed cache. theory is that that cache item
        // was expiring before the user could log in since many operations load the user
        // information and can cause the cache entry to be invalidated at any time
        // we use a timed cache here, but only the initialRez call will set it, leaving
        // the user with up to 5 minutes to log into this region after we set the need
        // for an initial rez. We will also update and replace this entry
        //
        static private Dictionary<UUID, ulong> s_needsInitialRez = new Dictionary<UUID, ulong>();
        private List<byte[]> m_serializedAttachmentData;

        /// <summary>For each of <see cref="m_serializedAttachmentData"/>, how long the sender had its scripts stopped when it wrote the update (handoff brief 109), and when this region received it.</summary>
        private List<double> m_attachmentsStoppedBySender;
        private long m_attachmentsReceivedTimestamp;
        private AgentLocomotionFlags m_locomotionFlags;

        /// <summary>When (<see cref="System.Diagnostics.Stopwatch.GetTimestamp"/>) this region accepted the child agent update of a crossing into it, 0 if it has not: the viewer's arrival is timed from here (docs/crossings.md).</summary>
        internal long CrossingAcceptedAt;

        /// <summary>The authority epoch this region holds for the avatar and the region it came from (ADR 0045 point 1, handoff brief 63c-2). Nothing else of the presence reads or writes it.</summary>
        public AuthorityRecord Authority { get; } = new AuthorityRecord();
        
        static public void SetNeedsInitialAttachmentRez(UUID userId)
        {
            lock (s_needsInitialRez)
            {
                s_needsInitialRez[userId] = Util.GetLongTickCount();
            }
        }

        static public void SetNoLongerNeedsInitialAttachmentRez(UUID userId)
        {
            lock (s_needsInitialRez)
            {
                s_needsInitialRez.Remove(userId);
            }
        }

        static public bool CheckNeedsInitialAttachmentRezAndReset(UUID userId)
        {
            const ulong INITIAL_REZ_TIMEOUT = 5 * 60 * 1000;
            lock (s_needsInitialRez)
            {
                ulong time;
                if (s_needsInitialRez.TryGetValue(userId, out time))
                {
                    s_needsInitialRez.Remove(userId);

                    if (Util.GetLongTickCount() - time < INITIAL_REZ_TIMEOUT)
                    {
                        return true;
                    }
                    else
                    {
                        return false;
                    }
                }
                else
                {
                    return false;
                }
            }
        }
    }
}
