/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following cofnditions are met:
 *     * Redistributions of source code must retain the above copyrightm_transitController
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
using System.Collections.Generic;
//using System.Drawing;
//using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Threading;
using System.Timers;
using System.Xml;
using Halcyon.Configuration;
using LibreMetaverse;
using LibreMetaverse.Imaging;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Communications.Clients;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Framework.Console;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes.Scripting;
using Halcyon.Region.Framework.Scenes.Serialization;

using Halcyon.Physics.Manager;
using Timer=System.Timers.Timer;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Reflection;
using Halcyon.Physics;

namespace Halcyon.Region.Framework.Scenes
{
    public delegate bool FilterAvatarList(ScenePresence avatar);

    public partial class Scene : SceneBase
    {
        [DllImport("kernel32.dll")]
        static extern bool SetThreadPriority(IntPtr hThread, ThreadPriorityLevel nPriority);

        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentThread();

        /// <summary>
        /// The lowest an object can fall/travel before being considered off world
        /// </summary>
        public const float NEGATIVE_OFFWORLD_Z = -128.0f;
        public const float POSITIVE_OFFWORLD_Z = 10000.0f;

        private const int BACKUP_THREAD_TIMEOUT = 5 * 60 * 1000; //5 minutes and the thread can stop
        private static WorkPool _sBackupThreadPool = new WorkPool("Scene Backup", 4, BACKUP_THREAD_TIMEOUT, 1);

        public delegate void SynchronizeSceneHandler(Scene scene);
        public SynchronizeSceneHandler SynchronizeScene = null;

        private const long DEFAULT_MIN_TIME_FOR_PERSISTENCE = 60L;
        private const long DEFAULT_MAX_TIME_FOR_PERSISTENCE = 600L;

        protected int m_regionStartTime = Util.UnixTimeSinceEpoch();

        /// <summary>When this region was started, in seconds since the Unix epoch (what <c>region_start_time</c> reports): <c>llGetRegionTimeOfDay</c> measures the region's uptime from it.</summary>
        public int RegionStartTime { get { return m_regionStartTime; } }

        public static Vector3 DEFAULT_CHILD_AGENT_POS = new Vector3(128, 128, 70);

        // For returning users' where the preferred region is down
        private const string BLACKLIST_FILE = "blacklist.txt";
        private List<string> _BlacklistedNames = new List<string>();
        private List<UUID> _BlacklistedCreators = new List<UUID>();
        private List<UUID> _BlacklistedOwners = new List<UUID>();
        // _BlacklistedUsers goes beyond _BlacklistedOwners to actually
        // prevent region entry of the USER, not just the objects.
        private List<UUID> _BlacklistedUsers = new List<UUID>();

        #region Fields

        /// <summary>
        /// Timer that updates user attachments on a regular interval saving assets and database
        /// information
        /// </summary>
        private System.Timers.Timer _attachmentUpdateTimer = new Timer(2000);

        /// <summary>
        /// Groups that require persistance
        /// </summary>
        C5.HashSet<SceneObjectGroup> _taintedGroups = new C5.HashSet<SceneObjectGroup>();

        /// <summary>
        /// A group that has the potential to be returned at some point in time
        /// These classes collect in _returnGroups on rez and are checked during
        /// scene persistence
        /// </summary>
        private class PotentialTimedReturn : IComparable<PotentialTimedReturn>
        {
            private DateTime _timeRezzed;
            private SceneObjectGroup _group;

            public SceneObjectGroup Group
            {
                get
                {
                    return _group;
                }
            }

            public DateTime TimeRezzed
            {
                get
                {
                    return _timeRezzed;
                }
            }

            public PotentialTimedReturn(SceneObjectGroup group)
            {
                _group = group;
                _timeRezzed = DateTime.Now;
            }

            public int CompareTo(PotentialTimedReturn other)
            {
                if (_timeRezzed < other._timeRezzed)
                {
                    return -1;
                }

                if (_timeRezzed > other._timeRezzed)
                {
                    return 1;
                }

                return 0;
            }
        }

        /// <summary>
        /// Collects groups that may need a return
        /// </summary>
        LinkedList<PotentialTimedReturn> _potentialReturnGroups = new LinkedList<PotentialTimedReturn>();
        Dictionary<UUID, LinkedListNode<PotentialTimedReturn>> _returnGroupIndex = new Dictionary<UUID, LinkedListNode<PotentialTimedReturn>>();

        protected Timer m_restartWaitTimer = new Timer();

        protected Thread m_updateEntitiesThread;

        public SimStatsReporter StatsReporter;

        protected List<RegionInfo> m_regionRestartNotifyList = new List<RegionInfo>();

        /// <value>
        /// The scene graph for this scene
        /// </value>
        /// TODO: Possibly stop other classes being able to manipulate this directly.
        private SceneGraph m_sceneGraph;

        /// <summary>
        /// Are we applying physics to any of the prims in this scene?
        /// </summary>
        public bool m_physicalPrim;
        /// <summary>
        /// The largest prim in metres on any axis, non-physical and physical: the region definition's <c>max_prim_size</c> and <c>physical_prim_max</c> where above 0,
        /// else <c>[Startup] NonPhysicalPrimMax</c> and <c>PhysicalPrimMax</c> where above 0, else these built-in 256 and 10. Never the region's prim COUNT limit
        /// (<see cref="RegionInfo.PrimLimit"/>). Enforced by the resize paths and announced to viewers (<c>SimulatorFeatures</c>), so that what a viewer is told is what is enforced.
        /// </summary>
        public float m_maxNonphys = 256;
        public float m_maxPhys = 10;
        public bool m_clampPrimSize = false;
        public bool m_allowScriptCrossings = false;
        public bool m_useFlySlow = false;
        public bool m_usePreJump = false;
        public bool m_seeIntoRegionFromNeighbor;
        // TODO: need to figure out how allow client agents but deny
        // root agents when ACL denies access to root agent
        public bool m_strictAccessControl = true;
        public int MaxUndoCount = 5;
        private int m_RestartTimerCounter;
        private readonly Timer m_restartTimer = new Timer(15000); // Wait before firing
        private int m_incrementsof15seconds = 0;
        private volatile bool m_backingup = false;

        private Dictionary<UUID, ReturnInfo> m_returns = new Dictionary<UUID, ReturnInfo>();

        protected ModuleLoader m_moduleLoader;
        protected StorageManager m_storageManager;
        public CommunicationsManager CommsManager;

        protected SceneCommunicationService m_sceneGridService;

        public SceneCommunicationService SceneGridService
        {
            get { return m_sceneGridService; }
        }

        public StorageManager StorageManager
        {
            get { return m_storageManager; }
        }

        public IXfer XferManager;

        protected IXMLRPC m_xmlrpcModule;
        protected IWorldComm m_worldCommModule;
        protected IAvatarFactory m_AvatarFactory;
        protected IConfigSource m_config;

        /// <summary>The animations running on the region's animated mesh objects, their limits and the messages that tell viewers (handoff brief 15).</summary>
        public ObjectAnimationService ObjectAnimations { get; private set; }

        /// <summary>The one way to change a face's PBR material and override, and the limits on it (handoff brief 17 stage d).</summary>
        public GltfMaterialService GltfMaterials { get; private set; }

        /// <summary>The region's four terrain PBR materials and their overrides (handoff brief 61, ADR 0043): held in memory, loaded when the region starts, the one writer of its row.</summary>
        public TerrainMaterialService TerrainMaterials { get; private set; }
        protected IRegionSerializerModule m_serializer;
        private IInterregionCommsOut m_interregionCommsOut;
        public IInterregionCommsOut InterregionComms
        {
            get { return m_interregionCommsOut; }
        }

        private ScriptEventForwarder m_scriptEventForwarder;

        /// <summary>The region left's record of the scripts whose objects crossed out of here: what reaches such a script goes on to the region entered for a minute (handoff brief 109 Part 2).</summary>
        public ScriptEventForwarder ScriptEventForwarder
        {
            get { return System.Threading.LazyInitializer.EnsureInitialized(ref m_scriptEventForwarder, () => new ScriptEventForwarder { Transport = SendForwardedScriptEvents }); }
        }

        /// <summary>
        /// An object that crossed in has been taken, with these scripts: they are here, so this region forwards nothing for them any more (an object that left a moment ago and comes back: what reaches its scripts is
        /// their own, and is not sent to the region it came from, which would send it back).
        /// </summary>
        public void ScriptsHaveArrived(IEnumerable<UUID> items)
        {
            foreach (UUID item in items)
                ScriptEventForwarder.Remove(item);
        }

        /// <summary>The crossing was taken: <see cref="ScriptsHaveArrived"/>, and a window for each script, which says the region takes what the region left sends on (false when it has no room for them).</summary>
        public bool OpenScriptForwardWindows(UUID objectId, long crossingId, IEnumerable<UUID> items)
        {
            List<UUID> scripts = new List<UUID>(items);
            ScriptsHaveArrived(scripts);
            return crossingId != 0 && ScriptForwardWindows.Open(objectId, crossingId, scripts);
        }

        private System.Threading.Tasks.Task<(int Status, string Word)> SendForwardedScriptEvents(ScriptCrossing crossing, Halcyon.Framework.Communications.Messages.ScriptEventsForwardMessage message)
        {
            IInterregionCommsOut comms = m_interregionCommsOut;
            return comms == null ? System.Threading.Tasks.Task.FromResult((0, (string)null)) : comms.SendForwardedScriptEvents(crossing.Target, crossing.ObjectId, message);
        }

        private ScriptForwardWindows m_scriptForwardWindows;

        /// <summary>The region entered's record of the crossings it acknowledged: the scripts whose forwarded events it takes, and where each is in its sequence (handoff brief 109 Part 2).</summary>
        public ScriptForwardWindows ScriptForwardWindows
        {
            get { return System.Threading.LazyInitializer.EnsureInitialized(ref m_scriptForwardWindows, () => new ScriptForwardWindows()); }
        }

        /// <summary>The events a region left sends for a script of an object that crossed here (<c>PUT /object2/&lt;object&gt;/&lt;region&gt;/scriptevents</c>): the checks are in <see cref="ScriptForwardWindows.Take"/>; each event taken is posted to the script engine.</summary>
        public ScriptForwardOutcome IncomingForwardedScriptEvents(UUID objectId, Halcyon.Framework.Communications.Messages.ScriptEventsForwardMessage message)
        {
            // The shape of the message first: what it names and how much it carries (the body was bounded when it was read).
            if (message == null || message.Item == Guid.Empty || message.Events == null || message.Events.Count == 0 || message.Events.Count > Halcyon.Framework.Communications.Messages.ScriptForwarding.MaxEventsPerMessage)
                return ScriptForwardOutcome.Malformed;
            foreach (Halcyon.Framework.Communications.Messages.ForwardedScriptEvent forwarded in message.Events)
            {
                if (forwarded == null || forwarded.Event == null || forwarded.Event.Length == 0 || forwarded.Event.Length > Halcyon.Framework.Communications.Messages.ScriptForwarding.MaxEventBytes)
                    return ScriptForwardOutcome.Malformed;
            }

            IScriptModule engine = RequestModuleInterface<IScriptModule>();
            if (engine == null)
                return ScriptForwardOutcome.Failed;

            // The window decides: the script must be one of an object that crossed here under this very crossing, and each event is posted once, in its sequence (ScriptForwardWindows.Take). An event the engine does
            // not take (it does not read, or it is not one a script is sent) is dropped; the sender has nothing to repair, so it is not an answer.
            UUID item = new UUID(message.Item);

            // A script that has gone on is relayed for only while this region still forwards for it: with no entry there is nowhere to send what comes, and the window is over.
            if (ScriptForwardWindows.HasLeft(item) && !ScriptEventForwarder.IsForwarding(item))
            {
                ScriptForwardWindows.Remove(item);
                return ScriptForwardOutcome.UnknownCrossing;
            }

            return ScriptForwardWindows.Take(objectId, item, message.Crossing, message.Events, bytes =>
            {
                bool posted = engine.PostForwardedScriptEvent(item, bytes);
                if (!posted && m_log.IsDebugEnabled)
                    m_log.DebugFormat("[CROSSING]: an event forwarded for script {0} was not one the engine takes and was dropped", item);
                return posted;
            });
        }


        protected IInterregionCommsIn m_interregionCommsIn;
        protected IDialogModule m_dialogModule;

        protected ICapabilitiesModule m_capsModule;
        public ICapabilitiesModule CapsModule
        {
            get { return m_capsModule; }
        }

        protected override IConfigSource GetConfig()
        {
            return m_config;
        }


        protected int m_fps = 32;
        protected int m_frame = 0;
        protected float m_timespan = 0.031f;
        protected short m_timespanMS = 31;

        private int m_update_entitiesquick = 1; // Run through objects that have scheduled updates checking for updates
        private int m_update_targets = 3; // Run through objects that have set llTargets checking for at_target/not_at_target (~94ms)
        private int m_update_presences = 1; // Update scene presence movements
        private int m_update_events = 1;
        private int m_update_backup = 1920; // about once per minute (rather than the previous once per 5 minutes 20 seconds) since auto-return is in minutes.
        private int m_update_terrain = 50;
        private int m_update_land = 1;
        private int m_update_coarse_locations = 50;
        private int m_update_watchdog = 100;

        private int frameMS = 0;
        private int physicsMS = 0;
        private int otherMS = 0;

        private bool m_physics_enabled = true;
        private bool m_scripts_enabled = true;
        private string m_defaultScriptEngine;
        private Thread HeartbeatThread;

        /// <summary>Stopwatch timestamp of the last finished frame, or of Start; 0 until the heartbeat is started.</summary>
        private long m_heartbeatStamp;
        private Thread TimingThread;
        private ManualResetEvent _timeOutSignal = new ManualResetEvent(true);
        private volatile bool shuttingdown = false;

        private int m_lastUpdate = Environment.TickCount;

        private object m_deleting_scene_object = new object();

        // the minimum time that must elapse before a changed object will be considered for persisted
        public long m_dontPersistBefore = DEFAULT_MIN_TIME_FOR_PERSISTENCE * 10000000L;
        // the maximum time that must elapse before a changed object will be considered for persisted
        public long m_persistAfter = DEFAULT_MAX_TIME_FOR_PERSISTENCE * 10000000L;

        private int m_maxRootAgents = 100;

        private int m_debugCrossingsLevel = 0;

        private Connection.AvatarConnectionManager m_connectionManager;

        #endregion

        #region Properties

        public Connection.AvatarConnectionManager ConnectionManager
        {
            get { return m_connectionManager; }
        }

        /// <summary>The consents the region asked in a script dialog and waits for (ADR scripting/0006): the answer is read where a script dialog's reply arrives, before it becomes chat.</summary>
        public ScriptConsentRegistry ScriptConsents { get; } = new ScriptConsentRegistry();

        public SceneGraph SceneContents
        {
            get { return m_sceneGraph; }
        }

        /// <summary>
        /// The physics scene reads the terrain channel for its checks (an avatar is not left below the ground, a prim's ground height, the wind): it is given the scene's every time the scene's is replaced, or an
        /// archive or a terrain file loaded while the region runs would leave it checking against the land the region started with (brief 123).
        /// </summary>
        protected override void OnHeightmapReplaced(Halcyon.Region.Interfaces.ITerrainChannel channel)
        {
            JoltScene physics = m_sceneGraph?.PhysicsScene;
            if (physics != null)
                physics.TerrainChannel = channel;
        }

        // The region's physics (Jolt).
        public JoltScene PhysicsScene
        {
            get { return m_sceneGraph.PhysicsScene; }
            set { m_sceneGraph.PhysicsScene = value; }
        }

        // This gets locked so things stay thread safe.
        public object SyncRoot
        {
            get { return m_sceneGraph.m_syncRoot; }
        }
        
        public int Frame
        {
            get { return m_frame; }
        }

        /// <summary>
        /// This is for llGetRegionFPS
        /// </summary>
        public float SimulatorFPS
        {
            get { return StatsReporter.getLastReportedSimFPS(); }
        }

        public string DefaultScriptEngine
        {
            get { return m_defaultScriptEngine; }
        }

        // Reference to all of the agents in the scene (root and child)
        protected Dictionary<UUID, ScenePresence> m_scenePresences
        {
            get { return m_sceneGraph.ScenePresences; }
            set { m_sceneGraph.ScenePresences = value; }
        }

        public EntityManager Entities
        {
            get { return m_sceneGraph.Entities; }
        }

        public Dictionary<UUID, ScenePresence> m_restorePresences
        {
            get { return m_sceneGraph.RestorePresences; }
            set { m_sceneGraph.RestorePresences = value; }
        }

        public int DebugCrossingsLevel
        {
            get { return m_debugCrossingsLevel; }
            set { m_debugCrossingsLevel = value; }
        }

        private SurroundingRegionManager _surroundingRegions;
        public SurroundingRegionManager SurroundingRegions
        {
            get
            {
                return _surroundingRegions;
            }
        }

        public string GridSendKey { get; set; }
        #endregion



        #region Constructors

        public Scene(RegionInfo regInfo,
                     CommunicationsManager commsMan, SceneCommunicationService sceneGridService,
                     StorageManager storeManager,
                     ModuleLoader moduleLoader, bool physicalPrim,
                     bool SeeIntoRegionFromNeighbor, IConfigSource config)
        {
            m_config = config;
            ObjectAnimations = new ObjectAnimationService(this, AnimatedObjectSettings.FromConfig(config));
            GltfMaterials = new GltfMaterialService(this, PbrMaterialSettings.FromConfig(config));
            TerrainMaterials = new TerrainMaterialService(this);

            Random random = new Random();
            m_lastAllocatedLocalId = (int)((uint)(random.NextDouble() * (double)(uint.MaxValue/2))+(uint)(uint.MaxValue/4));
            m_moduleLoader = moduleLoader;
            CommsManager = commsMan;
            m_sceneGridService = sceneGridService;
            m_storageManager = storeManager;
            m_regInfo = regInfo;
            m_regionHandle = m_regInfo.RegionHandle;
            m_regionName = m_regInfo.RegionName;
            m_datastore = m_regInfo.DataStore;

            m_physicalPrim = physicalPrim;
            m_seeIntoRegionFromNeighbor = SeeIntoRegionFromNeighbor;

            m_eventManager = new EventManager();
            m_eventManager.OnRemovePresence += ScriptConsents.CancelForAgent;
            m_permissions = new ScenePermissions(this);

            m_asyncSceneObjectDeleter = new AsyncSceneObjectGroupDeleter(this);
            m_asyncSceneObjectDeleter.Enabled = true;

            // Load region settings
            m_regInfo.RegionSettings = m_storageManager.DataStore.LoadRegionSettings(m_regInfo.RegionID);
            TerrainMaterials.Load();
            LoadCombatSettings();
            if (m_storageManager.EstateDataStore != null)
                m_regInfo.EstateSettings = m_storageManager.EstateDataStore.LoadEstateSettings(m_regInfo.RegionID, m_regInfo.RegionName, m_regInfo.MasterAvatarAssignedUUID, true);

            //Bind Storage Manager functions to some land manager functions for this scene
            EventManager.OnLandObjectAdded +=
                new EventManager.LandObjectAdded(m_storageManager.DataStore.StoreLandObject);
            EventManager.OnLandObjectRemoved +=
                new EventManager.LandObjectRemoved(m_storageManager.DataStore.RemoveLandObject);

            // Every change of the land (a parcel added, changed, joined, subdivided or removed, its settings, the land loaded) moves the epoch the presences' privacy zones were looked at under (ADR 0049 point 1).
            EventManager.OnLandObjectAdded += newParcel => Interlocked.Increment(ref m_landEpoch);
            EventManager.OnLandObjectRemoved += globalId => Interlocked.Increment(ref m_landEpoch);

            m_sceneGraph = new SceneGraph(this, m_regInfo);


            m_scripts_enabled = !RegionInfo.RegionSettings.DisableScripts;

            m_physics_enabled = !RegionInfo.RegionSettings.DisablePhysics;

            m_eventManager.CollisionEventsEnabled = !RegionInfo.RegionSettings.DisableCollisions;

            StatsReporter = new SimStatsReporter(this);
            StatsReporter.OnSendStatsResult += SendSimStatsPackets;
            StatsReporter.OnStatsIncorrect += m_sceneGraph.RecalculateStats;

            IConfig netConfig = m_config.Configs["Network"];

            this.GridSendKey = netConfig.GetString("grid_send_key");
            _surroundingRegions = new SurroundingRegionManager(this, this.GridSendKey);


            try
            {
                IConfig startupConfig = m_config.Configs["Startup"];

                //Root agents
                m_maxRootAgents = startupConfig.GetInt("MaxRootAgents", m_maxRootAgents);

                //Animation states
                m_useFlySlow = startupConfig.GetBoolean("enableflyslow", false);
                // TODO: Change default to true once the feature is supported
                m_usePreJump = startupConfig.GetBoolean("enableprejump", false);

                // The size maximums: the region's own key where above 0, else [Startup] where above 0, else the built-in 256 and 10. They are not the region's
                // prim count limit (RegionInfo.PrimLimit), which they used to be taken from.
                float startupMaxNonphys = startupConfig.GetFloat("NonPhysicalPrimMax", m_maxNonphys);
                if (startupMaxNonphys > 0)
                    m_maxNonphys = startupMaxNonphys;
                if (RegionInfo.MaxPrimSize > 0)
                    m_maxNonphys = RegionInfo.MaxPrimSize;

                float startupMaxPhys = startupConfig.GetFloat("PhysicalPrimMax", m_maxPhys);
                if (startupMaxPhys > 0)
                    m_maxPhys = startupMaxPhys;
                if (RegionInfo.MaxPhysPrimSize > 0)
                    m_maxPhys = RegionInfo.MaxPhysPrimSize;

                // Here, if clamping is requested in either global or
                // local config, it will be used
                //
                m_clampPrimSize = startupConfig.GetBoolean("ClampPrimSize", m_clampPrimSize);
                if (RegionInfo.ClampPrimSize)
                    m_clampPrimSize = true;

                m_allowScriptCrossings = startupConfig.GetBoolean("AllowScriptCrossing", m_allowScriptCrossings);
                m_dontPersistBefore =
                  startupConfig.GetLong("MinimumTimeBeforePersistenceConsidered", DEFAULT_MIN_TIME_FOR_PERSISTENCE);
                m_dontPersistBefore *= 10000000;
                m_persistAfter =
                  startupConfig.GetLong("MaximumTimeBeforePersistenceConsidered", DEFAULT_MAX_TIME_FOR_PERSISTENCE);
                m_persistAfter *= 10000000;

                m_defaultScriptEngine = startupConfig.GetString("DefaultScriptEngine", "Phlox");
                
                IConfig packetConfig = m_config.Configs["PacketPool"];
                if (packetConfig != null)
                {
                    PacketPool.Instance.RecyclePackets = packetConfig.GetBoolean("RecyclePackets", true);
                    PacketPool.Instance.RecycleDataBlocks = packetConfig.GetBoolean("RecycleDataBlocks", true);
                }

                m_strictAccessControl = startupConfig.GetBoolean("StrictAccessControl", m_strictAccessControl);
            }
            catch
            {
                m_log.Warn("[SCENE]: Failed to load StartupConfig");
            }

            LoadBlacklists();

            Preload();
        }

        private static void PreloadMethods(Type type)
        {
            foreach (var method in type.GetMethods(BindingFlags.DeclaredOnly |
                                BindingFlags.NonPublic |
                                BindingFlags.Public | BindingFlags.Instance |
                                BindingFlags.Static))
            {
                if (method.IsAbstract)
                    continue;
                if (method.ContainsGenericParameters || method.IsGenericMethod || method.IsGenericMethodDefinition)
                    continue;
                if ((method.Attributes & MethodAttributes.PinvokeImpl) > 0)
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

        private static void Preload()
        {
            //preload
            foreach (var type in Assembly.GetExecutingAssembly().GetTypes())
            {
                PreloadMethods(type);
            }

            foreach (var type in Assembly.GetAssembly(typeof(Halcyon.Framework.AgentCircuitData)).GetTypes())
            {
                PreloadMethods(type);
            }

            foreach (var type in Assembly.GetAssembly(typeof(LibreMetaverse.Quaternion)).GetTypes())
            {
                PreloadMethods(type);
            }
        }

        /// <summary>
        /// LoadStringListFromFile
        /// </summary>
        /// <param name="theList"></param>
        /// <param name="fn"></param>
        /// <param name="desc"></param>
        private void LoadStringListFromFile(List<string> theList, string fn, string desc)
        {
            if (File.Exists(fn))
            {
                using (System.IO.StreamReader file = new System.IO.StreamReader(fn))
                {
                    string line;
                    while ((line = file.ReadLine()) != null)
                    {
                        line = line.Trim();
                        if (!String.IsNullOrEmpty(line) && !line.StartsWith(";", StringComparison.Ordinal) && !line.StartsWith("//", StringComparison.Ordinal))
                        {
                            theList.Add(line);
                        }
                    }
                }
            }

        }

        private void LoadBlacklists()
        {
            List<string> blacklist = new List<string>();

            LoadStringListFromFile(blacklist, BlacklistPath, "blacklisted");

            foreach (string line in blacklist)
            {
                string[] tokens = Parser.Parse(line);
                if (tokens.Length < 2) continue;

                string keyword = tokens[0].ToLowerInvariant();
                switch (keyword)
                {
                    case "name":
                    _BlacklistedNames.Add(tokens[1]);
                    m_log.InfoFormat("[SCENE]: Loaded blacklist name '{0}'.", tokens[1]);
                    break;

                    case "owner":
                    case "creator":
                    case "user":
                        UUID targetID = UUID.Zero;
                        if (UUID.TryParse(tokens[1], out targetID))
                        {
                            switch (keyword)
                            {
                                case "owner":
                                    _BlacklistedOwners.Add(targetID);
                                    break;
                                case "creator":
                                    _BlacklistedCreators.Add(targetID);
                                    break;
                                case "user":
                                    _BlacklistedUsers.Add(targetID);
                                    break;
                            }

                        }
                        else
                            m_log.ErrorFormat("[SCENE]: Invalid UUID for: {0} {1}.", tokens[0], tokens[1]);
                        break;

                    default:
                        m_log.ErrorFormat("[SCENE]: Unrecognized blacklist keyword '{0}'.", keyword);
                        break;
                }
            }
        }

        /// <summary>Writes the blacklist to <see cref="BlacklistPath"/>. A file that cannot be written (a read-only disk) is logged by its exception's type and is not thrown: the entries stay in force in memory. Returns whether it was written.</summary>
        public bool SaveBlacklists()
        {
            AccessDataChanged();   // the region's blacklist is one of the rules the neighbours hold a copy of; in force whether or not the file is written
            string path = BlacklistPath;
            lock (_blacklistLock)
            try
            {
                if (File.Exists(path))
                {
                    string oldfile = Path.ChangeExtension(path, ".old");
                    if (File.Exists(oldfile))
                        File.Delete(oldfile);
                    File.Move(path, oldfile);
                }

                using (StreamWriter sw = new StreamWriter(path))
                {
                    foreach (UUID user in _BlacklistedUsers)
                        sw.WriteLine("user " + user.ToString());
                    foreach (UUID owner in _BlacklistedOwners)
                        sw.WriteLine("owner " + owner.ToString());
                    foreach (UUID creator in _BlacklistedCreators)
                        sw.WriteLine("creator " + creator.ToString());
                    foreach (string name in _BlacklistedNames)
                        sw.WriteLine("name \"" + name+"\"");
                }
                m_log.InfoFormat("[SCENE]: Changes saved to " + BLACKLIST_FILE);
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                m_log.ErrorFormat("[SCENE]: The blacklist could not be saved ({0}); the entries stay in force until the process stops.", e.GetType().Name);
                return false;
            }
        }

        // The four lists are read on the rez path of every object and changed by the console and the admin API: every access is under this lock (the lock is never held across a kick or a wait).
        private readonly object _blacklistLock = new object();

        public void AddBlacklistedOwner(UUID ownerID)
        {
            lock (_blacklistLock)
            {
                if (_BlacklistedOwners.Contains(ownerID))
                    return;
                m_log.InfoFormat("[SCENE]: Blacklisting owner {0} ...", ownerID);
                _BlacklistedOwners.Add(ownerID);
                SaveBlacklists();
            }
        }
        public void AddBlacklistedCreator(UUID creatorID)
        {
            lock (_blacklistLock)
            {
                if (_BlacklistedCreators.Contains(creatorID))
                    return;
                m_log.InfoFormat("[SCENE]: Blacklisting creator {0} ...", creatorID);
                _BlacklistedCreators.Add(creatorID);
                SaveBlacklists();
            }
        }
        public void AddBlacklistedName(string name)
        {
            name = name.Trim();
            lock (_blacklistLock)
            {
                if (_BlacklistedNames.Contains(name))
                    return;
                m_log.InfoFormat("[SCENE]: Blacklisting name \"{0}\" ...", name);
                _BlacklistedNames.Add(name);
                SaveBlacklists();
            }
        }
        public void AddBlacklistedUser(UUID userID)
        {
            lock (_blacklistLock)
            {
                if (_BlacklistedUsers.Contains(userID))
                    return;
                m_log.InfoFormat("[SCENE]: Blacklisting user {0} ...", userID);
                // The entry first (a rez by the user is refused from now on), then the kick, outside the lock.
                _BlacklistedUsers.Add(userID);
                SaveBlacklists();
            }

            ScenePresence sp = GetScenePresence(userID);
            if (sp != null)
            {
                sp.ControllingClient.Kick("You have been kicked from the region and blacklisted.");
                System.Threading.Thread.Sleep(1000);
                sp.Scene.IncomingCloseAgent(userID);
                m_log.InfoFormat("[SCENE]: Blacklisted user {0} has been kicked from the region.", sp.Name);
            }
        }
        public void BlacklistRemove(UUID targetID)
        {
            lock (_blacklistLock)
            {
                bool persist = false;
                if (_BlacklistedUsers.Contains(targetID))
                {
                    m_log.InfoFormat("[SCENE]: Removing blacklist user {0} ...", targetID);
                    _BlacklistedUsers.Remove(targetID);
                    persist = true;
                }
                if (_BlacklistedOwners.Contains(targetID))
                {
                    m_log.InfoFormat("[SCENE]: Removing blacklist owner {0} ...", targetID);
                    _BlacklistedOwners.Remove(targetID);
                    persist = true;
                }
                if (_BlacklistedCreators.Contains(targetID))
                {
                    m_log.InfoFormat("[SCENE]: Removing blacklist creator {0} ...", targetID);
                    _BlacklistedCreators.Remove(targetID);
                    persist = true;
                }
                if (persist)
                    SaveBlacklists();
            }
        }
        public void BlacklistRemove(string name)
        {
            lock (_blacklistLock)
            {
                if (_BlacklistedNames.Contains(name))
                {
                    m_log.InfoFormat("[SCENE]: Removing blacklist name \"{0}\" ...", name);
                    _BlacklistedNames.Remove(name.Trim());
                    SaveBlacklists();
                }
            }
        }
        public void BlacklistClear()
        {
            lock (_blacklistLock)
            {
                m_log.InfoFormat("[SCENE]: Clearing blacklist ...");
                _BlacklistedUsers.Clear();
                _BlacklistedOwners.Clear();
                _BlacklistedCreators.Clear();
                _BlacklistedNames.Clear();
                SaveBlacklists();
            }
        }
        public void BlacklistShow()
        {
            lock (_blacklistLock)
            {
                int count = _BlacklistedUsers.Count + _BlacklistedOwners.Count + _BlacklistedCreators.Count + _BlacklistedNames.Count;
                if (count > 0)
                    m_log.InfoFormat("[SCENE]: Current blacklisted users and objects in {0}:", m_regionName);
                foreach (UUID user in _BlacklistedUsers)
                    m_log.Info("[SCENE]:   blacklist user " + user.ToString());
                foreach (UUID owner in _BlacklistedOwners)
                    m_log.Info("[SCENE]:   blacklist object owner " + owner.ToString());
                foreach (UUID creator in _BlacklistedCreators)
                    m_log.Info("[SCENE]:   blacklist object creator " + creator.ToString());
                foreach (string name in _BlacklistedNames)
                    m_log.Info("[SCENE]:   blacklist object name \"" + name + "\"");
                if (count > 0)
                    m_log.InfoFormat("[SCENE]: {0} blacklist entries for {1}.", count, m_regionName);
                else
                    m_log.InfoFormat("[SCENE]: The blacklist for {0} is empty.", m_regionName);
            }
        }

        public bool IsBlacklistedUser(UUID userID)
        {
            lock (_blacklistLock)
                return _BlacklistedUsers.Contains(userID);
        }
        public bool IsBlacklistedOwner(UUID ownerID)
        {
            lock (_blacklistLock)
                return _BlacklistedOwners.Contains(ownerID) || _BlacklistedUsers.Contains(ownerID);
        }
        public bool IsBlacklistedCreator(UUID creatorID)
        {
            lock (_blacklistLock)
                return _BlacklistedCreators.Contains(creatorID);
        }
        public bool IsBlacklistedName(string name)
        {
            lock (_blacklistLock)
            {
                foreach (var badName in _BlacklistedNames)
                {
                    // Ordinal: an invariant-culture comparison ignores U+200B, U+00AD and the like, so an entry made of them matched every name. An empty entry matches nothing.
                    if (!String.IsNullOrWhiteSpace(badName) && name.Trim().StartsWith(badName, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                return false;
            }
        }

        /// <summary>
        /// Mock constructor for unit tests.
        /// SceneObjectGroup RegionId property is delegated to Scene.
        /// </summary>
        /// <param name="regInfo"></param>
        public Scene(RegionInfo regInfo, CommunicationsManager commsManager, SceneCommunicationService gridSvc)
        {
            m_regInfo = regInfo;
            m_eventManager = new EventManager();
            m_eventManager.OnRemovePresence += ScriptConsents.CancelForAgent;
            m_permissions = new ScenePermissions(this);
            CommsManager = commsManager;
            ObjectAnimations = new ObjectAnimationService(this, new AnimatedObjectSettings());
            GltfMaterials = new GltfMaterialService(this, new PbrMaterialSettings());
            TerrainMaterials = new TerrainMaterialService(this);

            _surroundingRegions = new SurroundingRegionManager(this, "key");
            m_sceneGridService = gridSvc;
        }

        #endregion

        #region Startup / Close Methods

        public bool ShuttingDown
        {
            get { return shuttingdown; }
        }

        /// <value>
        /// The scene graph for this scene
        /// </value>
        /// TODO: Possibly stop other classes being able to manipulate this directly.
        public SceneGraph SceneGraph
        {
            get { return m_sceneGraph; }
        }

        public string GetEnv(string name)
        {
            IConfig config = null;
            string ret = String.Empty;

            // The region's combat settings (damage and health, ADR scripting/0010 point 13): Second Life's eight names and Halcyon's four hal_ ones.
            if (TryGetCombatEnv(name.ToLowerInvariant(), out string combat))
                return combat;

            // NOTE: All case values in must be lowercase for case-insensitive compare.
            switch (name.ToLowerInvariant())
            {
                case "sim_channel":     // Get the region's channel string, for example "Halcyon Server" or "Second Life Server". Does not change across grids as this is about the simulator software.
                    ret = VersionInfo.SoftwareChannel;
                    break;
                case "sim_version":     // Get the region's version number string, major.minor.patch, for example "10.0.0" (three fields: it had a fourth, the revision, until 10.0). Does not change across grids as this is about the simulator software.
                    ret = VersionInfo.Version;
                    break;
                case "short_version":     // Get the region's version text, such as "Halcyon 1.2.3".
                    ret = VersionInfo.ShortVersion;
                    break;
                case "long_version":     // Get the region's full version text, such as "Halcyon 1.2.3" (the same as short_version: the "R9999" revision is gone).
                    ret = VersionInfo.FullVersion;
                    break;
                case "frame_number":    // (integer) Get the frame number of the simulator, for example "42042".
                    ret = m_frame.ToString();
                    break;
                case "region_idle":     // (integer) Get the region's idle status, "1" or "0".
                    ret = "0";  // false in InWorldz
                    break;
                case "dynamic_pathfinding": // (integer) Get the region's dynamic_pathfinding status, "1" or "0".
                    ret = "disabled";
                    break;
                case "inworldz": // (integer) The old key for "is this an InWorldz grid": "1" where [GridInfo] gridmanagement is unset, the default grid or InWorldz, else String.Empty. A script may gate on it, so it answers "1" wherever it did on a grid that set nothing; "halcyon" below is the key for this product.
                    config = m_config.Configs["GridInfo"];
                    string management = (config == null) ? VersionInfo.DefaultGrid : config.GetString("gridmanagement", VersionInfo.DefaultGrid).Trim();
                    ret = (management == VersionInfo.DefaultGrid || management == "InWorldz") ? "1" : String.Empty;
                    break;
                case "halcyon": // (integer) Is this a Halcyon server? "1" or String.Empty.
                    ret = (VersionInfo.SoftwareName == "Halcyon") ? "1" : String.Empty;
                    break;
                case "script_engine":
                    ret = "Phlox";  // always Phlox in Halcyon
                    break;
                case "iw_physics_fps":
                    ret = PhysicsScene.SimulationFPS.ToString();
                    break;
                case "simulator_netname":
                    ret = System.Environment.MachineName;
                    break;
                case "simulator_hostname":
                    ret = RegionInfo.ExternalHostName;
                    break;
                case "region_size_x":
                    ret = Constants.RegionSize.ToString();
                    break;
                case "region_size_y":
                    ret = Constants.RegionSize.ToString();
                    break;
                case "region_size_z":
                    ret = ((int)Constants.REGION_MAXIMUM_Z).ToString();
                    break;
                case "agent_limit":
                    ret = m_regInfo.RegionSettings.AgentLimit.ToString();
                    break;
                case "region_product_name":
                    switch (m_regInfo.Product)
                    {
                        case ProductRulesUse.FullUse:
                            if (m_regInfo.PrimLimit == 12000)
                                ret = "Estate / Landmass";
                            else
                                ret = "Estate / Full Region";
                            break;
                        case ProductRulesUse.OceanUse:
                            ret = "Estate / Ocean";
                            break;
                        case ProductRulesUse.PlusUse:
                            ret = "Estate / Plus Region";
                            break;
                        case ProductRulesUse.ScenicUse:
                            ret = "Estate / Scenic";
                            break;
                        case ProductRulesUse.UnknownUse:
                            ret = "Estate / Unknown";
                            break;
                    }
                    break;
                case "region_product_sku":
                    switch(m_regInfo.Product)
                    {
                        case ProductRulesUse.FullUse:
                            ret = "1";
                            break;
                        case ProductRulesUse.OceanUse:
                            ret = "2";
                            break;
                        case ProductRulesUse.ScenicUse:
                            ret = "3";
                            break;
                        case ProductRulesUse.PlusUse:
                            ret = "4";
                            break;
                        case ProductRulesUse.UnknownUse:
                            ret = "0";
                            break;
                    }
                    break;
                case "estate_id":
                    ret = m_regInfo.EstateSettings.EstateID.ToString();
                    break;
                case "estate_name":
                    ret = m_regInfo.EstateSettings.EstateName;
                    break;
                case "region_cpu_ratio":
                    ret = "1";
                    break;
                case "region_start_time":
                    ret = m_regionStartTime.ToString();
                    break;
                case "platform":
                    config = m_config.Configs["GridInfo"];    // Halcyon, SecondLife
                    return (config == null) ? String.Empty : config.GetString("platform", VersionInfo.SoftwareName).Trim();
                case "grid_management":
                    config = m_config.Configs["GridInfo"];    // Halcyon, LindenLab, etc.
                    return (config == null) ? String.Empty : config.GetString("gridmanagement", VersionInfo.DefaultGrid).Trim();
                case "grid_nick":
                    config = m_config.Configs["GridInfo"];    // Halcyon, SecondLife, etc.
                    return (config == null) ? String.Empty : config.GetString("gridnick", VersionInfo.DefaultGrid).Trim();
                case "grid_name":
                    config = m_config.Configs["GridInfo"];    // Halcyon, Second Life, etc.
                    return (config == null) ? String.Empty : config.GetString("gridname", VersionInfo.DefaultGrid).Trim();
                case "shard":
                    config = m_config.Configs["Network"];    // "Halcyon", "Beta", "Some Other Grid", "Testing", etc.
                    return (config == null) ? String.Empty : config.GetString("shard", VersionInfo.DefaultGrid).Trim();
            }
            return ret;
        }

        public bool HasNeighbor(uint x, uint y)
        {
            return _surroundingRegions.HasKnownNeighborAt(x, y);
        }

        public SimpleRegionInfo GetNeighborAtPosition(float x, float y)
        {
            uint neighborX = RegionInfo.RegionLocX;
            uint neighborY = RegionInfo.RegionLocY;
            if (x < 0.0)
                neighborX--;
            else
                if (x >= Constants.RegionSize)
                    neighborX++;
            if (y < 0.0)
                neighborY--;
            else
                if (y >= Constants.RegionSize)
                    neighborY++;

            return _surroundingRegions.GetKnownNeighborAt(neighborX, neighborY);
        }

        public bool HasNeighborAtPosition(float x, float y)
        {
            return GetNeighborAtPosition(x, y) != null;
        }

        /// <summary>
        /// Given float seconds, this will restart the region.
        /// </summary>
        /// <param name="seconds">float indicating duration before restart.</param>
        public override void Restart(int seconds)
        {
            // RestartNow() does immediate restarting.
            if (seconds == -1)
            {
                m_restartTimer.Stop();
                m_dialogModule.SendGeneralAlert("Restart Aborted");
            }
            else
            {
                // Now we figure out what to set the timer to that does the notifications and calls, RestartNow()
                m_restartTimer.Interval = 15000;
                m_incrementsof15seconds = seconds / 15;
                m_RestartTimerCounter = 0;
                m_restartTimer.AutoReset = true;
                m_restartTimer.Elapsed += new ElapsedEventHandler(RestartTimer_Elapsed);
                m_log.Info("[REGION]: Restarting Region in " + (seconds / 60) + " minutes");
                m_restartTimer.Start();
                SendRestartAlert(seconds);
            }
        }

        // The Restart timer has occured.
        // We have to figure out if this is a notification or if the number of seconds specified in Restart
        // have elapsed.
        // If they have elapsed, call RestartNow()
        public void RestartTimer_Elapsed(object sender, ElapsedEventArgs e)
        {
            m_RestartTimerCounter++;
            if (m_RestartTimerCounter <= m_incrementsof15seconds)
            {
                if (m_RestartTimerCounter == 4 || m_RestartTimerCounter == 6 || m_RestartTimerCounter == 7)
                {
                    SendRestartAlert((8 - m_RestartTimerCounter) * 15);
                }
            }
            else
            {
                m_restartTimer.Stop();
                m_restartTimer.AutoReset = false;
                RestartNow();
            }
        }

        private void SendRestartAlert(int seconds)
        {
            string message = String.Format("The region you are in now ({0}) is about to restart. If you stay in this region, you will be logged out", RegionInfo.RegionName);
            OSD paramMap = new OSDMap{ { "SECONDS", OSD.FromInteger(seconds) } }; // *TODO: Make this work with RegionRestartMinutes notice as well?
            m_dialogModule.SendGeneralAlert(message, "RegionRestartSeconds", paramMap);
        }

        // This causes the region to restart immediatley.
        public void RestartNow()
        {
            // The process restarts, with every region in it (there is no per-region restart): the process answers this request with the one
            // RestartProcess() the console's restart command calls too. This used to run the console command through MainConsole (ADR 0037 decision 5).
            m_log.Error("[REGION]: Asking the process to restart");
            EventManager.TriggerRestartProcessRequested();
        }

        /// <summary>Whether scripts run in this scene: false while they are stopped (by the estate's debug tab, the console's <c>debug scene</c> or <c>PUT /v1/running-regions/{id}/debug</c>). Not stored.</summary>
        public bool ScriptsEnabled
        {
            get { return m_scripts_enabled; }
        }

        /// <summary>Whether collision events reach scripts (<c>collision_start</c>, <c>collision</c>, <c>collision_end</c> and the land forms). Not stored.</summary>
        public bool CollisionEventsEnabled
        {
            get { return m_eventManager.CollisionEventsEnabled; }
        }

        /// <summary>Whether the physics scene steps. Not stored.</summary>
        public bool PhysicsEnabled
        {
            get { return m_physics_enabled; }
        }

        /// <summary>
        /// The estate debug tab's form of <see cref="SetSceneSwitches"/>: each flag is true to <b>disable</b> (the tab's check boxes). The tab stores the three in the region settings before it calls this;
        /// the other callers do not.
        /// </summary>
        public void SetSceneCoreDebug(bool ScriptEngine, bool CollisionEvents, bool PhysicsEngine)
        {
            SetSceneSwitches(!ScriptEngine, !CollisionEvents, !PhysicsEngine);
        }

        /// <summary>
        /// Switches this scene's scripts, script collision events and physics on or off. The one code the estate's debug tab, the local console's <c>debug scene</c> and
        /// <c>PUT /v1/running-regions/{id}/debug</c> share. Nothing is stored: a region that starts again reads its region settings. Switching scripts off flags the scene first, so that no script
        /// starts from then on (<see cref="SceneObjectGroup.CreateScriptInstances"/> and <see cref="SceneObjectPartInventory"/> ask), then asks the script engine to unload every script (queued to the
        /// engine's own thread: it completes shortly after this returns); a script that is switched on again starts from the state stored with its object, as it does when the region starts.
        /// Setting the state a switch already has does nothing.
        /// </summary>
        public void SetSceneSwitches(bool scriptsOn, bool collisionsOn, bool physicsOn)
        {
            if (m_scripts_enabled != scriptsOn)
            {
                m_scripts_enabled = scriptsOn;
                if (!scriptsOn)
                {
                    m_log.Info("Stopping all Scripts in Scene");
                    foreach (EntityBase ent in Entities)
                    {
                        var sceneObjectGroup = ent as SceneObjectGroup;
                        if (sceneObjectGroup != null)
                        {
                            sceneObjectGroup.RemoveScriptInstances();
                        }
                    }
                }
                else
                {
                    m_log.Info("Starting all Scripts in Scene");
                    lock (Entities)
                    {
                        foreach (EntityBase ent in Entities)
                        {
                            if (ent is SceneObjectGroup)
                            {
                                ((SceneObjectGroup)ent).CreateScriptInstances(0, ScriptStartFlags.None, DefaultScriptEngine, 0, null);
                            }
                        }
                    }
                }
            }

            if (m_eventManager.CollisionEventsEnabled != collisionsOn)
            {
                m_eventManager.CollisionEventsEnabled = collisionsOn;
            }

            if (m_physics_enabled != physicsOn)
            {
                m_physics_enabled = physicsOn;
                PhysicsScene.Simulating = m_physics_enabled;
            }
        }

        public int GetKnownNeighborCount()
        {
            return _surroundingRegions.GetKnownNeighborCount();
        }

        // This is the method that shuts down the scene.
        public override void Close()
        {
            try
            {
                CloseScene();
            }
            finally
            {
                // A closed region's series stop; they do not report zero for ever. Whatever step of the close threw, the entry goes.
                StatsReporter.Measurements.Unregister();
                StatsReporter.Stop();
            }
        }

        private void CloseScene()
        {
            m_log.InfoFormat("[SCENE]: Closing down the single simulator: {0}", RegionInfo.RegionName);

            _attachmentUpdateTimer.Enabled = false;
            _attachmentUpdateTimer = null;

            // Kick all ROOT agents with a message
            ForEachScenePresence(delegate(ScenePresence avatar)
            {
                if (!avatar.IsChildAgent)
                    avatar.ControllingClient.Kick("This region is shutting down or restarting.");
            });

            // Wait here, or the kick messages won't actually get to the agents before the scene terminates.
            Thread.Sleep(500);

            // Stop all client threads.
            ForEachScenePresence(delegate(ScenePresence avatar) { avatar.ControllingClient.Close(); });

            // Stop updating the scene objects and agents.
            //m_heartbeatTimer.Close();
            shuttingdown = true;

            try
            {
                SendGoodbyeToNeighbors();
            }
            catch
            {
            }

            _surroundingRegions.Close();

            m_log.Debug("[SCENE]: Persisting changed objects");
            Backup(true);

            // De-register with region communications (events cleanup)
            UnRegisterRegionWithComms();

            // call the base class Close method.
            base.Close();

            // The heartbeat steps the physics scene: it must have stopped before the physics is disposed (it stops at its next frame because shuttingdown is set). A thread that does not end in
            // five seconds is left and logged; disposing under a running frame is what this wait is for.
            JoinThread(HeartbeatThread, "heartbeat");
            JoinThread(TimingThread, "timing");

            //shut down physics
            m_log.Debug("[SCENE]: Stopping Physics");
            m_sceneGraph.PhysicsScene.Dispose();

            m_sceneGraph.Close();
        }

        private void JoinThread(Thread thread, string what)
        {
            if (thread == null || thread == Thread.CurrentThread)
                return;
            if (!thread.Join(TimeSpan.FromSeconds(5)))
                m_log.WarnFormat("[SCENE]: The {0} thread of {1} did not end within 5 seconds of the close.", what, RegionInfo.RegionName);
        }

        private void SendGoodbyeToNeighbors()
        {
            _surroundingRegions.SendRegionDownToNeighbors();
        }

        /// <summary>
        /// How long ago the heartbeat last finished a frame (the health endpoints' liveness check), or
        /// null when it is not running: not started yet, or stopped for shutdown.
        /// </summary>
        public TimeSpan? HeartbeatAge
        {
            get
            {
                long stamp = Volatile.Read(ref m_heartbeatStamp);
                if (stamp == 0 || shuttingdown)
                    return null;

                return System.Diagnostics.Stopwatch.GetElapsedTime(stamp);
            }
        }

        /// <summary>
        /// Start the heartbeat and other timers
        /// </summary>
        public void Start()
        {
            Volatile.Write(ref m_heartbeatStamp, System.Diagnostics.Stopwatch.GetTimestamp());

            // The region's metrics read this scene from now until it closes (RegionMetrics).
            StatsReporter.Measurements.Register();

            HeartbeatThread = Watchdog.StartThread(new ThreadStart(Heartbeat), string.Format("Heartbeat for region {0}", RegionInfo.RegionName),
                ThreadPriority.Normal, false);

            TimingThread = Watchdog.StartThread(new ThreadStart(DoTiming), string.Format("Timing for heartbeat for region"),
                ThreadPriority.Highest, false);

            _attachmentUpdateTimer.Elapsed += new ElapsedEventHandler(attachmentUpdateTimer_Elapsed);
            _attachmentUpdateTimer.AutoReset = true;
            _attachmentUpdateTimer.Enabled = true;
        }

        /// <summary>
        /// This thread does nothing but keep the time for the heartbeat so that
        /// we can achieve the maximum simulation frame rates on situations where
        /// the frame time is less than the tick count
        /// </summary>
        void DoTiming()
        {
            if (Util.IsWindows)
            {
                IntPtr thrdHandle = GetCurrentThread();
                SetThreadPriority(thrdHandle, ThreadPriorityLevel.TimeCritical);
            }
            
            // This thread is already assigned ThreadPriority.Highest, shouldn't that be enough for most people?

            byte tickNum = 0;
            while (!shuttingdown)
            {
                Thread.Sleep(m_timespanMS);
                _timeOutSignal.Set();
                if (++tickNum >= 10)
                {
                    Watchdog.UpdateThread();
                    tickNum = 0;
                }
            }
        }

        void FlushPendingAssetUpdates()
        {
            List<KnownAssetUpdateRequest> updates;
            lock (_pendingAssetUpdates)
            {
                updates = new List<KnownAssetUpdateRequest>(_pendingAssetUpdates.Values);
                _pendingAssetUpdates.Clear();
            }

            foreach (KnownAssetUpdateRequest updateReq in updates)
            {
                DoStoreKnownAsset(updateReq.remoteClient, updateReq.attachment, updateReq.assetID, updateReq.agentID, updateReq.forDeletion);
            }
        }

        void attachmentUpdateTimer_Elapsed(object sender, ElapsedEventArgs e)
        {
            FlushPendingAssetUpdates();
        }

        /// <summary>
        /// Sets up references to modules required by the scene
        /// </summary>
        public void SetModuleInterfaces()
        {
            m_xmlrpcModule = RequestModuleInterface<IXMLRPC>();
            m_worldCommModule = RequestModuleInterface<IWorldComm>();
            XferManager = RequestModuleInterface<IXfer>();
            m_AvatarFactory = RequestModuleInterface<IAvatarFactory>();
            m_serializer = RequestModuleInterface<IRegionSerializerModule>();
            m_interregionCommsOut = RequestModuleInterface<IInterregionCommsOut>();
            m_interregionCommsIn = RequestModuleInterface<IInterregionCommsIn>();
            m_dialogModule = RequestModuleInterface<IDialogModule>();
            m_capsModule = RequestModuleInterface<ICapabilitiesModule>();

            m_transitController = new AvatarTransit.AvatarTransitController(this);
            m_connectionManager = new Connection.AvatarConnectionManager(m_capsModule, m_transitController);
        }

        #endregion

        #region Update Methods

        /// <summary>
        /// Performs per-frame updates regularly
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void Heartbeat()
        {
            Update();
        }

        /// <summary>
        /// Performs per-frame updates on the scene, this should be the central scene loop
        /// </summary>
        public override void Update()
        {
            while (!shuttingdown)
            {
                int SinceLastFrame = Environment.TickCount - m_lastUpdate;

                frameMS = Environment.TickCount;
                // The metrics' timing (RegionMetrics): the same phases as the statistics packet, taken from the high-resolution clock
                // because Environment.TickCount is too coarse to see a frame that takes a few milliseconds.
                long frameStamp = System.Diagnostics.Stopwatch.GetTimestamp();
                long otherStamp = frameStamp;
                TimeSpan otherElapsed = TimeSpan.Zero;
                try
                {
                    // Increment the frame counter
                    m_frame++;

                    // Loop it
                    if (m_frame == Int32.MaxValue)
                        m_frame = 0;

                    otherMS = Environment.TickCount;
                    otherStamp = System.Diagnostics.Stopwatch.GetTimestamp();

                    // run through entities that have scheduled themselves for
                    // updates looking for updates
                    if (m_frame % m_update_entitiesquick == 0)
                        m_sceneGraph.ProcessUpdates();

                    // Run through objects that have set llTargets
                    // checking for at_target/not_at_target (~94ms)
                    if (m_frame % m_update_targets == 0)
                        m_sceneGraph.ProcessTargets();

                    // Run through scenepresences looking for updates
                    if (m_frame % m_update_presences == 0)
                        m_sceneGraph.UpdatePresences();

                    if (m_frame % m_update_coarse_locations == 0)
                    {
                        UpdateCoarseLocations();
                    }

                    // Delete temp-on-rez stuff
                    if (m_frame % m_update_backup == 0)
                        CleanTempObjects();

                    if (m_frame % m_update_watchdog == 0)
                        Watchdog.UpdateThread();

                    if (RegionStatus != RegionStatus.SlaveScene)
                    {
                        if (m_frame % m_update_events == 0)
                            UpdateEvents();

                        if (m_frame % m_update_backup == 0)
                            UpdateStorageBackup();

                        if (m_frame % m_update_terrain == 0)
                            UpdateTerrain();

                        if (m_frame % m_update_land == 0)
                            UpdateLand();

                        otherMS = Environment.TickCount - otherMS;
                        otherElapsed = System.Diagnostics.Stopwatch.GetElapsedTime(otherStamp);

                        // if (m_frame%m_update_avatars == 0)
                        //   UpdateInWorldTime();
                        StatsReporter.SetPhysicsFPS(PhysicsScene.SimulationFPS);
                        StatsReporter.AddTimeDilation(m_timedilation);
                        StatsReporter.AddFPS(1);
                        StatsReporter.AddInPackets(0);
                        StatsReporter.SetRootAgents(m_sceneGraph.GetRootAgentCount());
                        StatsReporter.SetChildAgents(m_sceneGraph.GetChildAgentCount());
                        StatsReporter.SetObjects(m_sceneGraph.GetTotalObjectsCount());
                        StatsReporter.SetActiveObjects(m_sceneGraph.GetActiveObjectsCount());
                        frameMS = Environment.TickCount - frameMS;
                        StatsReporter.addFrameMS(frameMS);
                        StatsReporter.addPhysicsMS(physicsMS);
                        StatsReporter.addOtherMS(otherMS);
                        StatsReporter.SetActiveScripts(m_sceneGraph.GetActiveScriptsCount());
                        StatsReporter.addScriptLines(m_sceneGraph.GetScriptLPS());
                        StatsReporter.Measurements.RecordFrame(System.Diagnostics.Stopwatch.GetElapsedTime(frameStamp), otherElapsed);

                    }
                }
                catch (Exception e)
                {
                    m_log.Error("[Scene]: Failed with exception " + e.ToString() + " On Region: " + RegionInfo.RegionName);
                }
                finally
                {
                    //updateLock.ReleaseMutex();
                    // Get actual time dilation
                    float tmpval = (m_timespan / (SinceLastFrame / 1000.0f));

                    if (tmpval >= 0.95f)
                    {
                        tmpval = 1.0f;
                    }

                    m_timedilation = tmpval;

                    m_lastUpdate = Environment.TickCount;
                    Volatile.Write(ref m_heartbeatStamp, System.Diagnostics.Stopwatch.GetTimestamp());
                }


                _timeOutSignal.WaitOne();
                _timeOutSignal.Reset();
            }
        }

        private int m_landEpoch;

        /// <summary>A number that changes whenever the land does: what a presence's zone record was looked at under (<see cref="ScenePresence.RefreshPrivacy"/>).</summary>
        internal int LandEpoch
        {
            get { return Volatile.Read(ref m_landEpoch); }
        }

        private void UpdateCoarseLocations()
        {
            List<Vector3> coarseLocations;
            List<UUID> avatarUUIDs;
            List<UUID> zones;
            List<ScenePresence> presenceList;

            // Each avatar's zone is looked at before the lock: a change is applied at once and sends to the viewers, which no code that holds the region's lock may do (ADR 0049 point 4).
            foreach (ScenePresence avatar in GetAvatars())
                avatar.RefreshPrivacy();

            lock (SyncRoot)
            {
                ScenePresence.CollectCoarseLocations(this, out coarseLocations, out avatarUUIDs, out zones);
                presenceList = GetScenePresences();
            }

            // The minimap and the people list are a list for each viewer when some avatar is not open (ADR 0049 point 2): the avatars it may see, its own entry among them (the viewer finds itself in the
            // list it is sent). When every avatar is open the one list is sent as it always was.
            bool allOpen = true;
            for (int i = 0; i < zones.Count && allOpen; i++)
                allOpen = zones[i] == UUID.Zero;

            foreach (ScenePresence presence in presenceList)
            {
                // Send coarse locations to clients that are fully in the region
                if (presence.IsDeleted || presence.IsInTransit)
                    continue;

                UUID observerZone = presence.Privacy.Zone;
                if (allOpen && observerZone == UUID.Zero)
                {
                    presence.SendCoarseLocations(coarseLocations, avatarUUIDs);
                    continue;
                }

                List<Vector3> visibleLocations = new List<Vector3>(coarseLocations.Count);
                List<UUID> visibleUsers = new List<UUID>(avatarUUIDs.Count);
                for (int i = 0; i < avatarUUIDs.Count; i++)
                {
                    if (avatarUUIDs[i] == presence.UUID || ParcelPrivacy.MaySee(observerZone, zones[i]))
                    {
                        visibleLocations.Add(coarseLocations[i]);
                        visibleUsers.Add(avatarUUIDs[i]);
                    }
                }
                presence.SendCoarseLocations(visibleLocations, visibleUsers);
            }
        }

        private void SendSimStatsPackets(SimStats stats)
        {
            List<ScenePresence> StatSendAgents = GetScenePresences();

            // The Agents statistic is the number of root avatars the viewer may see (ADR 0049 point 2, question 9: each asker counts only what it can see).
            bool allOpen = true;
            int roots = 0;
            foreach (ScenePresence agent in StatSendAgents)
            {
                if (agent.IsChildAgent || agent.IsDeleted || agent.IsInTransit)
                    continue;
                roots++;
                if (agent.Privacy.Zone != UUID.Zero)
                    allOpen = false;
            }

            foreach (ScenePresence agent in StatSendAgents)
            {
                if (!(agent.IsChildAgent || agent.IsDeleted || agent.IsInTransit))
                {
                    if (allOpen)
                    {
                        agent.ControllingClient.SendSimStats(stats);
                        continue;
                    }

                    int visible = 0;
                    foreach (ScenePresence other in StatSendAgents)
                    {
                        if (!(other.IsChildAgent || other.IsDeleted || other.IsInTransit) && ParcelPrivacy.MaySee(agent, other))
                            visible++;
                    }
                    agent.ControllingClient.SendSimStats(stats.WithStat(SimStatsReporter.AgentsStatId, visible));
                }
            }
        }

        private void UpdateLand()
        {
            if (LandChannel != null)
            {
                if (LandChannel.IsLandPrimCountTainted())
                {
                    EventManager.TriggerParcelPrimCountUpdate();
                }
            }
        }

        private void UpdateTerrain()
        {
            EventManager.TriggerTerrainTick();
        }

        private void UpdateStorageBackup()
        {
            if (!m_backingup)
            {
                m_backingup = true;
                _sBackupThreadPool.Queue(BeginScheduledSceneBackup);
            }
            /*if (!m_backingup)
            {
                m_backingup = true;
                Thread backupthread = new Thread(Backup);
                backupthread.Name = "BackupWriter";
                backupthread.IsBackground = true;
                backupthread.Start();
            }*/
        }

        private void BeginScheduledSceneBackup()
        {
            Backup(false);
        }

        private void UpdateEvents()
        {
            m_eventManager.TriggerOnFrame();
            ObjectAnimations.OnFrame();
            GltfMaterials.OnFrame();
        }

        /// <summary>
        /// Perform delegate action on all clients subscribing to updates from this region.
        /// </summary>
        /// <returns></returns>
        public void Broadcast(Action<IClientAPI> whatToDo)
        {
            ForEachScenePresence(delegate(ScenePresence presence) { whatToDo(presence.ControllingClient); });
        }

        /// <summary>
        /// Perform delegate action on all clients subscribing to updates from this region.
        /// </summary>
        /// <returns></returns>
        public void Broadcast(Action<ScenePresence> whatToDo)
        {
            ForEachScenePresence(delegate(ScenePresence presence) { whatToDo(presence); });
        }

        private void AddGridReturnNotificationForUser(UUID userId, int count, Vector3 location, string objectName, string reason)
        {
            lock (m_returns)
            {
                ReturnInfo retInfo = null;
                if (m_returns.TryGetValue(userId, out retInfo))
                {
                    retInfo.count++;
                }
                else
                {
                    retInfo = new ReturnInfo();
                    retInfo.count = 1;
                    retInfo.location = location;
                    retInfo.objectName = objectName;
                    retInfo.reason = reason;

                    m_returns.Add(userId, retInfo);
                }
            }
        }


        private void RemoveSinglePotentialReturnWorker(SceneObjectGroup group)
        {
            //find the index
            LinkedListNode<PotentialTimedReturn> node;
            if (_returnGroupIndex.TryGetValue(group.UUID, out node))
            {
                _returnGroupIndex.Remove(group.UUID);
                _potentialReturnGroups.Remove(node);
            }
        }

        /// <summary>
        /// Tracks the derez of one objects so that it's excluded from the
        /// return list on the next run
        /// </summary>
        /// <param name="groups"></param>
        public void RemoveFromPotentialReturns(SceneObjectGroup group)
        {
            lock (_potentialReturnGroups)
            {
                this.RemoveSinglePotentialReturnWorker(group);
            }
        }

        /// <summary>
        /// Tracks the derez of one or more groups of objects so that they're excluded from the
        /// return list on the next run
        /// </summary>
        /// <param name="groups"></param>
        public void RemoveFromPotentialReturns(List<SceneObjectGroup> groups)
        {
            lock (_potentialReturnGroups)
            {
                foreach (SceneObjectGroup group in groups)
                {
                    this.RemoveSinglePotentialReturnWorker(group);
                }
            }
        }

        /// <summary>
        /// This function does the actual persisting of changed objects in a region.
        /// </summary>
        private DateTime m_lastBackup = DateTime.Now;
        private bool PerformBackup(bool forceBackup)
        {
            // Before this time every changed group is in what the store writes below: a prim changed after it may not be, and waits for the next store. It is when the groups were chosen, less the time
            // a group is left alone after a change (a timed backup skips a group changed in the last m_dontPersistBefore; a forced one stores every group that has changed).
            long storeStartedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            if (!forceBackup)
                storeStartedAt -= (long)(TimeSpan.FromTicks(m_dontPersistBefore).TotalSeconds * System.Diagnostics.Stopwatch.Frequency);
            List<SceneObjectGroup> groupsNeedingBackup = new List<SceneObjectGroup>();
            List<SceneObjectGroup> deletedGroups = new List<SceneObjectGroup>();
            lock (_taintedGroups)
            {
                foreach (SceneObjectGroup grp in _taintedGroups)
                {
                    if (grp.NeedsBackup(forceBackup))
                    {
                        groupsNeedingBackup.Add(grp);
                    }
                    if (grp.IsDeleted)
                    {
                        deletedGroups.Add(grp);
                    }
                }

                _taintedGroups.RemoveAll(groupsNeedingBackup);
                _taintedGroups.RemoveAll(deletedGroups);
            }

            m_lastBackup = DateTime.Now;    // last attempt

            bool wasBackupError = false;
            try
            {
                SceneObjectGroup.ProcessBulkBackup(groupsNeedingBackup, m_storageManager.DataStore, forceBackup);
            }
            catch (Exception e)
            {
                wasBackupError = true;
                m_log.ErrorFormat("[SCENE]:  Persistance failed with exception {0}, objects will not be untainted", e.ToString());

                lock (_taintedGroups)
                {
                    //readd the backup groups to the taint list
                    _taintedGroups.AddAll(groupsNeedingBackup);
                }
            }

            if (!wasBackupError)
            {
                // The objects are in the database: a map service that reads it may be told (handoff brief 123 item M1).
                EventManager.TriggerObjectsStored(storeStartedAt);

                //Mark objects as clean, including inventories
                foreach (SceneObjectGroup group in groupsNeedingBackup)
                {
                    var parts = group.GetParts();
                    lock (_taintedGroups)
                    {
                        if (!_taintedGroups.Contains(group))
                        {
                            group.HasGroupChanged = false;

                            foreach (var part in parts)
                            {
                                part.Inventory.MarkInventoryClean();
                                part.Inventory.ClearDeletedItemList();
                            }
                        }
                    }
                }
            }

            return !wasBackupError;
        }

        /// <summary>
        /// This method cleans up temp objects if expired and checks the need to auto-return others.
        /// </summary>
        private void PerformCleanup()
        {
            //test returns
            if (ShuttingDown) // if shutting down then there will be nothing to handle the return so leave till next restart
                return;

            List<SceneObjectGroup> derezGroups = new List<SceneObjectGroup>();
            lock (_potentialReturnGroups)
            {
                //first case.  if there are not groups to return, do nothing
                if (_potentialReturnGroups.Count == 0)
                {
                    return;
                }

                List<LinkedListNode<PotentialTimedReturn>> returnedGroups = new List<LinkedListNode<PotentialTimedReturn>>();

                //else, we have parts so we have to return anything valid
                LinkedListNode<PotentialTimedReturn> currNode = _potentialReturnGroups.First;
                do
                {
                    PotentialTimedReturn ret = currNode.Value;

                    //if returns have been turned off, just clear the list
                    ILandObject parcel = LandChannel.GetLandObject(
                        ret.Group.RootPart.GroupPosition.X, ret.Group.RootPart.GroupPosition.Y);

                    //not over anyone's land?
                    if (parcel == null || parcel.landData == null)
                    {
                        returnedGroups.Add(currNode);
                        continue;
                    }

                    parcel.landData.UpdateForcedAutoReturn(RegionInfo.MaxAutoReturn);
                    if (parcel.landData.OtherCleanTime == 0)
                    {
                        //returns have been disabled
                        returnedGroups.Add(currNode);
                        continue;
                    }

                    if (ret.Group.IsDeleted || ret.Group.InTransit)
                    {
                        // Leave queued to check for the next cleanup
                        continue;
                    }

                    if (ret.Group.IsAttachment)
                    {
                        //attachments should NEVER GET HERE
                        returnedGroups.Add(currNode);
                        m_log.WarnFormat("[SCENE] Attachment '{0}' {1} found in autoreturns. This should never happen", ret.Group.Name, ret.Group.UUID);
                        continue;
                    }

                    if (ret.Group.HasSittingAvatars)
                    {
                        //groups being sat upon are considered vehicles and will not be returned
                        returnedGroups.Add(currNode);
                        continue;
                    }

                    if ((RegionInfo.AllowRezzers == ProductRulesWho.OnlyEO) || (RegionInfo.Product == ProductRulesUse.PlusUse))
                    {
                        // The estate OWNER can rez in Scenic and Plus regions is exempt from auto-return.
                        if (IsEstateOwner(ret.Group.OwnerID))
                        {
                            returnedGroups.Add(currNode);
                            continue;
                        }
                        // And estate owner partner on Plus regions (if AllowPartnerRez).
                        if (RegionInfo.AllowPartnerRez && IsEstateOwnerPartner(ret.Group.OwnerID))
                        {
                            returnedGroups.Add(currNode);
                            continue;
                        }
                    }

                    if (RegionInfo.AllowRezzers != ProductRulesWho.OnlyEO)
                    {
                        if (RegionInfo.AllowPartnerRez)
                        {
                            UserProfileData parcelOwner = CommsManager.UserService.GetUserProfile(parcel.landData.OwnerID);
                            if ((parcelOwner == null) || (ret.Group.OwnerID == parcelOwner.Partner))
                            {
                                if (parcelOwner == null)
                                    m_log.WarnFormat("[LAND]: Could not fetch user profile for parcel {0}:'{1}', owner [{2}], auto-return incomplete.",
                                                                parcel.landData.LocalID, parcel.landData.Name, parcel.landData.OwnerID);
                                returnedGroups.Add(currNode);
                                continue;
                            }
                        }
                    }

                    if (parcel.landData.OwnerID != ret.Group.OwnerID &&
                        (parcel.landData.GroupID != ret.Group.GroupID ||
                        parcel.landData.GroupID == UUID.Zero))
                    {
                        // if it's not time for this part, break as the parts are sorted in order of rez time
                        if ((DateTime.Now - ret.TimeRezzed).TotalMinutes < parcel.landData.OtherCleanTime)
                            break;
                        ret.Group.DetachFromBackup();
                        derezGroups.Add(ret.Group); // Do the actual derez outside the _potentialReturnGroups lock
                        returnedGroups.Add(currNode);
                    }
                } while ((currNode = currNode.Next) != null);

                //clear out the returns
                foreach (LinkedListNode<PotentialTimedReturn> ret in returnedGroups)
                {
                    RemoveSinglePotentialReturnWorker(ret.Value.Group);
                }
            }   // end of lock (_potentialReturnGroups)

            // do the actual derez outside the lock
            foreach (SceneObjectGroup group in derezGroups)
            {
                m_log.InfoFormat("[SCENE]: Returning object '{0}' [{1}] due to parcel auto return", group.Name, group.RootPart.UUID.ToString());
                DeRezObject(null, group.RootPart.LocalId, group.RootPart.GroupID, DeRezAction.Return, UUID.Zero);

                UUID NotifyID = (group.OwnerID == group.GroupID) ? group.RootPart.LastOwnerID : group.OwnerID;
                this.AddGridReturnNotificationForUser(NotifyID, 1, group.AbsolutePosition, group.Name, "parcel auto return");
            }
        }

        private void SendReturnGridMessages()
        {
            lock (m_returns)
            {
                foreach (KeyValuePair<UUID, ReturnInfo> ret in m_returns)
                {
                    UUID transaction = UUID.Random();

                    GridInstantMessage msg = new GridInstantMessage();
                    msg.fromAgentID = new Guid(UUID.Zero.ToString()); // From server
                    msg.toAgentID = new Guid(ret.Key.ToString());
                    msg.imSessionID = new Guid(transaction.ToString());
                    msg.timestamp = (uint)Util.UnixTimeSinceEpoch();
                    msg.fromAgentName = "Server";
                    msg.dialog = (byte)19; // Object msg
                    msg.fromGroup = false;
                    msg.offline = (byte)1; //yes, store for fetching missed IMs on login
                    msg.ParentEstateID = RegionInfo.EstateSettings.ParentEstateID;
                    msg.Position = Vector3.Zero;
                    msg.RegionID = RegionInfo.RegionID.Guid;
                    msg.binaryBucket = new byte[0];
                    if (ret.Value.count > 1)
                        msg.message = string.Format("Your {0} objects were returned from {1} in region {2} due to {3}", ret.Value.count, ret.Value.location.ToString(), RegionInfo.RegionName, ret.Value.reason);
                    else
                        msg.message = string.Format("Your object {0} was returned from {1} in region {2} due to {3}", ret.Value.objectName, ret.Value.location.ToString(), RegionInfo.RegionName, ret.Value.reason);

                    IMessageTransferModule tr = RequestModuleInterface<IMessageTransferModule>();
                    if (tr != null)
                        tr.SendInstantMessage(msg, delegate(bool success) { });
                }
                m_returns.Clear();
            }
        }

        /// <summary>
        /// Backup the scene.  This acts as the main method of the backup thread.
        /// </summary>
        /// <returns></returns>
        public void Backup(bool forceBackup)
        {
            try
            {
                // Check for timed backup of region objects or forced backup
                TimeSpan elapsed = DateTime.Now - m_lastBackup;
                if (forceBackup)
                    this.FlushPendingAssetUpdates();
                if (forceBackup || (elapsed.TotalMinutes >= 5))
                    PerformBackup(forceBackup);

                // Now check for temp objects and auto-return
                this.PerformCleanup();
                this.SendReturnGridMessages();
            }
            finally
            {
                m_backingup = false;
            }
        }

        private void ForceBulkSceneObjectBackup(List<SceneObjectGroup> groups)
        {
            SceneObjectGroup.ProcessBulkBackup(groups, m_storageManager.DataStore, true);
        }

        public void AddReturn(UUID agentID, string objectName, Vector3 location, string reason)
        {
            lock (m_returns)
            {
                if (m_returns.ContainsKey(agentID))
                {
                    ReturnInfo info = m_returns[agentID];
                    info.count++;
                    m_returns[agentID] = info;
                }
                else
                {
                    ReturnInfo info = new ReturnInfo();
                    info.count = 1;
                    info.objectName = objectName;
                    info.location = location;
                    info.reason = reason;
                    m_returns[agentID] = info;
                }
            }
        }

        #endregion

        #region Load Terrain

        public void SaveTerrain()
        {
            m_storageManager.DataStore.StoreTerrain(Heightmap.GetDoubles(), RegionInfo.RegionID, Heightmap.RevisionNumber);
        }

        /// <summary>
        /// Loads the World heightmap
        /// </summary>
        public override void LoadWorldMap()
        {
            try
            {
                Tuple<double[,], int> map = m_storageManager.DataStore.LoadTerrain(RegionInfo.RegionID);
                if (map.Item1 == null)
                {
                    m_log.Info("[TERRAIN]: No default terrain. Generating a new terrain.");
                    Heightmap = new TerrainChannel();

                    m_storageManager.DataStore.StoreTerrain(Heightmap.GetDoubles(), RegionInfo.RegionID, Heightmap.IncrementRevisionNumber());
                }
                else
                {
                    Heightmap = new TerrainChannel(map.Item1, map.Item2);
                }
            }
            catch (Exception e)
            {
                m_log.Warn("[TERRAIN]: Scene.cs: LoadWorldMap() - Failed with exception " + e.ToString());
            }
        }

        private int m_mapTileTaints;

        /// <summary>How many times the map tile has been marked as tainted for a reason (a test seam: the terrain materials never taint the tile).</summary>
        internal int MapTileTaintCount { get { return System.Threading.Volatile.Read(ref m_mapTileTaints); } }

        /// <summary>
        /// Marks the world map as tainted. The change has been **stored** by the time this is called, except for a prim change (<see cref="WorldMapTaintReason.PrimChange"/>), which is made in memory and
        /// stored later by the backup: a map service reads the databases, so the notice to it is held until the store has written the prim (<c>EventManager.OnObjectsStored</c>). Counts the taint and tells
        /// <c>EventManager.OnMapTileTainted</c> (the module that notifies a map service, handoff brief 123 item M1); it may be called from the frame thread and does no other work.
        /// </summary>
        /// <param name="reason">What is the source of the taint?</param>
        public override void MarkMapTileTainted(WorldMapTaintReason reason)
        {
            MarkMapTileTainted(reason, -1);
        }

        private void MarkMapTileTainted(WorldMapTaintReason reason, int pcode)
        {
            System.Threading.Interlocked.Increment(ref m_mapTileTaints);
            EventManager.TriggerMapTileTainted(reason, pcode);
        }

        /// <summary>
        /// If the prim qualifies to make a mark on the map, mark the world map as tainted. An attachment is never on the map.
        /// </summary>
        /// <param name="part">The SOP that is being looked at for possibly being the source of the taint.</param>
        public override void MarkMapTileTainted(SceneObjectPart part)
        {
            if (
                part.Shape.PCode != (byte)PCode.Tree && part.Shape.PCode != (byte)PCode.NewTree && part.Shape.PCode != (byte)PCode.Grass
                && (part.Flags & (PrimFlags.Physics | PrimFlags.Temporary | PrimFlags.TemporaryOnRez)) == 0
                && part.Scale.X > 1f && part.Scale.Y > 1f && part.Scale.Z > 1f
                && (part.ParentGroup == null || !part.ParentGroup.IsAttachment)
                && part.AbsolutePosition.Z - GetGroundAt((int)part.AbsolutePosition.X, (int)part.AbsolutePosition.Y) <= 256f
            )
            {
                // Object qualifies to show on the world map.
                // See MapImageModule::DrawObjectVolume for details on how this is checked.
                MarkMapTileTainted(WorldMapTaintReason.PrimChange, part.Shape.PCode);
            }
        }

        /// <summary>
        /// Register this region with a grid service
        /// </summary>
        /// <exception cref="System.Exception">Thrown if registration of the region itself fails.</exception>
        public void RegisterRegionWithGrid()
        {
            RegisterCommsEvents();

            // These two 'commands' *must be* next to each other or sim rebooting fails.
            m_sceneGridService.RegisterRegion(m_interregionCommsOut, RegionInfo);
            Dictionary<string, string> dGridSettings = m_sceneGridService.GetGridSettings();

            if (dGridSettings.ContainsKey("allow_forceful_banlines"))
            {
                if (dGridSettings["allow_forceful_banlines"] != "TRUE")
                {
                    m_log.Info("[GRID]: Grid is disabling forceful parcel banlists");
                    EventManager.TriggerSetAllowForcefulBan(false);
                }
                else
                {
                    m_log.Info("[GRID]: Grid is allowing forceful parcel banlists");
                    EventManager.TriggerSetAllowForcefulBan(true);
                }
            }
        }

        public override async Task InformNeighborsImUp()
        {
            await _surroundingRegions.RefreshNeighborsFromStorage();
            _surroundingRegions.SendRegionUpToNeighbors();
        }

        #endregion

        #region Load Land

        public void loadAllLandObjectsFromStorage(UUID regionID)
        {
            m_log.Info("[SCENE]: Loading land parcel definitions from storage");
            List<LandData> landData = m_storageManager.DataStore.LoadLandObjects(regionID);

            // Apply any region product type limitations. Fix any cases where land parcels were group tagged
            // or sold before a region began checking whatever current restrictions are supposed to be in place.
            m_log.InfoFormat("[SCENE]: Examining {0} parcels and repairing or applying restricted region product settings as needed...", landData.Count);
            foreach (LandData parcel in landData)
            {
                int origLocalID = parcel.LocalID;
                UUID origParcelID = parcel.GlobalID;
                UUID origOwner = parcel.OwnerID;
                UUID origGroup = parcel.GroupID;
                bool origGroupOwned = parcel.IsGroupOwned;
                uint origFlags = parcel.Flags;

                m_log.WarnFormat("[LAND]: Parcel init {0} [{1}] flags={2} owner={3} group={4} groupOwned={5}",
                    origLocalID, origParcelID, origFlags.ToString("X8"), origOwner, origGroup, origGroupOwned);

                // Override: Parcels in Plus regions are always [x] Public access parcels
                if (RegionInfo.Product == ProductRulesUse.PlusUse)
                    parcel.Flags &= ~(uint)ParcelFlags.UseAccessList;

                if (parcel.OwnerID == UUID.Zero)
                {
                    parcel.OwnerID = RegionInfo.EstateSettings.EstateOwner;
                    parcel.IsGroupOwned = false;
                    parcel.GroupID = UUID.Zero;
                    parcel.AuthBuyerID = UUID.Zero;
                    parcel.ClearSaleInfo();
                    m_log.WarnFormat("[SCENE]: Parcel {0} [{1}] had no owner - repaired (reclaimed) to Estate Owner [{2}]", parcel.LocalID, parcel.GlobalID, parcel.OwnerID);
                }

                // Check for inconsistencies in group-owned parcels.
                if (parcel.IsGroupOwned)
                {
                    if (parcel.GroupID == UUID.Zero)
                        parcel.IsGroupOwned = false;
                    else
                        parcel.OwnerID = parcel.GroupID;
                }

                // These are the region product checks, broken into separate product rules.
                if (RegionInfo.AllowOwners == ProductRulesWho.OnlyEO)
                {
                    // Must be owned by the estate owner
                    parcel.OwnerID = RegionInfo.EstateSettings.EstateOwner;
                    parcel.IsGroupOwned = false;
                    parcel.GroupID = UUID.Zero;
                    parcel.ClearSaleInfo();
                }
                if (!RegionInfo.AllowSales)
                {
                    // Not allowed to be sold.
                    parcel.ClearSaleInfo();
                }
                if (!RegionInfo.AllowDeeding)
                {
                    // Can be owned by someone else or tagged with a group, but not owned by one
                    if (parcel.IsGroupOwned)
                    {
                        parcel.OwnerID = RegionInfo.EstateSettings.EstateOwner;
                        parcel.IsGroupOwned = false;
                    }
                }
                if (!RegionInfo.AllowGroupTags)
                {
                    // Can be owned by someone else but not tagged with a group
                    if (parcel.IsGroupOwned)
                    {
                        parcel.OwnerID = RegionInfo.EstateSettings.EstateOwner;
                        parcel.IsGroupOwned = false;
                    }
                    parcel.GroupID = UUID.Zero;
                }

                // Check for changes
                if (origLocalID != parcel.LocalID)
                    m_log.WarnFormat("[LAND]: Parcel init changed local ID {0} -> {1}", origLocalID, parcel.LocalID);
                if (origParcelID != parcel.GlobalID)
                    m_log.WarnFormat("[LAND]: Parcel init changed parcel ID {0} -> {1}", origParcelID, parcel.GlobalID);
                if (origFlags != parcel.Flags)
                    m_log.WarnFormat("[LAND]: Parcel init changed flags {0} -> {1}", origFlags.ToString("X8"), parcel.Flags.ToString("X8"));
                if (origOwner != parcel.OwnerID)
                    m_log.WarnFormat("[LAND]: Parcel init changed owner {0} -> {1}", origParcelID, parcel.GlobalID);
                if (origGroup != parcel.GroupID)
                    m_log.WarnFormat("[LAND]: Parcel init changed group {0} -> {1}", origGroup, parcel.GroupID);
                if (origGroupOwned != parcel.IsGroupOwned)
                    m_log.WarnFormat("[LAND]: Parcel init changed group-owned {0} -> {1}", origGroupOwned, parcel.IsGroupOwned);
            }   // foreach parcel

            if (LandChannel != null)
            {
                if (landData.Count == 0)
                {
                    EventManager.TriggerNoticeNoLandDataFromStorage();
                }
                else
                {
                    EventManager.TriggerIncomingLandDataFromStorage(landData);
                }
            }
            else
            {
                m_log.Error("[SCENE]: Land Channel is not defined. Cannot load from storage!");
            }
        }

        #endregion

        #region Primitives Methods

        /// <summary>
        /// Adds a group to the taint list to be persisted
        /// </summary>
        /// <param name="group"></param>
        public void SetGroupTainted(SceneObjectGroup group)
        {
            lock (_taintedGroups)
            {
                _taintedGroups.Add(group);
            }
        }

        public void InspectForAutoReturn(SceneObjectGroup group, LandData landData)
        {
            //groups sat upon are considered vehicles and are never returned
            if (group.HasSittingAvatars)
                return;

            landData.UpdateForcedAutoReturn(RegionInfo.MaxAutoReturn);
            if (landData.OtherCleanTime != 0)
            {
                if (landData.OwnerID != group.OwnerID &&
                   (landData.GroupID != group.GroupID || landData.GroupID == UUID.Zero))
                {
                    lock (_potentialReturnGroups)
                    {
                        if (!_returnGroupIndex.ContainsKey(group.UUID))
                        {
                            LinkedListNode<PotentialTimedReturn> groupNode = new LinkedListNode<PotentialTimedReturn>(new PotentialTimedReturn(group));
                            _returnGroupIndex.Add(group.UUID, groupNode);
                            _potentialReturnGroups.AddLast(groupNode);
//                            m_log.WarnFormat("[SCENE]: Added {0} to potential auto-returns.", group.Name);
                        }
                    }
                }
            }
        }

        public void InspectForAutoReturn(SceneObjectGroup group)
        {
            ILandObject parcel = LandChannel.GetLandObject(group.RootPart.GroupPosition.X, group.RootPart.GroupPosition.Y);
            if ((parcel == null) || (parcel.landData == null))
                return;
            InspectForAutoReturn(group, parcel.landData);
        }

        bool IsBadUserLoad(SceneObjectGroup group)
        {
            if (IsBadUser(group.OwnerID))
            {
                m_log.WarnFormat("Refusing to load '{0}', bad owner {1}.", group.Name, group.OwnerID);
                return true;
            }
            return false;
        }

        bool IsBlacklistedLoad(SceneObjectGroup group)
        {
            if (IsBlacklistedOwner(group.OwnerID))
            {
                m_log.WarnFormat("Refusing to load '{0}', blacklisted owner {1}.", group.Name, group.OwnerID);
                return true;
            }
            if (IsBlacklistedName(group.Name))
            {
                m_log.WarnFormat("Refusing to load '{0}', blacklisted name, owned by {1}.", group.Name, group.OwnerID);
                return true;
            }

            foreach (SceneObjectPart part in group.GetParts())
            {
                if (IsBlacklistedCreator(part.CreatorID))
                {
                    m_log.WarnFormat("Refusing to load '{0}', blacklisted creator part {1}, owned by {2}.", group.Name, part.UUID, group.OwnerID);
                    return true;
                }
            };

            return false;
        }

        /// <summary>
        /// Loads the World's objects
        /// </summary>
        public virtual void LoadPrimsFromStorage(UUID regionID)
        {
            m_log.Info("[SCENE]: Loading objects from datastore");

            List<SceneObjectGroup> PrimsFromDB = m_storageManager.DataStore.LoadObjects(regionID);
            List<uint> returnIds = new List<uint>();
            foreach (SceneObjectGroup group in PrimsFromDB)
            {
                if (group.RootPart == null)
                {
                    m_log.ErrorFormat("[SCENE] Found a SceneObjectGroup with m_rootPart == null and {0} children",
                                      group.GetParts().Count);
                }

                if (IsBadUserLoad(group) || IsBlacklistedLoad(group))
                    continue;   // already reported above

                group.ForEachPart(delegate(SceneObjectPart part)
                {
                    /// This fixes inconsistencies between this part and the root part.
                    /// In the past, there was a bug in Link operations that did not force
                    /// these permissions on child prims when linking.
                    part.SyncChildPermsWithRoot();
                });

                AddRestoredSceneObject(group, true, true);
                SceneObjectPart rootPart = group.GetChildPart(group.UUID);
                group.RecalcScriptedStatus();
                rootPart.TrimPermissions();

                // Check if it rezzed off-world...
                Vector3 groupPos = group.AbsolutePosition;
                if (!Util.IsValidRegionXY(groupPos))
                {
                    m_log.ErrorFormat("[SCENE]: Returning off-world object '{0}' at {1},{2},{3} owner={4}",
                        group.Name, groupPos.X, groupPos.Y, groupPos.Z, group.OwnerID.ToString());
                    UUID NotifyID = (group.OwnerID == group.GroupID) ? group.RootPart.LastOwnerID : group.OwnerID;
                    AddReturn(NotifyID, group.Name, group.AbsolutePosition, "objects found off-world at region start");
                    returnIds.Add(group.RootPart.LocalId);
                }
            }
            m_log.Info("[SCENE]: Loaded " + PrimsFromDB.Count.ToString() + " SceneObject(s)");
            m_log.InfoFormat("[STATS]: PHYSICS_PRIMS_VERTS,{0},{1}", PhysicsScene.Mesher.TotalProcessedPrims, PhysicsScene.Mesher.TotalProcessedVerts);

            // Now clean up the off-world objects
            if (returnIds.Count > 0)
                DeRezObjects(null, returnIds, UUID.Zero, DeRezAction.Return, UUID.Zero);

            //begin simulating
            m_sceneGraph.PhysicsScene.Simulating = true;
        }

        public Vector3 GetRezLocationWithBoundingBox(UUID AgentId, Vector3 rayStart, Vector3 rayEnd, Vector3 scale)
        {
            float waterLevel = Convert.ToSingle(this.RegionInfo.RegionSettings.WaterHeight);
            // First check to see if we are trying to rez underwater
            if (rayEnd.Z <= waterLevel)
            {
                // Can be smarter about where to place the object based on the avatar?
                ScenePresence agent = null;
                if (AgentId != UUID.Zero)
                    agent = GetScenePresence(AgentId);

                // Check if the user camera is above or below the water.
                if ((agent != null) && (agent.CameraPosition.Z >= waterLevel))
                {
                    // User is rezzing and their camera is above the waterline. So
                    // calculate where the ray crosses the waterline and stop it there.
                    float rayDeltaZ = rayStart.Z - rayEnd.Z;
                    float waterDeltaZ = rayStart.Z - waterLevel;
                    Vector3 rayDelta = rayStart - rayEnd;
                    if (rayDeltaZ != 0.0f)
                    {
                        Vector3 waterDelta = rayDelta * (waterDeltaZ / rayDeltaZ);
                        rayEnd = rayStart - waterDelta; // update our target
                    }
                }
            }

            //offsets Z axis by bounding box
            Vector3 zoffset = new Vector3(0, 0, scale.Z / 2.0f);
            return rayEnd + zoffset;
        }

        public Vector3 GetNewRezLocation(Vector3 RayStart, Vector3 RayEnd, UUID RayTargetID, Quaternion rot, byte bypassRayCast, byte RayEndIsIntersection,
            bool frontFacesOnly, Vector3 scale, bool FaceCenter, UUID AgentId)
        {
            Vector3 pos = Vector3.Zero;
            if (RayEndIsIntersection == (byte)1)
            {
                pos = RayEnd;
                return pos;
            }

            if (RayTargetID != UUID.Zero)
            {
                SceneObjectPart target = GetSceneObjectPart(RayTargetID);

                Vector3 direction = Vector3.Normalize(RayEnd - RayStart);
                Vector3 AXOrigin = new Vector3(RayStart.X, RayStart.Y, RayStart.Z);
                Vector3 AXdirection = new Vector3(direction.X, direction.Y, direction.Z);

                if (target != null)
                {
                    pos = target.AbsolutePosition;
                    //m_log.Info("[OBJECT_REZ]: TargetPos: " + pos.ToString() + ", RayStart: " + RayStart.ToString() + ", RayEnd: " + RayEnd.ToString() + ", Volume: " + Util.GetDistanceTo(RayStart,RayEnd).ToString() + ", mag1: " + Util.GetMagnitude(RayStart).ToString() + ", mag2: " + Util.GetMagnitude(RayEnd).ToString());

                    // TODO: Raytrace better here

                    //EntityIntersection ei = m_sceneGraph.GetClosestIntersectingPrim(new Ray(AXOrigin, AXdirection));
                    Ray NewRay = new Ray(AXOrigin, AXdirection);

                    // Ray Trace against target here
                    EntityIntersection ei = target.TestIntersectionOBB(NewRay, Quaternion.Identity, frontFacesOnly, FaceCenter);

                    // Un-comment out the following line to Get Raytrace results printed to the console.
                    // m_log.Info("[RAYTRACERESULTS]: Hit:" + ei.HitTF.ToString() + " Point: " + ei.ipoint.ToString() + " Normal: " + ei.normal.ToString());
                    float ScaleOffset = 0.5f;

                    // If we hit something
                    if (ei.HitTF)
                    {
                        Vector3 scaleComponent = new Vector3(ei.AAfaceNormal.X, ei.AAfaceNormal.Y, ei.AAfaceNormal.Z);
                        if (scaleComponent.X != 0) ScaleOffset = scale.X;
                        if (scaleComponent.Y != 0) ScaleOffset = scale.Y;
                        if (scaleComponent.Z != 0) ScaleOffset = scale.Z;
                        ScaleOffset = Math.Abs(ScaleOffset);
                        Vector3 intersectionpoint = new Vector3(ei.ipoint.X, ei.ipoint.Y, ei.ipoint.Z);
                        Vector3 normal = new Vector3(ei.normal.X, ei.normal.Y, ei.normal.Z);
                        // Set the position to the intersection point
                        Vector3 offset = (normal * (ScaleOffset / 2f));
                        pos = (intersectionpoint + offset);
                    }

                    return pos;
                }
                else
                {
                    // We don't have a target here, so we're going to raytrace all the objects in the scene.

                    EntityIntersection ei = m_sceneGraph.GetClosestIntersectingPrim(new Ray(AXOrigin, AXdirection), true, false);

                    // Un-comment the following line to print the raytrace results to the console.
                    //m_log.Info("[RAYTRACERESULTS]: Hit:" + ei.HitTF.ToString() + " Point: " + ei.ipoint.ToString() + " Normal: " + ei.normal.ToString());

                    if (ei.HitTF)
                    {
                        pos = new Vector3(ei.ipoint.X, ei.ipoint.Y, ei.ipoint.Z);
                    } else
                    {
                        // fall back to our stupid functionality
                        pos = GetRezLocationWithBoundingBox(AgentId, RayStart, RayEnd, scale);
                    }

                    return pos;
                }
            }
            else
            {
                // fall back to our stupid functionality
                pos = GetRezLocationWithBoundingBox(AgentId, RayStart, RayEnd, scale);
                return pos;
            }
        }

        public bool CheckLandImpact(ILandObject parcel, int landImpact, out string reason)
        {
            int primsTotal = parcel.getSimulatorMaxPrimCount(parcel);
            int regionLimit = this.RegionInfo.PrimLimit;
            int regionUsed = this.RegionInfo.PrimTotal;
            int primsUsed = parcel.landData.SimwidePrims;
//            m_log.WarnFormat("[PrimLimit]: Total={0} Owner={1} Group={2} Other={3} Selected {4} (UsedTotal={5} SimwidePrims={6})",
//                primsTotal, parcel.landData.OwnerPrims, parcel.landData.GroupPrims, parcel.landData.OtherPrims, parcel.landData.SelectedPrims, primsUsed, parcel.landData.SimwidePrims);

            // Enforce the region-wide limit in all cases.
            if ((regionLimit > 0) && (regionUsed + landImpact > regionLimit))
            {
                reason = "region";
                return false;   // Absolute limit reached (e.g. 45K prims)
            }

            // Check if prims needed exceeds prims available to that parcel owner
            if (this.RegionInfo.EnforcePrimLimits && (landImpact + primsUsed > primsTotal))
            {
                reason = "parcel";
                return false;
            }

            reason = String.Empty;
            return true;
        }

        public const int REZ_OK = 0;
        public const int REZ_NOT_PERMITTED = 1;
        public const int REZ_PARCEL_LAND_IMPACT = 2;
        public const int REZ_REGION_LAND_IMPACT = 3;
        public const int REZ_NO_LAND_PARCEL = 4;
        public const int REZ_REGION_SCENIC = 5;
        public virtual int CheckRezError(UUID ownerID, UUID objectID, Vector3 pos, bool isTemp, int landImpact)
        {
            if (IsBadUser(ownerID))
                return REZ_NOT_PERMITTED;

            if (!Permissions.CanRezObject(0, ownerID, objectID, pos, false))
            {
                if (RegionInfo.Product == ProductRulesUse.ScenicUse)
                    return REZ_REGION_SCENIC;
                else
                    return REZ_NOT_PERMITTED;
            }
            string reason = String.Empty;
            ILandObject parcel = LandChannel.GetLandObject(pos.X, pos.Y);
            if (parcel == null)
                return REZ_NO_LAND_PARCEL;

            if (!CheckLandImpact(parcel, landImpact, out reason))
            {
                if (reason == "region")
                    return REZ_REGION_LAND_IMPACT;
                else
                    return REZ_PARCEL_LAND_IMPACT;
            }

            return REZ_OK;
        }

        public virtual void AddNewPrim(UUID ownerID, UUID groupID, Vector3 RayEnd, Quaternion rot, PrimitiveBaseShape shape,
                                       byte bypassRaycast, Vector3 RayStart, UUID RayTargetID,
                                       byte RayEndIsIntersection, IClientAPI remoteClient)
        {
            Vector3 pos = GetNewRezLocation(RayStart, RayEnd, RayTargetID, rot, bypassRaycast, RayEndIsIntersection, true, new Vector3(0.5f, 0.5f, 0.5f), false, remoteClient.AgentId);
            string reason = String.Empty;
            int landImpact = 1;

            if (IsBadUser(ownerID))
                return;

            // Pass 0 for landImpact here so that it can be tested separately.
            if (Permissions.CanRezObject(0, ownerID, UUID.Zero, pos, false))
            {
                reason = ". Cannot determine land parcel at "+(int)pos.X+","+(int)pos.Y;
                ILandObject parcel = LandChannel.GetLandObject(pos.X, pos.Y);
                if (parcel != null)
                {
                    if (CheckLandImpact(parcel, landImpact, out reason))
                    {
                        AddNewPrim(ownerID, groupID, pos, rot, shape, true, true);
                        return;
                    }
                    if (reason == "region")
                        reason = " because it would exceed the region land impact (LI) limit.";
                    else
                        reason = " because it would exceed the land impact (LI) limit.";
                }
            }
            else
            {
                if (RegionInfo.Product == ProductRulesUse.ScenicUse)
                    reason = ".  Only the Estate Owner or partner can create objects on a scenic region.";
                else
                    reason = ".  The owner of this land does not allow it.  Use About Land to see land parcel ownership.";
            }

            if (remoteClient != null)
            {
                string spos = Convert.ToInt16(pos.X).ToString() + "," + Convert.ToInt16(pos.Y).ToString() + "," + Convert.ToInt16(pos.Z).ToString();
                remoteClient.SendAlertMessage("You cannot create object at <" + spos + "> " + reason);
            }
        }

        public void ApplyDefaultPerms(SceneObjectPart part)
        {
            // Try to apply the avatar's preferred default permissions from AgentPrefs.
            ScenePresence sp = GetScenePresence(part.OwnerID);
            if (sp == null) return;
            AgentPreferencesData prefs = sp.AgentPrefs;
            if (prefs == null) return;

            part.NextOwnerMask = prefs.PermNextOwner & part.BaseMask;
            part.GroupMask = prefs.PermGroup & part.BaseMask;
            part.EveryoneMask = prefs.PermEveryone & part.BaseMask;

            // Check if trying to set the Export flag.
            if ((prefs.PermEveryone & (uint)PermissionMask.Export) != 0)
            {
                // Attempting to set export flag.
                if ((part.OwnerMask & (uint)PermissionMask.Export) == 0 || (part.BaseMask & (uint)PermissionMask.Export) == 0 || (part.NextOwnerMask & (uint)PermissionMask.All) != (uint)PermissionMask.All)
                    part.EveryoneMask &= ~(uint)PermissionMask.Export;
            }

            // If the owner has not provided full rights (MCT) for NextOwner, clear the Export flag.
            if ((part.NextOwnerMask &(uint)PermissionMask.All) != (uint)PermissionMask.All)
                part.EveryoneMask &= ~(uint)PermissionMask.Export;
        }

        public virtual SceneObjectGroup AddNewPrim(
            UUID ownerID, UUID groupID, Vector3 pos, Quaternion rot, PrimitiveBaseShape shape, bool rezSelected, bool sessionPerms)
        {
            //m_log.DebugFormat(
            //    "[SCENE]: Scene.AddNewPrim() pcode {0} called for {1} in {2}", shape.PCode, ownerID, RegionInfo.RegionName);

            // If an entity creator has been registered for this prim type then use that
            if (m_entityCreators.ContainsKey((PCode)shape.PCode))
                return m_entityCreators[(PCode)shape.PCode].CreateEntity(ownerID, groupID, pos, rot, shape);

            // Otherwise, use this default creation code;
            SceneObjectGroup sceneObject = new SceneObjectGroup(ownerID, pos, rot, shape, rezSelected);
            if (sessionPerms) ApplyDefaultPerms(sceneObject.RootPart);
            sceneObject.SetGroup(groupID, null);
            AddNewSceneObject(sceneObject, true);

            return sceneObject;
        }

        /// <summary>
        /// Add an object into the scene that has come from storage
        /// </summary>
        ///
        /// <param name="sceneObject"></param>
        /// <param name="attachToBackup">
        /// If true, changes to the object will be reflected in its persisted data
        /// If false, the persisted data will not be changed even if the object in the scene is changed
        /// </param>
        /// <param name="alreadyPersisted">
        /// If true, we won't persist this object until it changes
        /// If false, we'll persist this object immediately
        /// </param>
        /// <returns>
        /// true if the object was added, false if an object with the same uuid was already in the scene
        /// </returns>
        public bool AddRestoredSceneObject(
            SceneObjectGroup sceneObject, bool attachToBackup, bool alreadyPersisted)
        {
            return m_sceneGraph.AddRestoredSceneObject(sceneObject, attachToBackup, alreadyPersisted);
        }

        public bool AddSceneObjectFromOtherSceneToSceneGraph(SceneObjectGroup sceneObject, bool attachToBackup)
        {
            if (attachToBackup)
            {
                sceneObject.ForceInventoryPersistence();
                sceneObject.HasGroupChanged = true;
            }

            return m_sceneGraph.AddGroupToSceneGraph(sceneObject, attachToBackup, false, false, true);
        }

        /// <summary>
        /// Add a newly created object to the scene
        /// </summary>
        /// <param name="sceneObject"></param>
        /// <param name="attachToBackup">
        /// If true, the object is made persistent into the scene.
        /// If false, the object will not persist over server restarts
        /// </param>
        public bool AddNewSceneObject(SceneObjectGroup sceneObject, bool attachToBackup)
        {
            return m_sceneGraph.AddNewSceneObject(sceneObject, attachToBackup);
        }

        /// <summary>
        /// Delete every object from the scene
        /// </summary>
        public void DeleteAllSceneObjects()
        {
            lock (Entities)
            {
                ICollection<EntityBase> entities = new List<EntityBase>(Entities);

                foreach (EntityBase e in entities)
                {
                    if (e is SceneObjectGroup)
                    {
                        SceneObjectGroup sog = (SceneObjectGroup)e;
                        if (!sog.IsAttachment)
                            DeleteSceneObject(sog, false);
                    }
                }
            }
        }

        /// <summary>
        /// Provides a delegate to determine which objects to SKIP/EXCLUDE from the deletions.
        /// </summary>
        /// <param name="target">An object to test.</param>
        /// <returns>Returns true if the target object should be excluded from the deletions.</returns>
        public delegate bool SOGFilter( SceneObjectGroup target);

        /// <summary>
        /// Delete every object from the scene except those matching callback
        /// </summary>
        public void DeleteAllSceneObjectsExcept(SOGFilter ShouldSkipDelete)
        {
            lock (Entities)
            {
                ICollection<EntityBase> entities = new List<EntityBase>(Entities);

                foreach (EntityBase e in entities)
                {
                    if (e is SceneObjectGroup)
                    {
                        SceneObjectGroup sog = (SceneObjectGroup)e;
                        if (!sog.IsAttachment)
                            if (!ShouldSkipDelete(sog))
                                DeleteSceneObject(sog, false);
                    }
                }
            }
        }

        /// <summary>
        /// Synchronously delete the given object from the scene.
        /// If persist is true, also immediately pulls the object from the DB.
        /// </summary>
        /// <param name="group">The scene object in question.</param>
        /// <param name="silent">Suppress broadcasting changes to other clients.</param>
        /// <param name="fromCrossing">True if removing object due to it leaving the region.</param>
        /// <param name="silent">True when the database should be updated.</param>
        public void DeleteSceneObject(SceneObjectGroup group, bool silent, bool fromCrossing, bool persist)
        {
            if (!group.IsAttachment)    // Optimization, can't sit on something you're wearing
            {
                // Unsit the avatars sitting on the parts
                group.ForEachSittingAvatar((ScenePresence sp) =>
                {
                    if (!sp.IsChildAgent)
                        sp.StandUp(fromCrossing, false);
                });
            }

            // Serialize calls to RemoveScriptInstances to avoid
            // deadlocking on m_parts inside SceneObjectGroup
            lock (m_deleting_scene_object)
            {
                group.RemoveScriptInstances();
            }

            JoltPrim physActor = group.RootPart.PhysActor;

            if (RemoveSceneObject(group, false, persist, fromCrossing))
            {
                EventManager.TriggerObjectBeingRemovedFromScene(group);
                EventManager.TriggerParcelPrimCountTainted();
            }

            group.DeleteGroup(silent, fromCrossing);

            if (physActor != null)
            {
                PhysicsScene.RemovePrim(physActor);
            }
        }

        /// <summary>
        /// Normal, non-crossing method to synchronously delete the given object from the scene.
        /// Also immediately pulls the object from the DB.
        /// </summary>
        /// <param name="group">The scene object in question.</param>
        /// <param name="silent">Suppress broadcasting changes to other clients.</param>
        public void DeleteSceneObject(SceneObjectGroup group, bool silent)
        {
            DeleteSceneObject(group, silent, false, true);
        }

        /// <summary>
        /// Synchronously delete the given object from the scene.  Does not pull the object
        /// from the DB
        /// </summary>
        /// <param name="group">Object Id</param>
        /// <param name="silent">Suppress broadcasting changes to other clients.</param>
        public void DeleteSceneObjectNoPersist(SceneObjectGroup group, bool silent)
        {
            this.DeleteSceneObject(group, silent, false, false);
        }

        public void DeleteSceneObjects(IEnumerable<SceneObjectGroup> groups, bool silent)
        {
            foreach (SceneObjectGroup group in groups)
            {
                this.DeleteSceneObjectNoPersist(group, silent);
            }

            m_storageManager.DataStore.BulkRemoveObjects(groups);
        }

        /// <summary>
        /// Unlink the given object from the scene.
        /// </summary>
        /// <param name="uuid">Id of object.</param>
        /// <returns>true if the object was in the scene, false if it was not</returns>
        /// <param name="softDelete">If true, only deletes from scene, but keeps object in database.</param>
        /// <param name="persist">Whether or not to make database modifications</param>
        public bool RemoveSceneObject(SceneObjectGroup group, bool softDelete, bool persist, bool fromCrossing)
        {
            if (persist)
            {
                RemoveFromPotentialReturns(group);

                if (!softDelete && group.IsPersisted)
                {
                    m_storageManager.DataStore.RemoveObject(group.UUID,
                                                            m_regInfo.RegionID);
                }
            }

            return m_sceneGraph.RemoveGroupFromSceneGraph(group.LocalId, softDelete, fromCrossing);
        }

        // Bad user list will auto-clear after an hour rather than clearing immediately after a nuke command completes.
        // This gives other regions a chance to issue the nuke as well, otherwise this one will let the objects back.
        private List<UUID> _badUsers = new List<UUID>();
        private DateTime _lastBad = new DateTime();
        public void AddBadUser(UUID agentId)
        {
            lock (_badUsers)
            {
                if (!_badUsers.Contains(agentId))
                    _badUsers.Add(agentId);
                _lastBad = DateTime.Now;
            }
        }
        public bool IsBadUser(UUID agentId)
        {
            if (IsBlacklistedOwner(agentId))
                return true;

            lock (_badUsers)
            {
                TimeSpan elapsed = DateTime.Now.Subtract(_lastBad);
                if (elapsed.TotalMinutes >= 60)
                {
                    _badUsers.Clear();
                    return false;
                }
                return _badUsers.Contains(agentId);
            }
        }

        public float GetGroundAt(int x, int y)
        {
            // Clamp to valid position
            if (x < 0)
                x = 0;
            else if (x >= this.Heightmap.Width)
                x = this.Heightmap.Width - 1;
            if (y < 0)
                y = 0;
            else if (y >= this.Heightmap.Height)
                y = this.Heightmap.Height - 1;

            return (float)this.Heightmap[x, y];
        }

        public Vector3 NearestLegalPos(Vector3 pos)
        {
            int maxX = this.Heightmap.Width - 1;
            int maxY = this.Heightmap.Height - 1;
            Vector3 best = pos;

            if (best.X > (float)maxX)
                best = best.WithX((float)maxX);
            if (best.Y > (float)maxY)
                best = best.WithY((float)maxY);

            float minZ = GetGroundAt((int)best.X, (int)best.Y);
            if (best.X < 0.0f)
                best = best.WithX(0.0f);
            if (best.Y < 0.0f)
                best = best.WithY(0.0f);
            if (best.Z < minZ)
                best = best.WithZ(minZ);

            return best;
        }

        /// <summary>
        /// Move the given scene object into a new region depending on which region its absolute position has moved
        /// into.
        ///
        /// This method locates the new region handle and offsets the prim position for the new region
        /// </summary>
        /// <param name="attemptedPosition">the attempted out of region position of the scene object</param>
        /// <param name="grp">the scene object that we're crossing</param>
        public bool CrossPrimGroupIntoNewRegion(Vector3 attemptedPosition, SceneObjectGroup grp, bool silent)
        {
            if (grp == null)
                return false;
            if (grp.IsDeleted)
                return false;

            int thisx = (int)RegionInfo.RegionLocX;
            int thisy = (int)RegionInfo.RegionLocY;
            int newx = thisx;
            int newy = thisy;
            ulong newRegionHandle = 0;
            Vector3 pos = attemptedPosition;

            if (attemptedPosition.X >= Constants.OUTSIDE_REGION)
            {
                // x + 1
                newx = thisx + 1;
                pos = pos.WithX(((pos.X - Constants.RegionSize)));
            }
            else if (attemptedPosition.X < Constants.OUTSIDE_REGION_NEGATIVE_EDGE)
            {
                newx = thisx - 1;
                pos = pos.WithX(((pos.X + Constants.RegionSize)));
            }

            if (attemptedPosition.Y >= Constants.OUTSIDE_REGION)
            {
                newy = thisy + 1;
                pos = pos.WithY(((pos.Y - Constants.RegionSize)));
            }
            else if (attemptedPosition.Y < Constants.OUTSIDE_REGION_NEGATIVE_EDGE)
            {
                newy = thisy - 1;
                pos = pos.WithY(((pos.Y + Constants.RegionSize)));
            }

            if (newx < 0 || newy < 0)
            {
                return false;
            }

            newRegionHandle = Util.RegionHandleFromLocation((uint)newx, (uint)newy);

            // If after adjusting the changed coordinates by RegionSize, if still out of range it's too big.
            if (!Util.IsValidRegionXY(pos))
            {
                m_log.ErrorFormat("Cannot cross group into new region, offset too large: {0} {1} at {2}", grp.Name, grp.UUID.ToString(), pos.ToString());
                this.returnObjects(new SceneObjectGroup[1] { grp }, "object went off world");
                return false;
            }

            //is it actually crossing anywhere?

            // Offset the positions for the new region across the border
            Vector3 oldGroupPosition = grp.RootPart.GroupPosition;
            ulong started = Util.GetLongTickCount();

            bool crossed = CrossPrimGroupIntoNewRegion(newRegionHandle, grp, silent, pos, false);
            m_log.InfoFormat("[SCENE]: Crossing for object took {0}ms: {1}", Util.GetLongTickCount()-started, grp.Name);

            // If we fail to cross the border, then reset the position of the scene object on that border.
            if (!crossed)
            {
                //physics will reset the prim position itself
                if (grp.RootPart.PhysActor == null)
                {
                    Vector3 safepos = NearestLegalPos(oldGroupPosition);
                    grp.OffsetForNewRegion(safepos);// no effect during transit
                }
                grp.ScheduleGroupForFullUpdate(PrimUpdateFlags.ForcedFullUpdate);
                return false;
            }

            return true;
        }

        public bool PrecheckAvatarCrossing(ScenePresence avatar, out String result)
        {
            //assert that this avatar is fully in this region before beginning a send
            if (avatar.Connection.State != Halcyon.Framework.AvatarConnectionState.Established)
            {
                result = "Can not begin transition to a new region while already in transit";
                return false;
            }

            //assert that this avatar is ready to leave the region
            if (!avatar.CanExitRegion)
            {
                result = "Can not move to a new region, until established in the current region";
                return false;
            }

            //assert that the dest region is available and this avatar has an established connection to that region
            if (avatar.RemotePresences.HasConnectionsEstablishing())
            {
                result = "Can not move to a new region, connections are still being established";
                return false;
            }

            result = String.Empty;
            return true;
        }

        public bool PrecheckCrossing(SceneObjectGroup grp, out String result)
        {
            bool rc = true;
            string result_msg = String.Empty;
            grp.ForEachSittingAvatar(delegate (ScenePresence avatar)
                {
                    // result is effectively an AND of all avatar prechecks. A held avatar has no viewer here to check: it crosses inside the vehicle's message or stays (ADR 0048 point 1).
                    if (rc && !avatar.IsHeld)
                        rc = PrecheckAvatarCrossing(avatar, out result_msg);
                });
            result = result_msg;
            return rc;
        }

        /// <summary>Tests only: run in <see cref="CrossPrimGroupIntoNewRegion"/> after the vehicle's sitters were sorted into held and not held and before the held ones are prepared to go on with it.</summary>
        internal Action HeldSittersCollectedHook;

        /// <summary>
        /// Move the given scene object into a new region
        /// </summary>
        /// <param name="newRegionHandle"></param>
        /// <param name="grp">Scene Object Group that we're crossing</param>
        /// <returns>
        /// true if the crossing itself was successful, false on failure
        /// FIMXE: we still return true if the crossing object was not successfully deleted from the originating region
        /// </returns>
        public bool CrossPrimGroupIntoNewRegion(ulong newRegionHandle, SceneObjectGroup grp, bool silent, Vector3 posInOtherRegion,
            bool isAttachment)
        {
            bool success = false;

            // An object that a take, a return or a delete has claimed is on its way into an inventory (or gone): sending it to another region as well would leave it in two places.
            // An attachment is claimed for a moment each time it is worn and crosses with its avatar all the same.
            if (!isAttachment && grp.IsBeingDerezzed)
            {
                m_log.WarnFormat("[CROSSING]: object {0} is being taken or returned and does not cross.", grp.UUID);
                grp.ForcePositionInRegion();
                return false;
            }

            if (newRegionHandle != 0)
            {
                bool wasPersisted = grp.IsPersisted;

                // An attachment crosses with its avatar, in the child agent update: it is not a crossing of its own.
                CrossingTimer timer = isAttachment ? null : new CrossingTimer(StatsReporter?.Measurements, CrossingKind.Object, grp.UUID);

                string result = String.Empty;
                if (!PrecheckCrossing(grp, out result))
                {
                    m_log.WarnFormat("[CROSSING]: {0} {1}", grp.Name, result);
                    grp.ForcePositionInRegion();
                    timer?.Fail(CrossingReason.Precheck, false);
                    return false;
                }

                m_sceneGraph.RemoveGroupFromSceneGraph(grp.LocalId, false, true);
                SceneGraph.RemoveFromUpdateList(grp);

                // The riders whose viewers are here cross by the avatar transit, after the object. A held avatar (ADR 0048) is no part of that: it goes inside the object's own message, or stays.
                List<ScenePresence> heldSitters = new List<ScenePresence>();
                List<UUID> avatarIDs = new List<UUID>();
                grp.ForEachSittingAvatar(delegate (ScenePresence avatar)
                {
                    if (avatar.IsHeld)
                        heldSitters.Add(avatar);
                    else
                        avatarIDs.Add(avatar.UUID);
                });
                HeldSittersCollectedHook?.Invoke();

                // The held riders that can go on (on the vehicle, with time left) are prepared, and travel with it: an entry the region entered takes is the avatar leaving with its vehicle, one it does not take
                // leaves the avatar held where it is (ADR 0048 point 3, point 8). This is decided here, once, for each sitter, before the riders with viewers are counted and sent: a sitter whose viewer took it over
                // after the list above was made (it is no longer held, and is not a child) is a rider with a viewer, and crosses as one, instead of being left seated on a vehicle that has gone.
                HeldRiderCarriage heldRiders = null;
                List<ScenePresence> passingOn = new List<ScenePresence>();
                int heldIndex = 0;
                foreach (ScenePresence sitter in heldSitters)
                {
                    bool carried = false;
                    if (!isAttachment && heldIndex++ < HeldRules.PerRegion && sitter.TryBeginPassOn(grp, out HeldRiderEntry entry))
                    {
                        if (heldRiders == null)
                            heldRiders = new HeldRiderCarriage();
                        heldRiders.Entries.Add(entry);
                        passingOn.Add(sitter);
                        carried = true;
                    }
                    if (!carried && !sitter.IsHeld && !sitter.IsChildAgent)
                        avatarIDs.Add(sitter.UUID);
                }
                grp.AvatarsToExpect = avatarIDs.Count;

                //marks the sitting avatars in transit, and waits for this group to be sent
                //before sending the avatars over to the neighbor region
                Task avSendTask = grp.BeginCrossSittingAvatars(newRegionHandle, avatarIDs);
                // The standing riders that go with it (ADR 0050 point 6) were recorded and suspended with the object, when its crossing began: each has an avatar transit of its own that waits for the object's result
                if (!isAttachment && grp.RidersAlong.Count > 0)
                    avSendTask = Task.WhenAll(avSendTask, BeginCrossStandingRiders(grp, newRegionHandle));

                if (!grp.IsAttachment)
                    m_log.InfoFormat("{0}: Sending create for prim group {1} {2} {3} with {4} users", RegionInfo.RegionName, grp.Name, grp.UUID, grp.LocalId, grp.AvatarsToExpect);

                timer?.EndPhase(CrossingPhase.Prepare);
                try
                {
                    success = m_interregionCommsOut.SendCreateObject(newRegionHandle, grp, avatarIDs, true, posInOtherRegion, isAttachment, heldRiders);
                }
                catch
                {
                    // The held riders stay held where they are, with their attachments' scripts running again; the exception is the caller's.
                    foreach (ScenePresence sitter in passingOn)
                        sitter.AbandonPassOn();
                    DeliverObjectResultToRiders(grp, false);
                    throw;
                }
                timer?.EndPhase(CrossingPhase.ChildUpdate);

                if (success)
                {
                    // The held riders the region entered took leave with the vehicle; the ones it did not take stay held here and stand where the seat was when the vehicle is deleted below.
                    foreach (ScenePresence sitter in passingOn)
                    {
                        if (heldRiders.Taken.Contains(sitter.UUID))
                        {
                            heldRiders.Paths.TryGetValue(sitter.UUID, out string pathAtNext);
                            sitter.CompletePassOn(newRegionHandle, pathAtNext);
                        }
                        else
                        {
                            m_log.InfoFormat("[CROSSING]: the held rider {0} of {1} was not taken by the region entered: it stays held here, standing", sitter.UUID, grp.UUID);
                            sitter.AbandonPassOn();
                        }
                    }
                    // A held rider that did not go on with the vehicle (not taken, unseated, out of time) is no longer on it: it stands where the seat was, while the vehicle is still the one it sat on.
                    foreach (ScenePresence sitter in heldSitters)
                        sitter.StandAfterTheVehicleLeft(grp);

                    //separate kill step in case this object left the view of other avatars
                    var regionInfo = SurroundingRegions.GetKnownNeighborByHandle(newRegionHandle);

                    if (regionInfo != null)
                    {
                        //note that this won't affect riding avatars in transit.  there is a protection
                        this.SendKillObject(grp.LocalId, regionInfo);
                    }

                    //we sent the object over, let the transit avatars know so that they can proceed
                    grp.ForEachSittingAvatar((ScenePresence avatar) =>
                    {
                        if (!avatar.IsHeld)
                            m_transitController?.HandleObjectSendResult(avatar.UUID, true);
                    });
                    DeliverObjectResultToRiders(grp, true);

                    WaitReportCrossingErrors(avSendTask);

                    // Even if CrossSittingAvatars failed for at least one user, we MUST delete the group since we successfully sent the Create above.
                    // We remove the object here
                    try
                    {
                        if (!grp.IsAttachment)
                            m_log.InfoFormat("{0}: Deleting group {1} {2} {3} after crossings complete", RegionInfo.RegionName, grp.Name, grp.UUID.ToString(), grp.LocalId.ToString());
                        DeleteSceneObject(grp, silent, true, true);
                    }
                    catch (Exception e)
                    {
                        m_log.ErrorFormat(
                            "[INTERREGION]: Exception deleting the old object left behind on a border crossing for {0}, {1}",
                            grp, e);
                    }

                    timer?.Complete();
                }
                else
                {
                    m_log.ErrorFormat("[INTERREGION]: Prim crossing from {0} failed for {1} {2} {3}", RegionInfo.RegionName, grp.Name, grp.UUID.ToString(), grp.LocalId.ToString());
                    // Restore the prim in the scene graph that was removed above at the start (but not deleted).

                    // The vehicle stays, and so do its held riders, as they were.
                    foreach (ScenePresence sitter in passingOn)
                        sitter.AbandonPassOn();

                    m_sceneGraph.AddGroupToSceneGraph(grp, !grp.RootPart.IsTemporary, wasPersisted, false, true);
                    grp.ForcePositionInRegion();
                    CheckIsOffworld(grp);
                    CheckDieAtEdge(grp);
                    CheckReturnAtEdge(grp);

                    grp.CrossingFailure();

                    //the object failed to send. let the transit controller know so it can stop trying to send the avatars
                    grp.ForEachSittingAvatar((ScenePresence avatar) =>
                    {
                        if (!avatar.IsHeld)
                            m_transitController?.HandleObjectSendResult(avatar.UUID, false);
                    });
                    DeliverObjectResultToRiders(grp, false);
                    WaitReportCrossingErrors(avSendTask);
                    timer?.Fail(CrossingReason.ObjectFailed, true);
                }
            }
            else
            {
                m_log.ErrorFormat("[INTERREGION]: CrossPrimGroupIntoNewRegion from {0}, region handle was unexpectedly 0 for crossing {1} {2} {3}", RegionInfo.RegionName, grp.Name, grp.UUID.ToString(), grp.LocalId.ToString());
            }

            return success;
        }

        private static void WaitReportCrossingErrors(Task avSendTask)
        {
            try
            {
                avSendTask.Wait();
            }
            catch (AggregateException ae)
            {
                foreach (var e in ae.InnerExceptions)
                {
                    m_log.ErrorFormat("[SCENE]: Error crossing avatar: {0}", e);
                }
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[SCENE]: Error crossing avatars: {0}", e);
            }
        }

        public void CheckDieAtEdge(SceneObjectGroup grp)
        {
            if (grp.RootPart.DIE_AT_EDGE)
            {
                // We remove the object here
                try
                {
                    DeleteSceneObject(grp, false);
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[SCENE]: exception when trying to remove DIE_AT_EDGE prim: {0}", e);
                }
                return;
            }
        }

        /// <summary>
        /// STATUS_RETURN_AT_EDGE: an object that has reached the border of its region (whether or not a region lies beyond it: <see cref="SceneObjectGroup"/> calls this before it would start a crossing, and after a
        /// crossing that failed) is returned to its owner, through the same <see cref="returnObjects(SceneObjectGroup[], string)"/> the off-world return of
        /// <see cref="CheckIsOffworld"/> uses, and to no one else (an object is returned to the owner it has, never to the owner of the script, the region or whoever was riding it). DIE_AT_EDGE comes first (it is
        /// "delete and do not return"). A temporary object has no inventory to go to and is deleted, as off world. An attachment never reaches an edge. Once per object: a body pushed against the edge on every
        /// frame is returned once. The return runs on the pool: the call may come from the physics thread, and returning an object with a rider waits for that thread.
        /// </summary>
        public void CheckReturnAtEdge(SceneObjectGroup grp)
        {
            if (grp == null || grp.IsDeleted || grp.IsAttachment || grp.IsBeingDerezzed)
                return;
            if ((grp.RootPart.Flags & PrimFlags.ReturnAtEdge) == 0)
                return;
            if (!grp.TakeReturnAtEdgeTurn())
                return;

            Util.FireAndForget((object state) =>
            {
                try
                {
                    if (grp.IsDeleted)
                        return;
                    if (grp.RootPart.IsTemporary || IsBadUser(grp.OwnerID))
                        DeleteSceneObject(grp, false);
                    else
                        returnObjects(new SceneObjectGroup[] { grp }, "object went off world");
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[SCENE]: exception when trying to return a RETURN_AT_EDGE object: {0}", e);
                }
            });
        }

        public void CheckIsOffworld(SceneObjectGroup grp)
        {
            if (grp.AbsolutePosition.Z < NEGATIVE_OFFWORLD_Z ||
                grp.AbsolutePosition.Z > POSITIVE_OFFWORLD_Z)
            {
                if (grp.RootPart.IsTemporary || IsBadUser(grp.OwnerID))
                {
                    this.DeleteSceneObject(grp, false);
                }
                else
                {
                    this.returnObjects(new SceneObjectGroup[] { grp }, "objects went off world");
                }
            }
        }

        public bool IncomingCreateObject(ISceneObject sog, List<UUID> avatars, HeldRiderCarriage heldRiders = null)
        {
            SceneObjectGroup newObject;
            try
            {
                newObject = (SceneObjectGroup)sog;
                m_log.Info("[SCENE]: IncomingCreateObject at " + (newObject.IsAttachment ? newObject.RawGroupPosition.ToString() : newObject.AbsolutePosition.ToString()) + " attached=" + newObject.IsAttachment.ToString() + " deleted=" + newObject.IsDeleted.ToString() + " name " + newObject.Name);
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[SCENE]: Problem casting object: {0}", e.Message);
                return false;
            }

            if (newObject.IsAttachment)
            {
                // An attachment arrives with its avatar (ScenePresence.CompleteMovement checks it against the avatar); a create of one from another region is never legitimate.
                m_log.WarnFormat("[SCENE]: Denied adding scene object {0} in {1}: it is an attachment", sog.UUID.ToString(), RegionInfo.RegionName);
                return false;
            }

            string reason = "error";
            // The held riders of the vehicle (ADR 0048 point 3) are authorised with the object, as the riders with viewers are: one this region refuses refuses the vehicle, which bounces as today.
            int heldEntries = heldRiders == null ? 0 : Math.Min(heldRiders.Entries.Count, HeldRules.PerRegion);
            List<UUID> toAuthorize = avatars;
            if (heldEntries > 0)
            {
                toAuthorize = avatars == null ? new List<UUID>() : new List<UUID>(avatars);
                for (int i = 0; i < heldEntries; i++)
                    toAuthorize.Add(heldRiders.Entries[i].AgentId);
            }
            // Check this *before* calling TriggerIncomingAvatarsOnGroup
            if (!this.AuthorizeUserObject(newObject, toAuthorize, out reason))
            {
                newObject.AvatarsToExpect = 0;
                m_log.ErrorFormat("[SCENE]: Denied adding scene object {0} in {1}: {2}", sog.UUID.ToString(), RegionInfo.RegionName, reason);
                return false;
            }

            // The region's own checks of an object that comes in, which AddSceneObjectFromOtherRegion would make: an object they turn away is sent back and costs nothing more (handoff brief 109, review F3).
            if (!this.MayEnterFromOtherRegion(newObject))
                return false;

            // The scripts' programs are got ready while the object is built into the region (handoff brief 109): the engine starts reading and compiling them now, and the load that follows the object being
            // added finds them. Only for an object the region has accepted: one it refuses prepares nothing.
            EventManager.TriggerPrepareScriptPrograms(newObject);

            newObject.RootPart.ResetExpire();   // don't expire during transit or immediately after

            // A held rider is not in the message's list of avatars (a region of the previous minor would wait for it for good): it is counted here, and counted down when it is held, as a rider whose viewer arrived is.
            newObject.AvatarsToExpect += heldEntries;

            if (newObject.AvatarsToExpect > 0)
            {
                //Triggered before the object is actually added to the scene to prepare modules
                EventManager.TriggerIncomingAvatarsOnGroup(newObject, newObject.AvatarsToExpect);
            }

            if (!AddSceneObjectFromOtherRegion(newObject.UUID, newObject, false, entryChecked: true))
            {
                // Shouldn't really happen after the AuthorizeUserObject check above.
                m_log.ErrorFormat("[SCENE]: Problem adding scene object {0} in {1} ", sog.UUID.ToString(), RegionInfo.RegionName);
                return false;
            }

            //check for any avatars coming over on the prim
            if (newObject.AvatarsToExpect > 0)
            {
                newObject.RootPart.ParentGroup.CreateScriptInstances(null, ScriptStartFlags.FromCrossing, DefaultScriptEngine, (int)ScriptStateSource.PrimData, null);
                newObject.ScriptsStoppedByCrossing = null;   // each script's load request holds it now (handoff brief 109)

                //there are avatars coming over, they need an immediate update
                foreach (var userId in avatars)
                {
                    ScenePresence sp = GetScenePresence(userId);
                    if (sp != null)
                        newObject.SendFullUpdateToClientImmediate(sp.ControllingClient, true);
                }
            }
            else
            {
                newObject.RootPart.ParentGroup.CreateScriptInstances(null, ScriptStartFlags.FromCrossing, DefaultScriptEngine, (int)ScriptStateSource.PrimData, null);
                newObject.ScriptsStoppedByCrossing = null;
            }

            // The object is in the scene with its scripts loading: the held riders become held avatars of this region.
            if (heldEntries > 0)
                TakeHeldRiders(newObject, heldRiders);

            return true;
        }

        public bool AddSceneObjectFromOtherRegion(UUID primID, SceneObjectGroup sceneObject, bool fromTeleport)
        {
            return AddSceneObjectFromOtherRegion(primID, sceneObject, fromTeleport, entryChecked: false);
        }

        /// <summary>
        /// The checks a region makes of an object that comes in from another (not an attachment, which arrives with its avatar): it was not too long in coming, its owner is not banned, and the region's
        /// product access lets it in. False, with the reason logged, for an object that is turned away.
        /// </summary>
        private bool MayEnterFromOtherRegion(SceneObjectGroup sceneObject)
        {
            if (!sceneObject.IsAttachment)
            {
                // If we've taken too long to rez the object, don't allow it to rez.
                ulong elapsedTime = (Util.GetLongTickCount() - sceneObject.TimeReceived);
                if (elapsedTime > RegionClient.REZ_OBJECT_TIMEOUT)
                {
                    m_log.InfoFormat("[INTERREGION]: Prim crossing for user {0} took too long: {1} [{2}]", sceneObject.OwnerID, sceneObject.LocalId, sceneObject.UUID);
                    return false;
                }

                // If the user is banned, we won't let any of their objects enter.
                if (IsBadUserLoad(sceneObject) || IsBlacklistedLoad(sceneObject)) // does the error reporting
                    return false;
                if (m_regInfo.EstateSettings.IsBanned(sceneObject.OwnerID))
                {
                    m_log.Info("[INTERREGION]: Denied prim crossing for banned avatar " + sceneObject.OwnerID.ToString());
                    return false;
                }

                // Avoid the profile lookup when we don't need it.
                if (m_regInfo.ProductAccess != ProductAccessUse.Anyone)
                {
                    bool allowed = false;
                    // Region has access restricted to certain user types, i.e. Plus
                    if (IsGodUser(sceneObject.OwnerID))
                        allowed = true;
                    else
                    if (m_regInfo.ProductAccessAllowed(ProductAccessUse.PlusOnly))
                    {
                        // At least this call is limited to restricted regions only,
                        // and we'll cache this for immediate re-use.
                        UserProfileData profile = CommsManager.UserService.GetUserProfile(sceneObject.OwnerID);
                        if (profile != null)
                            if (m_regInfo.UserHasProductAccess(profile))
                                allowed = true;
                    }

                    if (!allowed)
                    {
                        // We failed to gain access to this restricted region via product access
                        m_log.WarnFormat("[SCENE]: Denied prim crossing to {0} because region is restricted", RegionInfo.RegionName);
                        return false;
                    }
                }
            }

            return true;
        }

        internal bool AddSceneObjectFromOtherRegion(UUID primID, SceneObjectGroup sceneObject, bool fromTeleport, bool entryChecked)
        {
            if (!entryChecked && !MayEnterFromOtherRegion(sceneObject))
                return false;

            // Force allocation of new LocalId
            //
            foreach (SceneObjectPart p in sceneObject.GetParts())
            {
                p.LocalId = 0;
            }

            if (sceneObject.RootPart.IsPrim)
            {
                if (sceneObject.IsAttachment)
                {
                    SceneObjectPart RootPrim = sceneObject.RootPart;

                    // Fix up attachment Parent Local ID
                    ScenePresence sp = GetScenePresence(sceneObject.OwnerID);

                    //uint parentLocalID = 0;
                    if (sp != null)
                    {
                        sceneObject.RootPart.AddFlag(PrimFlags.TemporaryOnRez);
                        sceneObject.RootPart.SetParentLocalId(sp.LocalId);

                        //restore saved position and rotation since a create here is a "wear"
                        if (sceneObject.RootPart.SavedAttachmentPos != Vector3.Zero)
                            sceneObject.AbsolutePosition = sceneObject.RootPart.SavedAttachmentPos;

                        if (sceneObject.RootPart.SavedAttachmentRot != Quaternion.Identity)
                            sceneObject.RootPart.RotationOffset = sceneObject.RootPart.SavedAttachmentRot;

                        sceneObject.RootPart.AttachedPos = sceneObject.RootPart.SavedAttachmentPos;

                        AddSceneObjectFromOtherSceneToSceneGraph(sceneObject, false);

                        SceneObjectGroup grp = sceneObject;

                        // We're getting attachments one at a time but its a set so always do append here.
                        bool append = true;
                        AttachObject(sp.ControllingClient, grp.LocalId, (uint)0, append, true, AttachFlags.DontFireOnAttach | AttachFlags.FromCrossing);

                        RootPrim.RemFlag(PrimFlags.TemporaryOnRez);

                        //do not schedule an update here, AttachObject is async and will do so when it has completed
                        //grp.SendGroupFullUpdate();

                        //BUG MITIGATION
                        //When an attachment comes in during a TP, the initial appearance data that gets saved to the DB does not contain the attachment information
                        //when these attachments come over, we queue up an apparance save to fix the broken initial appearance save
                        //and reassociate the attachments
                        //TODO: Remove after thoosa
                        IAvatarFactory ava = this.RequestModuleInterface<IAvatarFactory>();
                        if (ava != null)
                        {
                            ava.UpdateDatabase(sp.UUID, sp.Appearance, null, null);
                        }
                    }
                    else
                    {
                        m_log.ErrorFormat("[ATTACHMENT]: AddSceneObjectFromOtherRegion could not find avatar wearing attachment");
                        RootPrim.RemFlag(PrimFlags.TemporaryOnRez);
                        RootPrim.AddFlag(PrimFlags.TemporaryOnRez);
                        return false;
                    }

                }
                else
                {
                    AddSceneObjectFromOtherSceneToSceneGraph(sceneObject, !sceneObject.RootPart.IsTemporary);

                    if (!Permissions.CanObjectEntry(sceneObject.UUID,
                            true, sceneObject.AbsolutePosition))
                    {
                        // Deny non attachments based on parcel settings
                        m_log.Info("[INTERREGION]: Denied prim crossing because of parcel settings");
                        DeleteSceneObject(sceneObject, false);
                        return false;
                    }
                }

                //trigger events that are appropriate for attachments and when not waiting for seated avatars.
                if (sceneObject.IsAttachment || (sceneObject.AvatarsToExpect == 0))
                {
                    sceneObject.TriggerScriptChangedEvent(Changed.REGION);
                    if (fromTeleport) sceneObject.TriggerScriptChangedEvent(Changed.TELEPORT);
                }
            }
            return true;
        }
        #endregion

        #region Add/Remove Avatar Methods

        public override void AddNewClient(IClientAPI client, bool isBot)
        {
            // A viewer that came to a region that holds its avatar (the redirect of ADR 0048 point 4: it was sent here by a region that passed the avatar on) is the avatar's viewer: its circuit is attached to the held
            // avatar, which its CompleteAgentMovement then takes over. A circuit that is not the held avatar's session is closed: it never makes a second presence of the avatar.
            if (!isBot)
            {
                ScenePresence held = GetScenePresence(client.AgentId);
                if (held != null)
                {
                    switch (held.AttachViewerToHeld(client))
                    {
                        case ScenePresence.HeldAttachment.Attached:
                            SubscribeToClientEvents(client);
                            return;
                        case ScenePresence.HeldAttachment.Refused:
                            m_log.WarnFormat("[CROSSING]: a circuit of {0} that is not the session of the held avatar was refused in {1}", client.AgentId, RegionInfo.RegionName);
                            client.Close();
                            return;
                    }
                }
            }

            SubscribeToClientEvents(client);
            ScenePresence presence;

            if (m_restorePresences.ContainsKey(client.AgentId))
            {
                m_log.DebugFormat("[SCENE]: Restoring agent {0} {1} in {2}", client.Name, client.AgentId, RegionInfo.RegionName);

                presence = m_restorePresences[client.AgentId];
                m_restorePresences.Remove(client.AgentId);

                // This is one of two paths to create avatars that are
                // used.  This tends to get called more in standalone
                // than grid, not really sure why, but as such needs
                // an explicity appearance lookup here.
                AvatarAppearance appearance = null;
                GetAvatarAppearance(client, out appearance);
                presence.Appearance = appearance;

                presence.initializeScenePresence(client, RegionInfo, this);

                m_sceneGraph.AddScenePresence(presence);

                lock (m_restorePresences)
                {
                    Monitor.PulseAll(m_restorePresences);
                }
            }
            else
            {
                m_log.DebugFormat(
                    "[SCENE]: Adding new child agent for {0} in {1}",
                    client.Name, RegionInfo.RegionName);

                if (!isBot)
                    CommsManager.UserService.CacheUser(client.AgentId);

                CreateAndAddScenePresence(client);
            }

            EventManager.TriggerOnNewClient(client);
        }

        protected virtual void SubscribeToClientEvents(IClientAPI client)
        {
            client.OnAddPrim += AddNewPrim;
            client.OnUpdatePrimGroupPosition += m_sceneGraph.UpdatePrimPosition;
            client.OnUpdatePrimSinglePosition += m_sceneGraph.UpdatePrimSinglePosition;
            client.OnUpdatePrimGroupRotation += m_sceneGraph.UpdatePrimRotation;
            client.OnUpdatePrimGroupMouseRotation += m_sceneGraph.UpdatePrimRotation;
            client.OnUpdatePrimSingleRotation += m_sceneGraph.UpdatePrimSingleRotation;
            client.OnUpdatePrimSingleRotationPosition += m_sceneGraph.UpdatePrimSingleRotationPosition;
            client.OnUpdatePrimScale += m_sceneGraph.UpdatePrimScale;
            client.OnUpdatePrimGroupScale += m_sceneGraph.UpdatePrimGroupScale;
            client.OnUpdateExtraParams += m_sceneGraph.UpdateExtraParam;
            client.OnUpdatePrimShape += m_sceneGraph.UpdatePrimShape;
            client.OnUpdatePrimTexture += m_sceneGraph.UpdatePrimTexture;
            client.OnObjectRequest += RequestPrim;
            client.OnTeleportLocationRequest += RequestTeleportLocation;
            client.OnTeleportLandmarkRequest += RequestTeleportLandmark;
            client.OnObjectSelect += SelectPrim;
            client.OnObjectDeselect += DeselectPrim;
            client.OnGrabUpdate += GrabUpdate;
            client.OnSpinStart += m_sceneGraph.SpinStart;
            client.OnSpinUpdate += m_sceneGraph.SpinObject;
            client.OnDeRezObjects += DeRezObjects;
            client.OnRezObject += RezObject;
            client.OnRestoreObject += RestoreObject;
            client.OnRezSingleAttachmentFromInv += RezSingleAttachment;
            client.OnRezMultipleAttachmentsFromInv += RezMultipleAttachments;
            client.OnDetachAttachmentIntoInv += DetachSingleAttachmentToInv;
            client.OnObjectAttach += m_sceneGraph.AttachObject;
            client.OnObjectDetach += m_sceneGraph.DetachObject;
            client.OnObjectDrop += m_sceneGraph.DropObject;
            client.OnNameFromUUIDRequest += CommsManager.HandleUUIDNameRequest;
            client.OnObjectDescription += m_sceneGraph.PrimDescription;
            client.OnObjectName += m_sceneGraph.PrimName;
            client.OnObjectClickAction += m_sceneGraph.PrimClickAction;
            client.OnObjectMaterial += m_sceneGraph.PrimMaterial;
            client.OnLinkObjects += m_sceneGraph.LinkObjects;
            client.OnDelinkObjects += m_sceneGraph.DelinkObjects;
            client.OnObjectDuplicate += m_sceneGraph.DuplicateObject;
            client.OnObjectDuplicateOnRay += doObjectDuplicateOnRay;
            client.OnUpdatePrimFlags += m_sceneGraph.UpdatePrimFlags;
            client.OnRequestObjectPropertiesFamily += m_sceneGraph.RequestObjectPropertiesFamily;
            client.OnObjectPermissions += HandleObjectPermissionsUpdate;
            client.OnCreateNewInventoryItem += CreateNewInventoryItem;
            client.OnCreateNewInventoryFolder += HandleCreateInventoryFolder;
            client.OnMoveInventoryFolder += HandleMoveInventoryFolder;
            client.OnCopyInventoryItem += CopyInventoryItem;
            client.OnMoveInventoryItem += MoveInventoryItem;
            client.OnRezScript += RezScript;
            client.OnRequestTaskInventory += RequestTaskInventory;
            client.OnRemoveTaskItem += RemoveTaskInventory;
            client.OnUpdateTaskInventory += UpdateTaskInventory;
            client.OnMoveTaskItem += ClientMoveTaskInventoryItem;
            client.OnGrabObject += ProcessObjectGrab;
            client.OnDeGrabObject += ProcessObjectDeGrab;
            client.OnMoneyTransferRequest += ProcessMoneyTransferRequest;
            client.OnParcelBuy += ProcessParcelBuy;
            client.OnAvatarPickerRequest += ProcessAvatarPickerRequest;
            client.OnObjectIncludeInSearch += m_sceneGraph.MakeObjectSearchable;
            client.OnTeleportHomeRequest += TeleportClientHome;
            client.OnSetStartLocationRequest += SetHomeRezPoint;
            client.OnUndo += m_sceneGraph.HandleUndo;
            client.OnRedo += m_sceneGraph.HandleRedo;
            client.OnObjectGroupRequest += m_sceneGraph.HandleObjectGroupUpdate;
            client.OnParcelReturnObjectsRequest += LandChannel.ReturnObjectsInParcel;
            client.OnParcelSetOtherCleanTime += LandChannel.SetParcelOtherCleanTime;
            client.OnObjectSaleInfo += ObjectSaleInfo;
            client.OnScriptReset += ProcessScriptReset;
            client.OnGetScriptRunning += GetScriptRunning;
            client.OnSetScriptRunning += SetScriptRunning;
            client.OnRegionHandleRequest += RegionHandleRequest;
            client.OnObjectOwner += ObjectOwner;
            client.OnUserInfoRequest += HandleUserInfoRequest;
            client.OnUpdateUserInfo += HandleUpdateUserInfo;

            IGodsModule godsModule = RequestModuleInterface<IGodsModule>();
            if (godsModule != null)
            {
                client.OnGodKickUser += godsModule.KickUser;
                client.OnRequestGodlikePowers += godsModule.RequestGodlikePowers;
            }

            client.OnViewerEffect += HandleViewerEffect;

            // EventManager.TriggerOnNewClient(client);
        }

        /// <summary>
        /// Called when the user opens the dialog for IM to email among other things
        /// </summary>
        /// <param name="client"></param>
        public void HandleUserInfoRequest(IClientAPI client)
        {
            UserPreferencesData prefs = CommsManager.UserService.RetrieveUserPreferences(client.AgentId);
            if (prefs != null)
            {
                client.SendUserInfoReply(prefs.ReceiveIMsViaEmail, prefs.ListedInDirectory, String.Empty);
            }
        }

        /// <summary>
        /// Called when the user saves preferences
        /// </summary>
        /// <param name="client"></param>
        public void HandleUpdateUserInfo(bool imViaEmail, bool visibleInDirectory, IClientAPI client)
        {
            CommsManager.UserService.SaveUserPreferences(new UserPreferencesData(client.AgentId, imViaEmail, visibleInDirectory));
        }

        private const float NEARBY_EFFECTS = 30.0f; // metres, same as chat distance for now at least
        private bool isNearby(ScenePresence sp, Vector3 otherPos)
        {
            if (sp == null)
                return true;    // assume nearby, show effects

            return Vector3.Distance(sp.AbsolutePosition, otherPos) <= NEARBY_EFFECTS;
        }

        void HandleViewerEffect(IClientAPI remoteClient, List<ViewerEffectEventHandlerArg> args)
        {
            bool forceSend = false;
            ViewerEffectPacket.EffectBlock[] effectBlockArray = new ViewerEffectPacket.EffectBlock[args.Count];
            for (int i = 0; i < args.Count; i++)
            {
                ViewerEffectPacket.EffectBlock effect = new ViewerEffectPacket.EffectBlock();
                effect.AgentID = args[i].AgentID;
                effect.Color = args[i].Color;
                effect.Duration = args[i].Duration;
                effect.ID = args[i].ID;
                effect.Type = args[i].Type;
                effect.TypeData = args[i].TypeData;
                effectBlockArray[i] = effect;

                if (effect.AgentID != remoteClient.AgentId)
                {
                    // Security check. Don't let rogue viewers cause other avatars to flail arms or have other effects.
                    // e.g. https://lists.secondlife.com/pipermail/jira-notify/2009-December/171805.html
                    m_log.WarnFormat("[SCENE]: Refusing unauthorized ViewerEffect {0} attempt by {1} on another avatar {2}.", effect.Type, remoteClient.AgentId, effect.AgentID);
                    return;
                }

                // Anything other than LookAt and Beam are shown at any distance
                forceSend = ((EffectType)effect.Type != EffectType.LookAt) && ((EffectType)effect.Type != EffectType.Beam);
            }

            ScenePresence mySP = GetScenePresence(remoteClient.AgentId);
            mySP?.RefreshPrivacy();
            ForEachScenePresence(sp =>
            {
                if ((!sp.IsChildAgent) && (sp.ControllingClient.AgentId != remoteClient.AgentId))
                {
                    // The effect is the agent's: a viewer that may not see the agent is not told what it looks at or points at (ADR 0049 point 2).
                    if (mySP != null && !ParcelPrivacy.MaySee(sp, mySP))
                        return;
                    if (forceSend || isNearby(mySP, sp.CameraPosition))
                        sp.ControllingClient.SendViewerEffect(effectBlockArray);
                }
            });
        }

        /// <summary>
        /// Teleport an avatar to their home region
        /// </summary>
        /// <param name="agentId"></param>
        /// <param name="client"></param>
        public virtual void TeleportClientHome(UUID agentId, IClientAPI client)
        {
            ScenePresence target = GetScenePresence(agentId);
            if (target == null)
                return;

            if (target.IsBot)
            {
                //Bots get removed from the sim if they are teleported home
                IBotManager manager = RequestModuleInterface<IBotManager>();
                if (manager != null)
                    manager.RemoveBot(agentId, UUID.Zero); // this sends IncomingCloseAgent(agentId);
                return;
            }

            // A held avatar has no viewer to teleport yet: it is sent home when its viewer has taken it over (the review of A8 stage 1).
            if (target.DeferTeleportHome())
                return;

            UserProfileData UserProfile = CommsManager.UserService.GetUserProfile(agentId);
            if (UserProfile != null)
            {
                RegionInfo regionInfo = CommsManager.GridService.RequestNeighbourInfo(UserProfile.HomeRegionID);
                if (regionInfo == null)
                {
                    regionInfo = CommsManager.GridService.RequestNeighbourInfo(UserProfile.HomeRegion);
                    if (regionInfo != null) // home region can be away temporarily, too
                    {
                        UserProfile.HomeRegionID = regionInfo.RegionID;
                        CommsManager.UserService.UpdateUserProfile(UserProfile, UserProfileFields.HomeRegionId);
                    }
                }
                if (regionInfo == null)
                {
                    // can't find the Home region: Tell viewer and abort
                    client.SendTeleportFailed("Your home-region could not be found.");
                    return;
                }
                RequestTeleportLocation(
                    client, regionInfo.RegionHandle, UserProfile.HomeLocation, UserProfile.HomeLookAt,
                    TeleportFlags.SetLastToTarget | TeleportFlags.ViaHome | TeleportFlags.DisableCancel);
            }
        }

        public void doObjectDuplicateOnRay(uint localID, uint dupeFlags, UUID AgentID, UUID GroupID,
                                           UUID RayTargetObj, Vector3 RayEnd, Vector3 RayStart,
                                           bool BypassRaycast, bool RayEndIsIntersection, bool CopyCenters, bool CopyRotates)
        {
            Vector3 pos;
            const bool frontFacesOnly = true;
            //m_log.Info("HITTARGET: " + RayTargetObj.ToString() + ", COPYTARGET: " + localID.ToString());
            SceneObjectPart target = GetSceneObjectPart(localID);
            SceneObjectPart target2 = GetSceneObjectPart(RayTargetObj);

            if (target != null && target2 != null)
            {
                Vector3 direction = Vector3.Normalize(RayEnd - RayStart);
                Vector3 AXOrigin = new Vector3(RayStart.X, RayStart.Y, RayStart.Z);
                Vector3 AXdirection = new Vector3(direction.X, direction.Y, direction.Z);

                if (target2.ParentGroup != null)
                {
                    pos = target2.AbsolutePosition;
                    //m_log.Info("[OBJECT_REZ]: TargetPos: " + pos.ToString() + ", RayStart: " + RayStart.ToString() + ", RayEnd: " + RayEnd.ToString() + ", Volume: " + Util.GetDistanceTo(RayStart,RayEnd).ToString() + ", mag1: " + Util.GetMagnitude(RayStart).ToString() + ", mag2: " + Util.GetMagnitude(RayEnd).ToString());

                    // TODO: Raytrace better here

                    //EntityIntersection ei = m_sceneGraph.GetClosestIntersectingPrim(new Ray(AXOrigin, AXdirection));
                    Ray NewRay = new Ray(AXOrigin, AXdirection);

                    // Ray Trace against target here
                    EntityIntersection ei = target2.TestIntersectionOBB(NewRay, Quaternion.Identity, frontFacesOnly, CopyCenters);

                    // Un-comment out the following line to Get Raytrace results printed to the console.
                    //m_log.Info("[RAYTRACERESULTS]: Hit:" + ei.HitTF.ToString() + " Point: " + ei.ipoint.ToString() + " Normal: " + ei.normal.ToString());
                    float ScaleOffset = 0.5f;

                    // If we hit something
                    if (ei.HitTF)
                    {
                        Vector3 scale = target.Scale;
                        Vector3 scaleComponent = new Vector3(ei.AAfaceNormal.X, ei.AAfaceNormal.Y, ei.AAfaceNormal.Z);
                        if (scaleComponent.X != 0) ScaleOffset = scale.X;
                        if (scaleComponent.Y != 0) ScaleOffset = scale.Y;
                        if (scaleComponent.Z != 0) ScaleOffset = scale.Z;
                        ScaleOffset = Math.Abs(ScaleOffset);
                        Vector3 intersectionpoint = new Vector3(ei.ipoint.X, ei.ipoint.Y, ei.ipoint.Z);
                        Vector3 normal = new Vector3(ei.normal.X, ei.normal.Y, ei.normal.Z);
                        Vector3 offset = normal * (ScaleOffset / 2f);
                        pos = intersectionpoint + offset;

                        // stick in offset format from the original prim
                        pos = pos - target.ParentGroup.AbsolutePosition;

                        if (CopyRotates)
                        {
                            Quaternion worldRot = target2.GetWorldRotation();

                            // SceneObjectGroup obj = m_sceneGraph.DuplicateObject(localID, pos, target.GetEffectiveObjectFlags(), AgentID, GroupID, worldRot);
                            m_sceneGraph.DuplicateObject(localID, pos, (uint)target.GetEffectiveObjectFlags(), AgentID, GroupID, worldRot);
                            //obj.Rotation = worldRot;
                            //obj.UpdateGroupRotation(worldRot);
                        }
                        else
                        {
                            m_sceneGraph.DuplicateObject(localID, pos, (uint)target.GetEffectiveObjectFlags(), AgentID, GroupID);
                        }
                    }

                    return;
                }

                return;
            }
        }

        public bool IsMasterAvatar(UUID userId)
        {
            if (userId == UUID.Zero) return false;

            return RegionInfo.MasterAvatarAssignedUUID == userId;
        }

        public bool IsGodUser(UUID user)
        {
            return Permissions.IsGod(user);
        }

        public bool IsEstateOwner(UUID userId)
        {
            if (userId == UUID.Zero) return false;

            if (IsMasterAvatar(userId)) return true;

            return RegionInfo.EstateSettings.IsEstateOwner(userId);
        }

        public bool IsEstateOwnerPartner(UUID userId)
        {
            UUID EstateOwner = RegionInfo.EstateSettings.EstateOwner;
            if (EstateOwner == UUID.Zero)
                EstateOwner = RegionInfo.MasterAvatarAssignedUUID;
            UserProfileData profile = CommsManager.UserService.GetUserProfile(EstateOwner);
            if (profile == null)
                return false;   // error
            return userId == profile.Partner;
        }

        public bool IsEstateManager(UUID user)
        {
            if (IsEstateOwner(user)) return true;

            return RegionInfo.EstateSettings.IsEstateManager(user);
        }

        /// <summary>
        /// Returns true if userId is the land parcel owner at location and the parcel reference in returnParcel.
        /// </summary>
        /// <param name="userId">The UUID of the user to check.</param>
        /// <param name="location">The x,y,z position within the current region of the land parcel</param>
        /// <param name="returnParcel">The matching parcel is returned.</param>
        /// <returns>Returns true if userId is the land parcel owner at location.</returns>
        public bool IsParcelOwner(UUID userId, ILandObject parcel)
        {
            if ((userId == UUID.Zero) || (parcel == null))
                return false;

            return (parcel.landData.OwnerID == userId);
        }
        // Alternative form of above where the parcel is not known.
        public bool IsParcelOwner(UUID userId, Vector3 location)
        {
            return IsParcelOwner(userId, LandChannel.GetLandObject(location.X, location.Y));
        }
        public bool IsLandOwner(UUID userId, ILandObject parcel)
        {
            // This now includes IsEstateOwner and IsMasterAvatar.
            if (IsEstateManager(userId)) return true;

            // If the caller needs the parcel reference, call IsParcelOwner directly.
            return IsParcelOwner(userId, parcel);
        }
        public bool IsLandOwner(UUID userId, Vector3 location)
        {
            return IsLandOwner(userId, LandChannel.GetLandObject(location.X, location.Y));
        }

        public virtual void SetHomeRezPoint(IClientAPI remoteClient, ulong regionHandle, Vector3 position, Vector3 lookAt, uint flags)
        {
            UserProfileData UserProfile = CommsManager.UserService.GetUserProfile(remoteClient.AgentId);
            ILandObject parcel = LandChannel.GetLandObject(position.X, position.Y);

            if ((UserProfile != null) && (parcel != null) && m_permissions.CanEditParcel(remoteClient.AgentId, parcel, GroupPowers.AllowSetHome))
            {
                if (RegionInfo.AllowSetHome == ProductRulesWho.OnlyEO)
                {
                    if (!IsEstateOwner(remoteClient.AgentId))
                    {
                        if (!IsEstateOwnerPartner(remoteClient.AgentId))
                        {
                            m_dialogModule.SendAlertToUser(remoteClient, "Only the Estate Owner or partner can set home on this kind of region.");
                            return;
                        }
                    }
                }
                // I know I'm ignoring the regionHandle provided by the teleport location request.
                // reusing the TeleportLocationRequest delegate, so regionHandle isn't valid
                UserProfile.HomeRegionID = RegionInfo.RegionID;
                // TODO: The next line can be removed, as soon as only homeRegionID based UserServers are around.
                // TODO: The HomeRegion property can be removed then, too
                UserProfile.HomeRegion = RegionInfo.RegionHandle;
                UserProfile.HomeLocation = position;
                UserProfile.HomeLookAt = lookAt;
                CommsManager.UserService.UpdateUserProfile(UserProfile, UserProfileFields.Home);

                m_dialogModule.SendAlertToUser(remoteClient, "Home position set.", "HomePositionSet", new OSD());

            }
            else
            {
                m_dialogModule.SendAlertToUser(remoteClient, "You can only set your 'Home Location' on your land or group land that allows it.");
            }
        }

        /// <summary>
        /// Create a child agent scene presence and add it to this scene.
        /// </summary>
        /// <param name="client"></param>
        /// <returns></returns>
        protected virtual ScenePresence CreateAndAddScenePresence(IClientAPI client)
        {
            AvatarAppearance appearance = null;
            GetAvatarAppearance(client, out appearance);

            ScenePresence avatar = m_sceneGraph.CreateAndAddChildScenePresence(client, appearance);
            //avatar.KnownRegions = GetChildrenSeeds(avatar.UUID);

            m_eventManager.TriggerOnNewPresence(avatar);

            return avatar;
        }

        /// <summary>
        /// Get the avatar apperance for the given client.
        /// </summary>
        /// <param name="client"></param>
        /// <param name="appearance"></param>
        public void GetAvatarAppearance(IClientAPI client, out AvatarAppearance appearance)
        {
            Connection.AvatarConnection conn = m_connectionManager.GetConnection(client.AgentId);
            if (conn == null)
            {
                m_log.DebugFormat("[APPEARANCE] Client did not supply a circuit. Non-Linden? Creating default appearance.");
                appearance = new AvatarAppearance(client.AgentId);
                return;
            }

            appearance = conn.CircuitData.Appearance;
            if (appearance == null)
            {
                m_log.DebugFormat("[APPEARANCE]: Appearance not found in {0}, returning default", RegionInfo.RegionName);
                appearance = new AvatarAppearance(client.AgentId);
            }
        }

        /// <summary>
        /// Remove the given client from the scene.
        /// </summary>
        /// <param name="agentID"></param>
        public override void RemoveClient(UUID agentID)
        {
            bool isChildAgent = false;
            ScenePresence avatar = GetScenePresence(agentID);
            if (avatar != null)
            {
                switch (avatar.ClaimRemoval())
                {
                    case ScenePresence.RemovalClaim.KeepHeld:
                        // The viewer's parked circuit closed (LLClientView.CloseWorker, an ack time-out): the held avatar does not belong to it. It stays until its time, a log-off from the grid or a kick, which end its
                        // session and come back here (ADR 0048 point 6).
                        return;
                    case ScenePresence.RemovalClaim.AlreadyRemoving:
                        // Another removal of this presence has begun (the parked circuit's own close while the session's end removes it): one end, one count.
                        return;
                }
            }
            if (avatar != null)
            {
                isChildAgent = avatar.IsChildAgent;
                avatar.StandUp(false, true);
            }

            try
            {
                m_log.DebugFormat(
                    "[SCENE]: Removing {0} agent {1} from region {2}",
                    (isChildAgent ? "child" : "root"), agentID, RegionInfo.RegionName);

                if (avatar != null)
                    m_sceneGraph.removeUserCount(!isChildAgent);   // a second removal of the same agent (the parked circuit of a held avatar closing after its session ended) finds no presence and counts nothing again

                if ((avatar != null) && (!avatar.IsBot))
                {
                    if (RemovalLogsOff(avatar))
                    {
                        m_sceneGridService.LogOffUser(agentID, RegionInfo.RegionID, RegionInfo.RegionHandle, avatar.LogoutPosition, avatar.Lookat, SessionToLogOff(avatar));
                    }
                    CommsManager.UserService.UnmakeLocalUser(agentID);
                }

                m_eventManager.TriggerClientClosed(agentID, this);
            }
            catch (NullReferenceException)
            {
                // We don't know which count to remove it from
                // Avatar is already disposed :/
            }

            m_eventManager.TriggerOnRemovePresence(agentID);
            BakeUploads.Forget(agentID);

            if (avatar != null && !avatar.IsChildAgent)
            {
               Broadcast(delegate(IClientAPI client)
                {
                    try
                    {
                        if (client.AgentId != agentID)
                            client.SendKillObject(avatar.RegionHandle, avatar.LocalId);
                    }
                    catch (NullReferenceException)
                    {
                        //We can safely ignore null reference exceptions.  It means the avatar are dead and cleaned up anyway.
                    }
                });
            }

            IAgentAssetTransactions agentTransactions = this.RequestModuleInterface<IAgentAssetTransactions>();
            if (agentTransactions != null)
            {
                agentTransactions.RemoveAgentAssetTransactions(agentID);
            }

            m_sceneGraph.RemoveScenePresence(agentID);

            if (avatar != null)
            {
                try
                {
                    avatar.Close();
                }
                catch (NullReferenceException)
                {
                    //We can safely ignore null reference exceptions.  It means the avatar are dead and cleaned up anyway.
                }
                catch (Exception e)
                {
                    m_log.Error("[SCENE] Scene.cs:RemoveClient exception: " + e.ToString());
                }
            }

            // Remove client agent from profile, so new logins will work
            if (!isChildAgent)
            {
                m_sceneGridService.ClearUserAgent(agentID);
            }
        }

        #endregion

        #region Entities

        /// <summary>
        /// Called to send a kill for an object that has possibly left an agent's DD
        /// </summary>
        /// <param name="localID"></param>
        /// <param name="destinationRegion"></param>
        public void SendKillObject(uint localID, SimpleRegionInfo destinationRegion)
        {
            SceneObjectPart part = GetSceneObjectPart(localID);
            if (part != null) // It is a prim
            {
                if (part.ParentGroup != null && !part.ParentGroup.IsDeleted) // Valid
                {
                    if (part.ParentGroup.RootPart != part) // Child part
                        return;
                }
            }

            Broadcast(
                delegate(ScenePresence client)
                {
                    //never send a self kill
                    if (client.LocalId == localID) return;
                    //dont send kills to avatars in transit. it may be their prim
                    if (client.IsInTransit) return;

                    uint regionX;
                    uint regionY;

                    //we need to determine the coordinates of the region this presense is on
                    if (!client.IsChildAgent)
                    {
                        //this region
                        regionX = m_regInfo.RegionLocX;
                        regionY = m_regInfo.RegionLocY;
                    }
                    else
                    {
                        //some other region
                        Util.DetermineRegionCoordinatesFromOffset(m_regInfo.RegionLocX, m_regInfo.RegionLocY, client.AbsolutePosition,
                            out regionX, out regionY);
                    }

                    uint xmin, xmax, ymin, ymax;

                    Util.GetDrawDistanceBasedRegionRectangle((uint)client.DrawDistance, 0, regionX, regionY,
                        out xmin, out xmax, out ymin, out ymax);

                    if (!Util.IsWithinDDRectangle(destinationRegion.RegionLocX, destinationRegion.RegionLocY, xmin, xmax, ymin, ymax))
                    {
                        //the object or avatar passed into a region where it can no longer
                        //be seen by the SP. Kill it
                        m_log.DebugFormat("[SCENE]: Sending kill for {0} to {1}", localID, client.Name);
                        client.ControllingClient.SendKillObject(m_regionHandle, localID);
                    }

                });
        }

        #endregion

        #region RegionComms

        /// <summary>
        /// Register the methods that should be invoked when this scene receives various incoming events
        /// </summary>
        public void RegisterCommsEvents()
        {
            m_sceneGridService.OnExpectUser += HandleNewUserConnection;
            //m_sceneGridService.OnChildAgentUpdate += IncomingChildAgentDataUpdate;
            //m_sceneGridService.OnRemoveKnownRegionFromAvatar += HandleRemoveKnownRegionsFromAvatar;
            m_sceneGridService.OnLogOffUser += HandleLogOffUserFromGrid;
            m_sceneGridService.KiPrimitive += SendKillObject;
            m_sceneGridService.OnGetLandData += GetLandData;
            m_sceneGridService.OnGetLandDataByID += GetLandDataByID;

            if (m_interregionCommsIn != null)
            {
                m_log.Debug("[SCENE]: Registering with InterregionCommsIn");
                m_interregionCommsIn.OnChildAgentUpdate += IncomingChildAgentDataUpdate;
            }
            else
                m_log.Debug("[SCENE]: Unable to register with InterregionCommsIn");

        }

        /// <summary>
        /// Deregister this scene from receiving incoming region events
        /// </summary>
        public void UnRegisterRegionWithComms()
        {
            m_sceneGridService.KiPrimitive -= SendKillObject;
            m_sceneGridService.OnLogOffUser -= HandleLogOffUserFromGrid;
            //m_sceneGridService.OnRemoveKnownRegionFromAvatar -= HandleRemoveKnownRegionsFromAvatar;
            //m_sceneGridService.OnChildAgentUpdate -= IncomingChildAgentDataUpdate;
            m_sceneGridService.OnExpectUser -= HandleNewUserConnection;
            m_sceneGridService.OnGetLandData -= GetLandData;
            m_sceneGridService.OnGetLandDataByID -= GetLandDataByID;

            if (m_interregionCommsIn != null)
                m_interregionCommsIn.OnChildAgentUpdate -= IncomingChildAgentDataUpdate;

            m_sceneGridService.Close();
        }

        /// <summary>
        /// A handler for the SceneCommunicationService event, to match that events return type of void.
        /// Use NewUserConnection() directly if possible so the return type can refuse connections.
        /// It handles the scene grid service's OnExpectUser event (a grid region's expect_user call).
        /// </summary>
        /// <param name="agent"></param>
        public void HandleNewUserConnection(AgentCircuitData agent)
        {
            string reason;
            NewUserConnection(agent, out reason);
        }

        /// <summary>
        /// Do the work necessary to initiate a new user connection for a particular scene.
        /// At the moment, this consists of setting up the caps infrastructure
        /// The return bool should allow for connections to be refused, but as not all calling paths
        /// take proper notice of it let, we allowed banned users in still.
        ///
        /// This is called when a user is coming from another region
        /// </summary>
        /// <param name="regionHandle"></param>
        /// <param name="agent"></param>
        /// <param name="reason"></param>
        public bool NewUserConnection(AgentCircuitData agent, out string reason)
        {
            return NewSceneUser(agent, false, out reason);
        }

        // This variant is called only on login to this region.
        public bool NewUserLogin(AgentCircuitData agent, out string reason)
        {
            return NewSceneUser(agent, true, out reason);
        }

        private bool NewSceneUser(AgentCircuitData agent, bool isInitialLogin, out string reason)
        {
            int newUserConnectionStart = Environment.TickCount;
            try
            {
                // Don't disable this log message - it's too helpful
                m_log.InfoFormat(
                    "[SCENE]: Incoming {0} agent {1} {2} {3}: {4}",
                    (agent.child ? "child" : "root"), agent.FirstName, agent.LastName,
                    agent.AgentID, agent.ClientVersion);

                reason = String.Empty;

                if (isInitialLogin)
                {
                    if (!AuthorizeUserInRegion(agent.AgentID, agent.FirstName, agent.LastName, agent.ClientVersion, out reason))
                    {
                        m_log.WarnFormat("[SCENE]: Region {0} not authorizing incoming {1} agent {2} {3} {4}: {5}",
                                            RegionInfo.RegionName, (agent.child ? "child" : "root"),
                                            agent.FirstName, agent.LastName, agent.AgentID, reason);
                        return false;
                    }
                }

                m_log.InfoFormat(
                    "[SCENE]: Region {0} authorized incoming {1} agent {2} {3} {4}",
                    RegionInfo.RegionName, (agent.child ? "child" : "root"), agent.FirstName, agent.LastName,
                    agent.AgentID);

                if (!agent.child) //i believe this is the case for initial login
                {
                    // Honor parcel landing type and position.
                    ILandObject land = LandChannel.GetLandObject(agent.startpos.X, agent.startpos.Y);
                    if (land != null)
                    {
                        ParcelPropertiesStatus denyReason;
                        float minZ;
                        if (TestBelowHeightLimit(agent.AgentID, agent.startpos, land, out minZ, out denyReason))
                        {
                            switch (denyReason)
                            {
                                case ParcelPropertiesStatus.CollisionBanned:
                                    reason = "Agent is banned from parcel.";
                                    break;
                                case ParcelPropertiesStatus.CollisionNotInGroup:
                                    reason = "Agent is not a member of parcel access group.";
                                    break;
                                case ParcelPropertiesStatus.CollisionNotOnAccessList:
                                    reason = "Agent is not permitted entry due to parcel access restrictions.";
                                    break;
                            }
                            //                      agent.startpos.Z = LandChannel.GetBanHeight() + 50.0f;
                            // Fail the new startpos (connection to this parcel/region)
                            m_log.WarnFormat("[SCENE]: Region {0} refusing incoming {1} agent {2} {3} {4}: {5}",
                                                RegionInfo.RegionName, (agent.child ? "child" : "root"),
                                                agent.FirstName, agent.LastName, agent.AgentID, reason);
                            return false;
                        }
                    }
                }


                //set up a new connection for this user
                Connection.EstablishedBy by = Connection.EstablishedBy.ChildAgent;
                if (isInitialLogin)
                {
                    by = Connection.EstablishedBy.Login;
                }

                try
                {
                    try
                    {
                        m_connectionManager.NewConnection(agent, by);
                    }
                    catch (Connection.ConnectionAlreadyEstablishedException e)
                    {
                        m_log.WarnFormat("[SCENE]: Agent {0} is already connected, forcing disconnect", agent.FullName);
                        e.ExistingConnection.Terminate(true);

                        //this should now succeed
                        m_connectionManager.NewConnection(agent, by);
                    }
                }
                catch (CapsRefusedException refused)
                {
                    // A capabilities module found the agent cannot be given a session (Aperture, which serves every asset, did not answer). The reason is a fixed text; the cause is in the log.
                    reason = refused.Message;
                    m_log.WarnFormat("[SCENE]: Region {0} refusing incoming {1} agent {2} {3} {4}: {5}",
                                        RegionInfo.RegionName, (agent.child ? "child" : "root"),
                                        agent.FirstName, agent.LastName, agent.AgentID, reason);
                    return false;
                }

                // rewrite session_id
                CachedUserInfo userinfo = CommsManager.UserService.GetUserDetails(agent.AgentID);
                if (userinfo != null)
                {
                    userinfo.SessionID = agent.SessionID;
                    // If this is a login operation, store that in the user info for the initial attachment rez.
                    if (isInitialLogin && !agent.child)
                    {
                        m_log.Debug("[SCENE]: SetNeedsInitialAttachmentRez TRUE");
                        ScenePresence.SetNeedsInitialAttachmentRez(agent.AgentID);
                    }
                    else
                    {
                        m_log.Debug("[SCENE]: SetNeedsInitialAttachmentRez FALSE");
                        ScenePresence.SetNoLongerNeedsInitialAttachmentRez(agent.AgentID);
                    }
                }
                else
                {
                    m_log.WarnFormat("[SCENE]: Region {0} could not find profile for incoming {1} agent {2} {3} {4}",
                                        RegionInfo.RegionName, (agent.child ? "child" : "root"),
                                        agent.FirstName, agent.LastName, agent.AgentID);
                }

                return true;
            }
            finally
            {
                m_log.DebugFormat("[REST COMM] NewUserConnection: {0} ms", Environment.TickCount - newUserConnectionStart);
            }
        }

        private HeldSessionReports m_heldReports;

        /// <summary>
        /// What this region tells the user server about the avatars it holds (ADR 0048 points 5 and 6): <c>agent_held</c> and <c>agent_session_ended</c>. The default asks the user server through the
        /// communications manager; a test sets its own.
        /// </summary>
        public HeldSessionReports HeldReports
        {
            get
            {
                return m_heldReports ??= new HeldSessionReports(
                    (agent, session, handle, left) => CommsManager.UserService.ReportHeld(agent, session, handle, left),
                    (agent, session, handle, message) => CommsManager.UserService.ReportHeldSessionEnded(agent, session, handle, message));
            }
            set { m_heldReports = value; }
        }

        private ArrivalSessionCheck m_arrivalSessions;

        /// <summary>
        /// The check of an arriving avatar's session against the user server (handoff brief 64 stage b, item 1). The default asks the user server through the communications manager; a test sets its own.
        /// </summary>
        public ArrivalSessionCheck ArrivalSessions
        {
            get { return m_arrivalSessions ??= new ArrivalSessionCheck((agentId, sessionId) => CommsManager.UserService.VerifySession(agentId, sessionId)); }
            set { m_arrivalSessions = value; }
        }

        /// <summary>
        /// Whether the avatar of this circuit holds the session the user server minted for it: asked of the user server (a confirmed answer is kept for a few seconds), and false, with a fixed text
        /// for the viewer, when it does not confirm or cannot be asked. Called for every arrival over the wire: the user server's <c>expect_user</c> and a REST <c>POST /agent/</c> (a teleport, a child agent).
        /// An arrival from another region of this process is not asked about again.
        /// </summary>
        public virtual bool AuthenticateUser(AgentCircuitData agent, out string reason)
        {
            if (!ArrivalSessions.Verify(agent.AgentID, agent.SessionID, out reason))
                return false;

            // A held avatar of this agent that is not of the session that arrives is the old session's, if the user server says so (ADR 0048 point 6): a new login's viewer must not find it in the way.
            ScenePresence holder = GetScenePresence(agent.AgentID);
            if (holder != null && holder.IsHeld)
                holder.NoteArrivalOfSession(agent.SessionID);
            return true;
        }

        // Returns false and minZ==non-zero if avatar is not allowed at this height, otherwise min height.
        public bool TestBelowHeightLimit(UUID agentID, Vector3 pos, ILandObject parcel, out float minZ, out ParcelPropertiesStatus reason)
        {
            float groundZ = (float)this.Heightmap.CalculateHeightAt(pos.X, pos.Y);

            minZ = groundZ;
            reason = ParcelPropertiesStatus.ParcelSelected;   // we can treat this as the no error case.

            // Optimization: Quick precheck with more restrictive ban height before checking reason.
            if (pos.Z > LandChannel.GetBanHeight(true))
                return false;   // not restricted

            // Okay now we need to know if they are restricted from entering, and why.
            if (!parcel.DenyParcelAccess(agentID, out reason))
                return false;   // not restricted

            // Finally, check if below their specific minimum Z position.
            minZ = groundZ + LandChannel.GetBanHeight(reason == ParcelPropertiesStatus.CollisionBanned);
            return (pos.Z < minZ);   // below restricted level?
        }

        private class UserMembershipInfo
        {
            private static readonly TimeSpan EXPIRY = new TimeSpan(0, 0, 30);

            private List<UUID> mGroupList = null;
            private DateTime mTimeStamp = DateTime.MinValue;

            public UserMembershipInfo()
            {
            }
            public UserMembershipInfo(List<UUID> groups)
            {
                Memberships = groups;
            }

            public List<UUID> Memberships
            {
                get
                {
                    lock (this)
                    {
                        return new List<UUID>(mGroupList);
                    }
                }
                set
                {
                    lock (this)
                    {
                        mGroupList = new List<UUID>(value);
                        mTimeStamp = DateTime.Now;
                    }
                }
            }

            public bool IsExpired
            {
                get
                {
                    lock (this)
                    {
                        return (DateTime.Now > mTimeStamp + EXPIRY);
                    }
                }
            }
        }

        // This is a cache for IsGroupMember, to ensure FastConfirmGroupMember is fast even if there's no client.
        private Dictionary<UUID, UserMembershipInfo> _UserGroups = new Dictionary<UUID, UserMembershipInfo>();

        private void UserGroupsSet(UUID agentId, List<UUID> memberships)
        {
            lock (_UserGroups)
            {
                _UserGroups[agentId] = new UserMembershipInfo(memberships);
            }
        }

        // Dictionary<UUID, List<UUID>> _UserGroups = new Dictionary<UUID, List<UUID>>();
        public List<UUID> UserGroupsGet(UUID agentId)
        {
            List<UUID> groups = null;
            bool asyncUpdate = false;
            lock (_UserGroups)
            {
                if (!_UserGroups.ContainsKey(agentId))
                {
                    // do it the slow hard way
                    IGroupsModule gm = RequestModuleInterface<IGroupsModule>();
                    if (gm != null)
                        groups = gm.GetAgentGroupList(agentId);
                    if (groups != null)
                        UserGroupsSet(agentId, groups); 
                } else
                {
                    UserMembershipInfo membership = _UserGroups[agentId];
                    groups = membership.Memberships;
                    asyncUpdate = membership.IsExpired;
                }
            }

            // Check for async update, but use the current data this time.
            if (asyncUpdate)
            {
                Util.FireAndForget((o) =>
                {
                    IGroupsModule gm = RequestModuleInterface<IGroupsModule>();
                    if (gm != null)
                    {
                        groups = gm.GetAgentGroupList(agentId);
                        if (groups != null) // not error
                            UserGroupsSet(agentId, groups);
                    }
                });
            }
            return groups;
        }

        // Just a quick check to see if it's already cached/known.

        // Must pass either an LLCV client, or an agent UUID.
        public bool FastConfirmGroupMember(IClientAPI client, UUID agentId, UUID groupId)
        {
            if (client != null)
            {
                // use the optimized group membership test
                return client.IsGroupMember(groupId);
            }

            List<UUID> groups = UserGroupsGet(agentId);
            return (groups == null) ? false : groups.Contains(groupId);
        }

        /// <summary>
        /// Whether a viewer's request to change the group of an object or of an item in a prim from <paramref name="storedGroup"/> to
        /// <paramref name="requestedGroup"/> is to be believed: clearing it, sending the stored group back and any group the agent
        /// is in (<see cref="FastConfirmGroupMember(IClientAPI, UUID, UUID)"/>) are; the same rule as for an item in the agent's
        /// inventory (<see cref="Halcyon.Data.InventoryItemRules.GroupChangeAllowed"/>).
        /// </summary>
        public bool MayChangeGroup(IClientAPI client, UUID storedGroup, UUID requestedGroup)
        {
            return Halcyon.Data.InventoryItemRules.GroupChangeAllowed(storedGroup, requestedGroup,
                groupId => FastConfirmGroupMember(client, client.AgentId, groupId));
        }

        public bool FastConfirmGroupMember(UUID agentId, UUID groupId)
        {
            ScenePresence sp = GetScenePresence(agentId);
            IClientAPI client = (sp == null) ? null : sp.ControllingClient;

            return FastConfirmGroupMember(client, agentId, groupId);
        }

        public bool FastConfirmGroupMember(ScenePresence sp, UUID groupId)
        {
            if (sp == null) // must not be null
                return false;

            return FastConfirmGroupMember(sp.ControllingClient, sp.UUID, groupId);
        }

        public virtual bool AuthorizeUserObject(SceneObjectGroup sog, List<UUID> avatars, out string reason)
        {
            reason = String.Empty;

            // Whatever the access-control setting: an object that comes in from another region has an owner the grid knows, or is deeded to a group (handoff brief 64 stage b, item 5).
            // The region and parcel rules below are the operator's choice (StrictAccessControl); this is not.
            if (!OwnerOfIncomingObjectIsKnown(sog, out reason, out bool lookupFailed))
            {
                m_log.WarnFormat("[SCENE]: Object denied entry at {0}: {1}", RegionInfo.RegionName, reason);
                reason = lookupFailed ? "The object's owner could not be checked just now." : "The object's owner is not known to the grid.";
                return false;
            }

            if (!m_strictAccessControl) return true;

            if (!AuthorizeUserInRegion(sog.OwnerID, String.Empty, String.Empty, null, out reason))
            {
                m_log.WarnFormat("[SCENE]: Object denied entry at {0} because user {1} does not have region access.", RegionInfo.RegionName, sog.OwnerID);
                reason = String.Format("Object owner does not have access to {0}.", RegionInfo.RegionName);
                return false;
            }

            Vector3 pos = sog.AbsolutePosition;
            ILandObject land = LandChannel.GetLandObject(pos.X, pos.Y);
            if (!AuthorizeUserInParcel(sog.OwnerID, String.Empty, String.Empty, land, pos, out reason))
            {
                m_log.WarnFormat("[SCENE]: Object denied entry at {0} because user {1} does not have parcel access.", RegionInfo.RegionName, sog.OwnerID);
                reason = String.Format("Object owner {0} does not have access to that parcel.", sog.OwnerID);
                return false;
            }

            if (avatars != null)
            {
                foreach (UUID agentID in avatars)
                {
                    // optimization for case where the owner is one of the sitters
                    if (agentID == sog.OwnerID)
                        continue;   // we already checked above

                    if (!AuthorizeUserInRegion(agentID, String.Empty, String.Empty, null, out reason))
                    {
                        m_log.WarnFormat("[SCENE]: Object denied entry at {0} because user {1} does not have region access.", RegionInfo.RegionName, agentID);
                        reason = String.Format("User {0} does not have access to {1}.", agentID, RegionInfo.RegionName);
                        return false;
                    }

                    if (!AuthorizeUserInParcel(agentID, String.Empty, String.Empty, land, pos, out reason))
                    {
                        m_log.WarnFormat("[SCENE]: Object denied entry at {0} because user {1} {2}", RegionInfo.RegionName, agentID, reason);
                        reason = String.Format("Object entry denied: user {0} {1}", agentID, reason);
                        return false;
                    }
                }
            }

            // If we make it here, the object and all sitters are authorized
            return true;
        }

        /// <summary>
        /// Whether the owner of an object that arrived from another region is an account the user service knows (its profile, cached by the user service for a few minutes), or the group the object
        /// is deeded to (its owner is its group). An object with no owner is not known to anyone. "Unknown" is remembered (<see cref="UnknownOwnerLifetime"/>) only when the user service said there is no such account;
        /// a lookup that failed, timed out or could not be made is refused this time and asked again the next.
        /// </summary>
        private bool OwnerOfIncomingObjectIsKnown(SceneObjectGroup sog, out string reason, out bool lookupFailed)
        {
            reason = String.Empty;
            lookupFailed = false;
            UUID owner = sog.OwnerID;
            if (owner == UUID.Zero)
            {
                reason = "the object has no owner";
                return false;
            }

            if (sog.GroupID == owner)
                return true;    // deeded to a group: the owner is the group

            if (OwnerWasUnknownRecently(owner))
            {
                reason = "the object's owner " + owner + " is not an account the grid knows";
                return false;
            }

            try
            {
                UserProfileData profile = CommsManager.UserService.LookUpUserProfile(owner, out bool answered);
                if (profile != null)
                    return true;

                if (!answered)
                {
                    // The user service gave no answer (it could not be reached, or timed out): the owner is not known yet, and the object goes back to where it came from, but "unknown" is not remembered:
                    // the next crossing of this owner's objects asks again.
                    reason = "the owner could not be looked up";
                    lookupFailed = true;
                    return false;
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // The user server could not be asked: not known, and the object goes back to where it came from (and the failure is not remembered either).
                reason = "the owner could not be looked up (" + e.GetType().Name + ")";
                lookupFailed = true;
                return false;
            }

            RememberUnknownOwner(owner);
            reason = "the object's owner " + owner + " is not an account the grid knows";
            return false;
        }

        /// <summary>How long an owner the user service did not produce is remembered as unknown (see <see cref="OwnerOfIncomingObjectIsKnown"/>).</summary>
        public static readonly TimeSpan UnknownOwnerLifetime = TimeSpan.FromSeconds(60);

        /// <summary>The most unknown owners remembered at once.</summary>
        public const int UnknownOwnerCapacity = 1024;

        private readonly Dictionary<UUID, long> m_unknownOwners = new Dictionary<UUID, long>();

        /// <summary>The clock the unknown owners age by (milliseconds); a test sets its own.</summary>
        internal Func<long> IncomingOwnerClock { get; set; } = () => Environment.TickCount64;

        /// <summary>The number of unknown owners remembered now.</summary>
        internal int UnknownOwnerCount
        {
            get { lock (m_unknownOwners) { return m_unknownOwners.Count; } }
        }

        private bool OwnerWasUnknownRecently(UUID owner)
        {
            lock (m_unknownOwners)
            {
                if (!m_unknownOwners.TryGetValue(owner, out long until))
                    return false;
                if (until > IncomingOwnerClock())
                    return true;
                m_unknownOwners.Remove(owner);
                return false;
            }
        }

        private void RememberUnknownOwner(UUID owner)
        {
            lock (m_unknownOwners)
            {
                long now = IncomingOwnerClock();
                if (m_unknownOwners.Count >= UnknownOwnerCapacity && !m_unknownOwners.ContainsKey(owner))
                {
                    List<UUID> expired = new List<UUID>();
                    UUID soonest = UUID.Zero;
                    long soonestAt = long.MaxValue;
                    foreach (KeyValuePair<UUID, long> pair in m_unknownOwners)
                    {
                        if (pair.Value <= now)
                            expired.Add(pair.Key);
                        else if (pair.Value < soonestAt)
                        {
                            soonestAt = pair.Value;
                            soonest = pair.Key;
                        }
                    }
                    foreach (UUID key in expired)
                        m_unknownOwners.Remove(key);
                    if (m_unknownOwners.Count >= UnknownOwnerCapacity)
                        m_unknownOwners.Remove(soonest);
                }
                m_unknownOwners[owner] = now + (long)UnknownOwnerLifetime.TotalMilliseconds;
            }
        }

        // If it helps for higher performance beyond logins, pass null for firstName, lastName and clientversion.
        public virtual bool AuthorizeUserInRegion(UUID agentId, string firstName, string lastName, string clientVersion, out string reason)
        {
            reason = String.Empty;
            string userName = "user";
            if ((firstName != null) && (lastName != null))
                userName = firstName + " " + lastName;

            if (!m_strictAccessControl) return true;

            try
            {
                if (Permissions.IsGod(agentId)) return true;
            }
            catch (UserProfileException e)
            {
                m_log.WarnFormat("[SCENE]: User {0} ({1}) was denied access to the region due to an exception {2}", agentId, userName, e);

                reason = String.Format("Unable to load your user profile/inventory. Try again later.");
                return false;
            }

            int currentRootAgents = SceneGraph.GetRootAgentCount();

            // Check hard limit on region.
            if (currentRootAgents >= m_maxRootAgents)
            {
                m_log.WarnFormat("[SCENE]: User {0} ({1}) was denied access to the region because it was full ({2})", agentId, userName, currentRootAgents);
                reason = String.Format("Region is full ({0} of {1})", currentRootAgents, m_maxRootAgents);
                return false;
            }

            // Check estate soft limit on region.
            if (currentRootAgents >= RegionInfo.RegionSettings.AgentLimit)
            {
                if (RegionInfo.EstateSettings.HasAccess(agentId) == false)
                {
                    m_log.WarnFormat(
                        "[SCENE]: User {0} ({1}) was denied access to the region because estate limit ({2} of {3}) was reached",
                        agentId, userName, currentRootAgents, RegionInfo.RegionSettings.AgentLimit);
                    reason = "Region estate limit has been reached";
                    return false;
                }
            }

            if (IsBlacklistedUser(agentId))
            {
                m_log.WarnFormat("[SCENE]: Denied access to: {0} ({1}) at {2} because the user is blacklisted",
                                    agentId, userName, RegionInfo.RegionName);
                reason = String.Format("{0} is blacklisted on that region", userName);
                return false;
            }

            if (m_regInfo.EstateSettings.IsBanned(agentId))
            {
                m_log.WarnFormat("[SCENE]: Denied access to: {0} ({1}) at {2} because the user is on the banlist",
                                agentId, userName, RegionInfo.RegionName);
                reason = String.Format("{0} is banned from that region", userName);
                return false;
            }

            if (clientVersion != null)  // if authorizing for login, not crossing
            {
                if (!EventManager.TriggerOnAuthorizeUser(agentId, firstName, lastName, clientVersion, ref reason))
                {
                    //module denied entry
                    m_log.WarnFormat("[SCENE]: Denied access to: {0} ({1} {2}) at {3} because of a module: {4}",
                                    agentId, firstName, lastName, RegionInfo.RegionName, reason);
                    return false;
                }
            }

            // Avoid the profile lookup when we don't need it.
            if (m_regInfo.ProductAccess != ProductAccessUse.Anyone)
            {
                bool allowed = false;
                // Region has access restricted to certain user types, i.e. Plus
                if (IsGodUser(agentId))
                    allowed = true;
                else
                if (m_regInfo.ProductAccessAllowed(ProductAccessUse.PlusOnly))
                {
                    // At least this call is limited to restricted regions only,
                    // and we'll cache this for immediate re-use.
                    UserProfileData profile = CommsManager.UserService.GetUserProfile(agentId);
                    if (profile != null)
                        if (m_regInfo.UserHasProductAccess(profile))
                            allowed = true;
                }

                if (!allowed)
                {
                    // We failed to gain access to this restricted region via product access
                    m_log.WarnFormat("[SCENE]: Denied access to: {0} ({1} {2}) at {3} because region is restricted.",
                            agentId, userName, RegionInfo.RegionName, reason);
                    reason = String.Format("Access to {0} is restricted", RegionInfo.RegionName);
                    return false;
                }
            }

            if (m_regInfo.EstateSettings.PublicAccess)
                return true;

            if (m_regInfo.EstateSettings.HasAccess(agentId))
                return true;

            IGroupsModule gm = RequestModuleInterface<IGroupsModule>();
            if (gm == null)
            {
                reason = "Groups module error";
                m_log.WarnFormat("[SCENE]: Denied access to: {0} ({1} {2}) at {3}: {4}",
                                agentId, firstName, lastName, RegionInfo.RegionName, reason);
                return false;
            }

            ScenePresence sp = GetScenePresence(agentId);
            IClientAPI client = (sp != null) ? sp.ControllingClient : null;
            foreach (UUID groupId in m_regInfo.EstateSettings.EstateGroups)
            {
                // check agent.Id in group
                if (FastConfirmGroupMember(client, agentId, groupId))
                    return true;
            }

            m_log.WarnFormat("[SCENE]: Denied access to: {0} ({1} {2}) at {3} because the user does not have region access",
                            agentId, firstName, lastName, RegionInfo.RegionName);
            reason = String.Format("{0} {1} does not have access to region: {2}", firstName, lastName, RegionInfo.RegionName);
            return false;
        }

        // If it helps for higher performance beyond logins, pass null for firstName and lastName.
        // This does not check region entry access.  (Call AuthorizeUserInRegion separately.)
        public virtual bool AuthorizeUserInParcel(UUID agentID, string firstName, string lastName, ILandObject land, Vector3 pos, out string reason)
        {
            reason = String.Empty;
            string userName = "user";
            if ((firstName != null) && (lastName != null))
                userName = firstName + " " + lastName;

            // Check land parcel access
            if (land != null)
            {
                ParcelPropertiesStatus denyReason;
                float minZ;
                if (TestBelowHeightLimit(agentID, pos, land, out minZ, out denyReason))
                {
                    string who;
                    if ((firstName != null) && (lastName != null))
                        who = firstName + " " + lastName;
                    else
                        who = agentID.ToString();

                    reason = String.Format("{0} denied access to destination parcel", who);
                    m_log.WarnFormat("[SCENE]: {0}", reason);
                    return false;
                }
            }
            return true;
        }

        public void HandleLogOffUserFromGrid(UUID AvatarID, UUID RegionSecret, string message)
        {
            // a pointer this region kept for the session goes with it (ADR 0048 point 6), whether or not an avatar of it is here
            ForwardPointers.Drop(AvatarID, RegionSecret);

            ScenePresence loggingOffUser = null;
            loggingOffUser = GetScenePresence(AvatarID);
            if (loggingOffUser != null)
            {
                UUID localRegionSecret = UUID.Zero;
                bool parsedsecret = UUID.TryParse(m_regInfo.regionSecret, out localRegionSecret);

                // Region Secret is used here in case a new sessionid overwrites an old one on the user server.
                // Will update the user server in a few revisions to use it.

                // The client is read once (the review of A8 stage 1): a held avatar's stand-in ends the session at the kick, so no takeover comes in the second below, and a stand-in the viewer took over just
                // before passes the kick and the close on to that viewer, the avatar's client when they are sent.
                IClientAPI client = loggingOffUser.ControllingClient;
                if (client == null)
                {
                    // already cleaned up
                }
                else if (RegionSecret == client.SecureSessionId || (parsedsecret && RegionSecret == localRegionSecret))
                {
                    // the user server sent this: it does not need to be told the session ended (ADR 0048 point 6)
                    loggingOffUser.NoteEndedByTheGrid();
                    // a child presence is a circuit with a viewer behind it, which Kick leaves alone: it is told why too
                    if (loggingOffUser.IsChildAgent && !loggingOffUser.IsHeld)
                        client.KickEvenIfChild(message);
                    else
                        client.Kick(message);
                    // Give them a second to receive the message!
                    Thread.Sleep(1000);
                    client.Close();
                }
                else
                {
                    m_log.Info("[USERLOGOFF]: System sending the LogOff user message failed to sucessfully authenticate");
                }
            }
            else
            {
                m_log.InfoFormat("[USERLOGOFF]: Got a logoff request for {0} but the user isn't here.  The user might already have been logged out", AvatarID.ToString());
            }
        }

        public virtual bool IncomingChildAgentDataUpdate(AgentData cAgentData)
        {
            int childAgentDataUpdateStart = Environment.TickCount;

            try
            {
                //            m_log.DebugFormat(
                //                "[SCENE]: Incoming child agent update for {0} in {1}", cAgentData.AgentID, RegionInfo.RegionName);

                // We have to wait until the viewer contacts this region after receiving EAC.
                // That calls AddNewClient, which finally creates the ScenePresence
                ScenePresence SP = WaitScenePresence(cAgentData.AgentID, 5000);//WaitGetScenePresence(cAgentData.AgentID);
                if (SP == null)
                {
                    m_log.ErrorFormat("[SCENE]: Timeout waiting for ChildAgentUpdate presence for {0} in {1}", cAgentData.AgentID.ToString(), RegionInfo.RegionName);
                    return false;
                }

                SP.ChildAgentDataUpdate(cAgentData);
                return true;
            }
            finally
            {
                m_log.DebugFormat("[SCENE]: IncomingChildAgentDataUpdate {0} ms", Environment.TickCount - childAgentDataUpdateStart);
            }
        }

        public virtual bool IncomingChildAgentDataUpdate(AgentPosition cAgentData)
        {
            //            m_log.Info("[SCENE]: IncomingChildAgentDataUpdate in " + RegionInfo.RegionName + " at " + cAgentData.Position.ToString());
            ScenePresence childAgentUpdate = GetScenePresence(cAgentData.AgentID);
            if (childAgentUpdate == null)
            {
                //                m_log.WarnFormat("[SCENE]: Agent {0} not found in {1} for incoming child agent data update.", cAgentData.AgentID.ToString(), RegionInfo.RegionName);
                return false;
            }

            // I can't imagine *yet* why we would get an update if the agent is a root agent..
            // however to avoid a race condition crossing borders..
            if (childAgentUpdate.IsChildAgent)
            {
                uint rRegionX = (uint)(cAgentData.RegionHandle >> 40);
                uint rRegionY = (((uint)(cAgentData.RegionHandle)) >> 8);
                uint tRegionX = RegionInfo.RegionLocX;
                uint tRegionY = RegionInfo.RegionLocY;
                //Send Data to ScenePresence
                childAgentUpdate.ChildAgentPositionUpdate(cAgentData, tRegionX, tRegionY, rRegionX, rRegionY);
                // Not Implemented:
                //TODO: Do we need to pass the message on to one of our neighbors?
            }

            return true;
        }

        /// <summary>
        /// A crossing's (or a teleport's) child agent update. <paramref name="heldTimeLeft"/> is what is left of the 30 s of a held ride when the update is a held rider entry's (a duration, so that no clock has to agree);
        /// null for an update that starts the hold with the whole of it. <paramref name="standingEntry"/> is the entry of an avatar on foot that crosses alone (ADR 0048 point 12, <see cref="IncomingHeldAvatar"/>): the
        /// avatar is made held where it stands, with the velocity it had, and runs no provisional character and takes no forwarded controls.
        /// </summary>
        public ChildAgentUpdate2Response IncomingChildAgentDataUpdate2(AgentData data, TimeSpan? heldTimeLeft = null, bool standingEntry = false, ulong? firstRegion = null)
        {
            int childAgentDataUpdateStart = Environment.TickCount;
            string reason = "error";
            bool heldSlotReserved = false;

            try
            {
                //            m_log.DebugFormat(
                //                "[SCENE]: Incoming child agent update for {0} in {1}", cAgentData.AgentID, RegionInfo.RegionName);

                ScenePresence SP = GetScenePresence(data.AgentID);
                if (SP == null)
                {
                    m_log.ErrorFormat("[SCENE]: ChildAgentUpdate2 couldn't find presence for {0} in {1}", data.AgentID, RegionInfo.RegionName);
                    return ChildAgentUpdate2Response.Error;
                }

                if (!SP.IsChildAgent)
                {
                    if (SP.IsHeld && TakeRetryOfHeldRide(SP, data))
                    {
                        reason = "held ride retried";
                        return ChildAgentUpdate2Response.Ok;
                    }
                    // Just ignore it (but no error)
                    reason = "authorized";
                    return ChildAgentUpdate2Response.Ok;
                }

                bool mayRunProvisionally = (data.LocomotionFlags & AgentLocomotionFlags.Crossing) != 0 && data.AuthorityEpoch != 0 && data.SatOnGroup == UUID.Zero && !standingEntry;
                bool isRide = (data.LocomotionFlags & AgentLocomotionFlags.Crossing) != 0 && data.AuthorityEpoch != 0 && data.SatOnGroup != UUID.Zero;   // before the update is applied: it zeroes the seat when the seat is not here
                // A crossing the region left cancelled before its update came is refused, a ride's as well as an avatar on foot's: the acceptance of a ride registers the rider on its seat, which nothing would undo for a crossing
                // the region left has already rolled back (ADR 0045 point 6, handoff brief 63c-4).
                if ((mayRunProvisionally || isRide) && SP.IsCrossingCancelled(data.AuthorityChain, data.AuthorityEpoch, data.RegionHandle))
                {
                    reason = "cancelled";
                    StatsReporter?.Measurements.ProvisionalCounted(ProvisionalOutcome.RefusedAfterCancel);
                    return ChildAgentUpdate2Response.AccessDenied;
                }
                if (isRide && GetSceneObjectPart(data.SatOnPrim) != null)
                {
                    // A region that holds the most held avatars it may refuses one more ride, before anything is recorded or changed: the region left bounces it (ADR 0048 point 2). The slot is taken here, in one
                    // step with the count, and given to the presence when it is held; any other end of this update gives it back (the finally below).
                    if (!TryReserveHeldSlot())
                    {
                        reason = "held cap";
                        StatsReporter?.Measurements.ProvisionalCounted(ProvisionalOutcome.OverCap);
                        return ChildAgentUpdate2Response.AccessDenied;
                    }
                    heldSlotReserved = true;
                }
                if (standingEntry && data.SatOnGroup == UUID.Zero)
                {
                    // An avatar on foot that crosses alone is held here at once, so it takes one of the region's held slots, in one step with the count (ADR 0048 point 12).
                    if (!TryReserveHeldSlot())
                    {
                        reason = "held cap";
                        StatsReporter?.Measurements.ProvisionalCounted(ProvisionalOutcome.OverCap);
                        return ChildAgentUpdate2Response.AccessDenied;
                    }
                    heldSlotReserved = true;
                }
                if (mayRunProvisionally)
                {
                    // A region that holds the most provisional avatars it may refuses one more, before anything is recorded or changed (ADR 0045 point 7).
                    // With as many forwarding windows open too the crossing is taken, unforwarded and unacknowledged as in stage 63c-2, and runs no provisional avatar: the cap holds either way.
                    if (!SP.IsProvisionalRoot && System.Linq.Enumerable.Count(GetScenePresences(), p => p.IsProvisionalRoot) >= ProvisionalRules.PerRegion
                        && System.Linq.Enumerable.Count(GetScenePresences(), p => p != SP && p.HasOpenIncomingControlsWindow) < ControlsForwardingRules.WindowsPerRegion)
                    {
                        reason = "provisional cap";
                        StatsReporter?.Measurements.ProvisionalCounted(ProvisionalOutcome.OverCap);
                        return ChildAgentUpdate2Response.AccessDenied;
                    }
                }

                if ((data.LocomotionFlags & (AgentLocomotionFlags.Crossing | AgentLocomotionFlags.Teleport)) != 0)
                {
                    // The authority epoch (ADR 0045 point 1, handoff brief 63c-2): a crossing or teleport is taken only with an epoch higher than any this region recorded for the avatar, and is recorded with its sender.
                    // An update with no epoch (0) is from a region of the previous minor: a crossing of today's kind, never compared with what is held, and the chain of epochs ends (ADR 0047 point 7).
                    switch (SP.Authority.TryAccept(data.AuthorityEpoch, data.AuthorityChain, data.RegionHandle))
                    {
                        case EpochDecision.Stale:
                            reason = "stale epoch";
                            StatsReporter?.Measurements.EpochWasRefused();
                            m_log.WarnFormat("[SCENE]: A child agent update of {0} in {1} refused: epoch {2} is not higher than the one held", data.AgentID, RegionInfo.RegionName, data.AuthorityEpoch);
                            return ChildAgentUpdate2Response.AccessDenied;
                        case EpochDecision.Accepted:
                            data.AuthorityEpochTaken = true;
                            break;
                    }
                }

                if (!AuthorizeUserInRegion(data.AgentID, SP.Firstname, SP.Lastname, null, out reason))
                {
                    SP.ControllingClient.SendAlertMessage("Could not enter region '" + RegionInfo.RegionName + "': " + reason);
                    return ChildAgentUpdate2Response.AccessDenied;
                }

                if (data.SatOnGroup == UUID.Zero)
                {
                    // In this case, data.Position is good. It may be outside 0 to 256 (a standing rider's, up to the reach past the line: ADR 0050), where no parcel is found and the check would read "no parcel" as "allowed":
                    // the check is made at the position clamped into the region, so the parcel at the edge answers for it.
                    Vector3 parcelCheckPosition = data.Position;
                    // An avatar that arrives on its ride (ADR 0050 point 6) is put where the ride is now: that is the position that is checked, not the one the message carried, which is the sender's. Only a crossing carries a ride:
                    // a teleport's update may have the fields (the packing of an update does), and a ride of the same id in this region is not what a teleport lands on (review of A5, L3).
                    if ((data.LocomotionFlags & AgentLocomotionFlags.Crossing) != 0 && data.StandingOnGroup != UUID.Zero && ScenePresence.TryPlaceOnRide(this, data.StandingOnGroup, data.StandingOffset, out Vector3 placedOnRide, out UUID _))
                        parcelCheckPosition = placedOnRide;
                    Util.ForceValidRegionXY(ref parcelCheckPosition);
                    ILandObject land = LandChannel.GetLandObject(parcelCheckPosition.X, parcelCheckPosition.Y);
                    if (!AuthorizeUserInParcel(data.AgentID, SP.Firstname, SP.Lastname, land, parcelCheckPosition, out reason))
                    {
                        SP.ControllingClient.SendAlertMessage("Could not enter region '" + RegionInfo.RegionName + "': " + reason);
                        return ChildAgentUpdate2Response.AccessDenied;
                    }
                }
                // else data.Position is no good when seated, would use this:
                // Vector3 pos = GetSceneObjectPart(data.SatOnPrim).AbsolutePosition + data.SatOnPrimOffset;

                reason = "authorized";

                // A character of an earlier crossing is not this update's: a teleport, a crossing of today's kind and a crossing that runs no provisional avatar all end it first, before the update's position is written (the
                // character's pose would be copied over it). Only the provisional crossing's own update (a retry with a higher epoch included) keeps it, and replaces it below.
                if ((data.LocomotionFlags & (AgentLocomotionFlags.Crossing | AgentLocomotionFlags.Teleport)) != 0 && !(mayRunProvisionally && data.AuthorityEpochTaken))
                {
                    SP.CancelProvisionalRoot(ProvisionalOutcome.Cancelled);
                    SP.StopWatchingArrival();
                }
                SP.ChildAgentDataUpdate2(data);

                if ((data.LocomotionFlags & AgentLocomotionFlags.Crossing) != 0)
                {
                    // The region left forwards the viewer's controls for a few seconds; this region takes them only for the epoch it has just taken (ADR 0045 point 3).
                    if (data.AuthorityEpochTaken && standingEntry)
                        SP.CloseIncomingControlsWindow();   // no input reaches a held avatar on foot (ADR 0048 point 12): the region left's forwarded controls are not taken for it
                    else if (data.AuthorityEpochTaken)
                    {
                        // Over the cap no window opens, and the epoch is then not acknowledged either: the region left forwards nothing, as for a region of the previous minor, instead of sending messages for a window that is not there.
                        if (!SP.OpenIncomingControlsWindow(data.AuthorityEpoch, heldSlotReserved))
                            data.AuthorityEpochTaken = false;
                    }
                    else
                        SP.CloseIncomingControlsWindow();   // a crossing of today's kind: the window of an earlier crossing, if any, is not this one's

                    // From the acceptance the region simulates the avatar itself (ADR 0045 point 2). Only for a crossing whose epoch was acknowledged: the region left sends a cancel or asks the state of an acknowledged crossing only,
                    // and one that is not told would roll back as ever while a character ran here (ADR 0047 point 7).
                    bool running = data.AuthorityEpochTaken && mayRunProvisionally && SP.BeginProvisionalRoot(data.AuthorityEpoch, data.AuthorityChain, data.RegionHandle);
                    if (!running)
                        SP.CancelProvisionalRoot(ProvisionalOutcome.Cancelled);   // an earlier crossing's character is not this one's

                    // An acknowledged crossing that runs no avatar here (a seated one, a bot, no physics) is asked about by the region left all the same, and answered provisional until it is a root: it has the same time-out and
                    // tombstone as one that does, so that the region left is told unknown in the end and rolls back as a 10.0.x region did (ADR 0045 point 6, review of 63c-3 round 2).
                    if (data.AuthorityEpochTaken && !running)
                        SP.WatchArrival(data.AuthorityEpoch, data.AuthorityChain, data.RegionHandle);
                    else
                        SP.StopWatchingArrival();

                    SP.CrossingAcceptedAt = System.Diagnostics.Stopwatch.GetTimestamp();

                    // A rider of a vehicle that is already here (the object crossed first) is held from now (ADR 0048 point 3): a root of this region, seated and shown to the other viewers, with the region's stand-in as its
                    // client and the viewer's circuit parked until the viewer takes it over; the object's scripts are told, so that the controls the region left forwards reach the one that took them. Only for the
                    // crossing whose epoch was acknowledged, which the region left cancels and asks about: a crossing that is not acknowledged is the 10.0.x crossing, and the root does it all at the viewer's arrival.
                    if (data.AuthorityEpochTaken && data.SatOnGroup != UUID.Zero && heldSlotReserved && SP.BeginHeld(data.AuthorityEpoch, data.AuthorityChain, data.RegionHandle, slotReserved: true, timeLeft: heldTimeLeft, firstRegion: firstRegion))
                        heldSlotReserved = false;   // the presence owns the slot now
                    else if (data.AuthorityEpochTaken && standingEntry && data.SatOnGroup == UUID.Zero && heldSlotReserved && SP.BeginHeldStanding(data.AuthorityEpoch, data.AuthorityChain, data.RegionHandle, slotReserved: true, timeLeft: heldTimeLeft, firstRegion: firstRegion))
                        heldSlotReserved = false;
                    CrossingTimer.RecordPhase(StatsReporter?.Measurements, data.SatOnGroup == UUID.Zero ? CrossingKind.Avatar : CrossingKind.AvatarSeated,
                        data.AgentID, CrossingPhase.Receive, TimeSpan.FromMilliseconds(Environment.TickCount - childAgentDataUpdateStart));
                }

                Util.FireAndForget((o) =>
                {
                    SP.ConfirmHandoff(false);
                });
                return ChildAgentUpdate2Response.Ok;
            }
            finally
            {
                if (heldSlotReserved)
                    ReleaseHeldSlot();
                m_log.DebugFormat("[SCENE]: IncomingChildAgentDataUpdate {0} ms: {1}", Environment.TickCount - childAgentDataUpdateStart, reason);
            }
        }

        /// <summary>
        /// The update of a ride whose avatar is held here, tried again by the region left with a higher epoch (its first answer was lost): the epoch is taken and acknowledged and the forwarding window opened for it,
        /// the hold is kept as it is, with its first deadline (ADR 0048 point 6), and the release is sent again. Nothing of the update is applied: the held avatar is the ride's. Returns false when the update is not a
        /// retry of the held ride (another sender, chain or seat, not a crossing, a stale epoch), which is then ignored as any update of a root is.
        /// </summary>
        private bool TakeRetryOfHeldRide(ScenePresence SP, AgentData data)
        {
            if ((data.LocomotionFlags & AgentLocomotionFlags.Crossing) == 0 || data.AuthorityEpoch == 0 || data.SatOnGroup == UUID.Zero || data.AuthorityChain != SP.Authority.Chain
                || SP.Authority.Read(out ulong sender) >= data.AuthorityEpoch || sender != data.RegionHandle || !SP.IsRetryOfHeld(data.AuthorityChain, data.RegionHandle, data.SatOnPrim))
                return false;
            if (SP.Authority.TryAccept(data.AuthorityEpoch, data.AuthorityChain, data.RegionHandle) != EpochDecision.Accepted || !SP.RenewHeld(data.AuthorityEpoch, data.AuthorityChain, data.RegionHandle, data.SatOnPrim))
                return false;

            // Acknowledged even when no window can open: the avatar is a root here, and a region left that was not told it took would roll back as 10.0.x did (two roots).
            data.AuthorityEpochTaken = true;
            SP.OpenIncomingControlsWindow(data.AuthorityEpoch, ride: true);
            SP.ExpectRelease(data.RegionHandle, data.CallbackURI);
            Util.FireAndForget((o) => SP.ConfirmHandoff(false));
            m_log.InfoFormat("[CROSSING]: {0} held ride tried again by region {1} (epoch {2}): the hold is kept", data.AgentID, data.RegionHandle, data.AuthorityEpoch);
            return true;
        }

        /// <summary>
        /// A message from the region an avatar has just crossed out of: the viewer's controls, forwarded (ADR 0045 points 3, 4 and 8; handoff brief 63c-2). The grid key and the size were checked before this is called.
        /// The sender must be a region the grid has registered near this one; the avatar must be here with the epoch of that sender's crossing; and the window must be open (<see cref="ScenePresence.AcceptForwardedControls"/>).
        /// What came of it is counted and returned; <see cref="ControlsOutcomes"/> gives the HTTP status.
        /// </summary>
        public ControlsOutcome IncomingForwardedControls(UUID agentId, Halcyon.Framework.Communications.Messages.ControlsForwardMessage message)
        {
            long arrivedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            ControlsOutcome outcome = ForwardedControlsOutcome(agentId, message, arrivedAt);
            StatsReporter?.Measurements.ControlsCounted(ControlsDirection.Received, outcome);
            return outcome;
        }

        private ControlsOutcome ForwardedControlsOutcome(UUID agentId, Halcyon.Framework.Communications.Messages.ControlsForwardMessage message, long arrivedAt)
        {
            if (message == null)
                return ControlsOutcome.Malformed;

            // The sender is a region the grid has registered near this one, and not this region itself: the grid's record, never an address from the message.
            if (message.SenderRegion == RegionInfo.RegionHandle || !IsRegisteredNeighbour(message.SenderRegion))
                return ControlsOutcome.UnknownSender;

            ScenePresence presence = GetScenePresence(agentId);
            if (presence == null || presence.PassedOn)
            {
                // An avatar this region passed on is not here: its forward pointer relays what the region left forwards, to the region the avatar went on to (ADR 0048 point 4).
                ForwardPointer pointer = ForwardPointers.Find(agentId);
                if (pointer != null)
                    return RelayForwardedControls(pointer, message);
            }
            if (presence == null)
                return ControlsOutcome.NotAuthority;

            return presence.AcceptForwardedControls(message, arrivedAt);
        }

        /// <summary>
        /// A forwarded message for an avatar this region passed on: checked as the region entered checks it (the sender and the epoch this region took of the ride, a window of the hold's length, the sequence and the rate), then
        /// sent on, in order, as this region's own message (its own sequence and the epoch it sent with the avatar) one region deeper. At <see cref="Halcyon.Framework.Communications.Messages.AuthorityEpoch.MaxChainDepth"/> regions
        /// the relay ends. The answer of the region after it ends the relay, and what ended it is this region's answer (<c>409</c> "direct" when the viewer's own updates are there, "closed" for the rest, a 10.0.x region included).
        /// </summary>
        private ControlsOutcome RelayForwardedControls(ForwardPointer pointer, Halcyon.Framework.Communications.Messages.ControlsForwardMessage message)
        {
            if (message.Epoch != 0 && message.Epoch < pointer.ReceivedEpoch)
                return ControlsOutcome.StaleEpoch;
            if (message.Epoch == 0 || message.Epoch != pointer.ReceivedEpoch || message.SenderRegion != pointer.ReceivedFrom)
                return ControlsOutcome.NotAuthority;
            if (message.Hops >= (uint)Halcyon.Framework.Communications.Messages.AuthorityEpoch.MaxChainDepth)
                return ControlsOutcome.WindowClosed;

            if (pointer.Incoming == null)
                return ControlsOutcome.WindowClosed;   // no window was open when the avatar went on (an avatar on foot that went on alone takes none: ADR 0048 point 12): no relay is made for nothing

            ControlsForwardingWindow relay;
            lock (pointer)
            {
                relay = pointer.Relay;
                if (relay == null)
                {
                    SimpleRegionInfo next = ResolveRegisteredRegion(pointer.NextHandle);
                    if (next == null)
                        return ControlsOutcome.WindowClosed;
                    UUID agent = pointer.AgentId;
                    long left = Math.Max(1L, pointer.ExpiresAt - ForwardPointers.Clock());
                    relay = new ControlsForwardingWindow(agent, RegionInfo.RegionHandle, pointer.SentEpoch, 0, forward => SendForwardedControls(next, agent, forward),
                        StatsReporter?.Measurements, null, TimeSpan.FromMilliseconds(left));
                    pointer.Relay = relay;
                    relay.Start();
                }
            }
            if (!relay.IsOpen)
                return relay.EndedWith == ControlsOutcome.Direct ? ControlsOutcome.Direct : ControlsOutcome.WindowClosed;

            IncomingControlsWindow incoming = pointer.Incoming;
            if (incoming == null)
                return ControlsOutcome.WindowClosed;
            return incoming.Admit(message.Sequence, Environment.TickCount64, () =>
            {
                relay.Offer(new ControlsSnapshot
                {
                    ControlFlags = message.ControlFlags,
                    BodyRotation = message.BodyRotation,
                    HeadRotation = message.HeadRotation,
                    CameraCenter = message.CameraCenter,
                    CameraAtAxis = message.CameraAtAxis,
                    CameraLeftAxis = message.CameraLeftAxis,
                    CameraUpAxis = message.CameraUpAxis,
                    Far = message.Far,
                    ReceivedAt = System.Diagnostics.Stopwatch.GetTimestamp() - (long)(Math.Max(0f, message.AgeMilliseconds) * System.Diagnostics.Stopwatch.Frequency / 1000f),
                    Hops = message.Hops + 1,
                    GameControl = message.GameControl?.ToState(),   // the controller state travels along the pointers with the keys, as it came (ADR scripting/0009 point 7.6)
                });
            });
        }

        /// <summary>
        /// A cancel from the region an avatar crossed out of (ADR 0045 point 6, handoff brief 63c-3): the crossing of <paramref name="epoch"/> of <paramref name="chain"/>, which <paramref name="sender"/> sent, is taken back.
        /// The grid key, the size and the shape of the path were checked before this is called. The sender must be a registered neighbour and, for a crossing this region holds, the region that sent it.
        /// </summary>
        public CrossingAnswer IncomingCrossingCancel(UUID agentId, ulong sender, ulong chain, uint epoch)
        {
            CrossingAnswer answer = CrossingAnswerFor(agentId, sender, chain, epoch, cancel: true);
            StatsReporter?.Measurements.AuthorityMessageCounted(CrossingMessageKind.Cancel, ControlsDirection.Received, answer);
            return answer;
        }

        /// <summary>The state of a crossing, asked by the region left when its release did not come (ADR 0045 point 6): <c>provisional</c>, <c>root</c> or <c>unknown</c>; the same checks as a cancel.</summary>
        public CrossingAnswer IncomingCrossingQuery(UUID agentId, ulong sender, ulong chain, uint epoch)
        {
            CrossingAnswer answer = CrossingAnswerFor(agentId, sender, chain, epoch, cancel: false);
            StatsReporter?.Measurements.AuthorityMessageCounted(CrossingMessageKind.Query, ControlsDirection.Received, answer);
            return answer;
        }

        private CrossingAnswer CrossingAnswerFor(UUID agentId, ulong sender, ulong chain, uint epoch, bool cancel)
        {
            if (epoch == 0 || chain == 0 || sender == RegionInfo.RegionHandle || !IsRegisteredNeighbour(sender))
                return CrossingAnswer.Refused;

            ScenePresence presence = GetScenePresence(agentId);
            if (presence == null)
            {
                // nothing is recorded for an avatar this region has no presence of; but a crossing it took, whose avatar has gone on and closed the presence here (a teleport), is remembered: never "unknown" for that
                if (cancel)
                    return CrossingAnswer.Nothing;
                return TakenCrossings.Took(agentId, sender, chain, epoch) ? CrossingAnswer.Superseded : CrossingAnswer.Unknown;
            }

            return cancel ? presence.CancelCrossing(sender, chain, epoch) : presence.QueryCrossing(sender, chain, epoch);
        }

        /// <summary>A neighbour this region already knows, or one the grid's record names (<see cref="RegisteredRegions"/>); a handle the grid does not know is none.</summary>
        private bool IsRegisteredNeighbour(ulong handle)
        {
            SurroundingRegionManager neighbours = SurroundingRegions;
            if (neighbours == null)
                return false;
            if (neighbours.GetKnownNeighborByHandle(handle) != null)
                return true;
            RegisteredRegions registered = neighbours.Registered;
            return registered != null && registered.Resolve(handle, registered.Now()) != null;
        }

        /// <summary>The crossings this region took whose avatar became a root here, remembered after the avatar has gone on or its presence has closed (<see cref="CrossingAnswer.Superseded"/>).</summary>
        internal readonly TakenCrossings TakenCrossings = new TakenCrossings();

        /// <summary>Replaces how a cancel or a query of a crossing is sent (tests: the scene of a test has no module for it).</summary>
        internal Func<CrossingMessageKind, SimpleRegionInfo, UUID, ulong, ulong, uint, System.Threading.Tasks.Task<(int Status, string Word)>> CrossingMessageSender;

        /// <summary>
        /// Sends a cancel or a query of a crossing this region began to the region entered, which has said it took the crossing's epoch, and returns what it answered: <see cref="CrossingAnswer.Unreachable"/> for no answer
        /// that message can have. Counted by that answer (<c>halcyon.region.crossing.authority_messages</c>).
        /// </summary>
        internal async System.Threading.Tasks.Task<CrossingAnswer> SendCrossingMessageAsync(CrossingMessageKind kind, SimpleRegionInfo target, UUID agentId, ulong chain, uint epoch)
        {
            (int Status, string Word) reply = (0, null);
            try
            {
                if (CrossingMessageSender != null)
                    reply = await CrossingMessageSender(kind, target, agentId, RegionInfo.RegionHandle, chain, epoch).ConfigureAwait(false);
                else if (m_interregionCommsOut != null)
                    reply = await m_interregionCommsOut.SendCrossingMessage(kind, target, agentId, RegionInfo.RegionHandle, chain, epoch).ConfigureAwait(false);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                m_log.WarnFormat("[CROSSING]: {0} of the crossing of {1} to {2} failed ({3})", CrossingAuthorityNames.Of(kind), agentId, target.RegionHandle, ex.GetType().Name);
            }

            CrossingAnswer answer = CrossingAuthorityNames.Read(kind, reply.Status, reply.Word);
            StatsReporter?.Measurements.AuthorityMessageCounted(kind, ControlsDirection.Sent, answer);
            return answer;
        }

        /// <summary>The forward pointers of the held avatars this region passed on (ADR 0048 point 4).</summary>
        internal readonly ForwardPointers ForwardPointers = new ForwardPointers();

        /// <summary>
        /// The rider query (ADR 0048 point 4): where is the rider of <paramref name="sessionId"/>? <see cref="RiderAnswer.HeldHere"/> when the avatar is here (held, or a root with its viewer), <c>passed</c> with the region that holds it
        /// and the capability path that region registered when this region only has a pointer and the next region says so, <c>none</c> when this region holds nothing of that session, <c>unknown</c> when it could not ask on.
        /// <paramref name="hops"/> is how many regions the question has been through: at <see cref="AuthorityEpoch.MaxChainDepth"/> it is not asked on.
        /// </summary>
        public RiderAnswer IncomingRiderQuery(UUID agentId, UUID sessionId, int hops)
        {
            ScenePresence presence = GetScenePresence(agentId);
            if (presence != null && presence.IsRiderOfSession(sessionId))
                return RiderAnswer.HeldHere;

            ForwardPointer pointer = ForwardPointers.Find(agentId, sessionId);
            if (pointer == null)
                return RiderAnswer.NotHere;
            if (hops >= Halcyon.Framework.Communications.Messages.AuthorityEpoch.MaxChainDepth)
                return RiderAnswer.NoAnswer;

            RiderAnswer next = WaitFor(AskWhereTheRiderIs(pointer.NextHandle, agentId, sessionId, hops + 1));
            switch (next.Where)
            {
                case RiderWhere.Held:
                    return RiderAnswer.PassedTo(pointer.NextHandle, pointer.NextPath);
                case RiderWhere.Passed:
                    return next;
                case RiderWhere.None:
                    return RiderAnswer.NotHere;
                default:
                    return RiderAnswer.NoAnswer;
            }
        }

        private static RiderAnswer WaitFor(System.Threading.Tasks.Task<RiderAnswer> asking)
        {
            try
            {
                return asking.GetAwaiter().GetResult();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                return RiderAnswer.NoAnswer;
            }
        }

        /// <summary>Replaces how the rider query is sent (tests).</summary>
        internal Func<ulong, UUID, UUID, int, System.Threading.Tasks.Task<(int Status, string Body)>> RiderQuerySender;

        /// <summary>
        /// Asks the region <paramref name="regionHandle"/> where the rider of this session is (ADR 0048 point 4): the grid's record of the region is called, never an address from a message. <see cref="RiderAnswer.NoAnswer"/>
        /// when the region cannot be found, does not answer in <see cref="HeldRules.QueryBound"/>, or answers something that is not an answer.
        /// </summary>
        internal async System.Threading.Tasks.Task<RiderAnswer> AskWhereTheRiderIs(ulong regionHandle, UUID agentId, UUID sessionId, int hops)
        {
            try
            {
                System.Threading.Tasks.Task<(int Status, string Body)> call;
                Func<ulong, UUID, UUID, int, System.Threading.Tasks.Task<(int Status, string Body)>> sender = RiderQuerySender;
                if (sender != null)
                    call = sender(regionHandle, agentId, sessionId, hops);
                else
                {
                    IInterregionCommsOut comms = m_interregionCommsOut;
                    SimpleRegionInfo region = comms == null ? null : ResolveRegisteredRegion(regionHandle);
                    if (region == null)
                        return RiderAnswer.NoAnswer;
                    call = comms.SendRiderQuery(region, agentId, sessionId, hops);
                }

                System.Threading.Tasks.Task finished = await System.Threading.Tasks.Task.WhenAny(call, System.Threading.Tasks.Task.Delay(HeldRules.QueryBound)).ConfigureAwait(false);
                if (finished != call)
                    return RiderAnswer.NoAnswer;
                (int status, string body) = await call.ConfigureAwait(false);
                return RiderAnswer.Read(status, body);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.DebugFormat("[CROSSING]: the rider query to region {0} failed ({1})", regionHandle, e.GetType().Name);
                return RiderAnswer.NoAnswer;
            }
        }

        /// <summary>
        /// The viewer of a held avatar this region passed on arrived (ADR 0048 point 4): sends it, with <c>TeleportFinish</c>, to the region that holds its avatar now. The next region of the pointer is asked where the
        /// rider is; <c>held</c> sends the viewer there, <c>passed</c> sends it to the holder the answer names, <c>none</c> sends nothing (the rider is not held anywhere) and no answer sends it to the next region of the pointer,
        /// which does the same when the viewer arrives. The address is the grid's record of the region, never one from a message.
        /// </summary>
        internal async System.Threading.Tasks.Task RedirectViewerAlongPointer(ForwardPointer pointer)
        {
            RiderAnswer answer = await AskWhereTheRiderIs(pointer.NextHandle, pointer.AgentId, pointer.SessionId, 1).ConfigureAwait(false);
            ulong handle;
            string path;
            switch (answer.Where)
            {
                case RiderWhere.None:
                    m_log.InfoFormat("[CROSSING]: {0} arrived at {1}, whose pointer leads to region {2}, which holds nothing of it: nothing is sent", pointer.AgentId, RegionInfo.RegionName, pointer.NextHandle);
                    return;
                case RiderWhere.Passed:
                    handle = answer.Handle;
                    path = answer.Path;
                    break;
                default:
                    handle = pointer.NextHandle;
                    path = pointer.NextPath;
                    break;
            }

            SimpleRegionInfo target = ResolveRegisteredRegion(handle);
            IEventQueue queue = RequestModuleInterface<IEventQueue>();
            if (target == null || queue == null || string.IsNullOrEmpty(path))
            {
                m_log.WarnFormat("[CROSSING]: {0} could not be sent on to region {1}: no record of it, or no event queue", pointer.AgentId, handle);
                return;
            }
            // simAccess and the location id as a teleport's destination is told (SendAvatarState); the flags say nothing but that it is a teleport the region asked for.
            if (!queue.TeleportFinishEvent(handle, 13, target.ExternalEndPoint, 4, (uint)TeleportFlags.ViaLocation, target.SeedCapabilityUrl(path), pointer.AgentId))
                m_log.WarnFormat("[CROSSING]: {0} could not be sent on to region {1}: the event was not queued", pointer.AgentId, handle);
            else
                m_log.InfoFormat("[CROSSING]: {0} arrived at {1} after its avatar went on: sent on to region {2}", pointer.AgentId, RegionInfo.RegionName, handle);
        }

        /// <summary>Replaces how forwarded controls are sent (tests: the scene of a test has no module for it).</summary>
        internal Func<SimpleRegionInfo, UUID, Halcyon.Framework.Communications.Messages.ControlsForwardMessage, System.Threading.Tasks.Task<(int Status, string Word)>> ForwardedControlsSender;

        /// <summary>Sends the viewer's controls on to the region an avatar crossed into: the status and the one word of its answer, 0 for none (<see cref="ControlsForwardingWindow"/>).</summary>
        internal System.Threading.Tasks.Task<(int Status, string Word)> SendForwardedControls(SimpleRegionInfo target, UUID agentId, Halcyon.Framework.Communications.Messages.ControlsForwardMessage message)
        {
            if (ForwardedControlsSender != null)
                return ForwardedControlsSender(target, agentId, message);

            IInterregionCommsOut comms = m_interregionCommsOut;
            if (comms == null)
                return System.Threading.Tasks.Task.FromResult((0, (string)null));
            return comms.SendForwardedControls(target, agentId, message);
        }

        /// <summary>
        /// Waits for a presence by UUID
        /// </summary>
        /// <param name="avatarID"></param>
        /// <returns></returns>
        protected ScenePresence WaitScenePresence(UUID avatarID, int waitTime)
        {
            return m_sceneGraph.WaitScenePresence(avatarID, waitTime);
        }

        public virtual bool IncomingReleaseAgent(UUID id)
        {
            return m_transitController.HandleReleaseAgent(id);
        }

        /// <summary>The region if it is one this region already knows as a neighbour (no question to the grid server), else null.</summary>
        public SimpleRegionInfo GetKnownRegion(ulong regionHandle)
        {
            return SurroundingRegions?.GetKnownNeighborByHandle(regionHandle);
        }

        /// <summary>
        /// The grid server's record of a region this one is allowed to call: a neighbour this region knows (from the grid, or from a message about a region the grid registered), else what the grid
        /// says about the handle. Null when the grid has no such region (or cannot be asked). Never what a caller's message says about the region (handoff brief 64 stage b, items 2 and 4).
        /// </summary>
        public SimpleRegionInfo ResolveRegisteredRegion(ulong regionHandle)
        {
            SimpleRegionInfo known = GetKnownRegion(regionHandle);
            if (known != null)
                return known;

            try
            {
                return CommsManager.GridService?.RequestNeighbourInfo(regionHandle);
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[SCENE]: The grid server could not be asked about region {0} ({1})", regionHandle, e.GetType().Name);
                return null;
            }
        }

        /// <summary>How long the release call waits between two tries to resolve the departing region (the departing region waits 10 s for the call).</summary>
        internal TimeSpan ReleaseRetryInterval { get; set; } = TimeSpan.FromMilliseconds(2500);

        /// <summary>How long the release call keeps trying to resolve the departing region: inside the 10 s the departing region waits, with room for the call itself.</summary>
        internal TimeSpan ReleaseRetryWindow { get; set; } = TimeSpan.FromSeconds(7);

        /// <summary>
        /// Tells the region the avatar came from that the viewer has contacted this one. The call goes to the address <b>this region</b> resolves for the departing region (the grid's record of
        /// it) and carries the grid key: the address the departing region wrote into its message (<paramref name="uri"/>) is never called (handoff brief 64 stage b, item 2: a forged
        /// callback address was a way to make this region send its grid key to any host). <paramref name="remembered"/> is the record this region resolved for the departing region when the avatar
        /// arrived (a known neighbour's, or the grid's answer); it is used first. A departing region that cannot be resolved now (the grid server does not answer) is tried again every
        /// <see cref="ReleaseRetryInterval"/> for <see cref="ReleaseRetryWindow"/>, in the background, because the departing region rolls the crossing back if the call has not come in 10 s while the
        /// viewer is already here (review of brief 64b, item 4). A region that cannot be resolved at all is never called.
        /// </summary>
        public void SendReleaseAgent(ulong regionHandle, UUID id, string uri, SimpleRegionInfo remembered = null)
        {
            SimpleRegionInfo departing = remembered ?? ResolveRegisteredRegion(regionHandle);
            if (!String.IsNullOrEmpty(uri) && uri != ReleaseAddress(departing, regionHandle, id))
                m_log.WarnFormat("[SCENE]: The release address in the child agent update for {0} is not the one this region resolves for region {1}: the resolved one is used", id, regionHandle);

            if (m_interregionCommsOut.SendReleaseAgent(regionHandle, id, ReleaseAddress(departing, regionHandle, id)) || departing != null)
                return;

            // Not a region of this process and not one the grid could be asked about just now: try again for a while without holding this thread.
            m_log.WarnFormat("[SCENE]: The departing region {0} of {1} could not be resolved: trying again for {2} s", regionHandle, id, (int)ReleaseRetryWindow.TotalSeconds);
            Util.FireAndForget(delegate (object o)
            {
                System.Diagnostics.Stopwatch waited = System.Diagnostics.Stopwatch.StartNew();
                while (waited.Elapsed + ReleaseRetryInterval <= ReleaseRetryWindow)
                {
                    Thread.Sleep(ReleaseRetryInterval);
                    SimpleRegionInfo found = ResolveRegisteredRegion(regionHandle);
                    if (found != null)
                    {
                        m_interregionCommsOut.SendReleaseAgent(regionHandle, id, ReleaseAddress(found, regionHandle, id));
                        return;
                    }
                }
                m_log.WarnFormat("[SCENE]: The departing region {0} of {1} could not be resolved: the release call was not sent", regionHandle, id);
            });
        }

        private static string ReleaseAddress(SimpleRegionInfo departing, ulong regionHandle, UUID id)
        {
            return departing == null ? String.Empty : departing.InsecurePublicHTTPServerURI + "/agent/" + id + "/" + regionHandle + "/release/";
        }

        /// <summary>
        /// Tell a single agent to disconnect from the region.
        /// </summary>
        /// <param name="regionHandle"></param>
        /// <param name="agentID"></param>
        public bool IncomingCloseAgent(UUID agentID)
        {
            m_log.InfoFormat("[SCENE]: Processing incoming close agent for {0}", agentID);

            ScenePresence presence = m_sceneGraph.GetScenePresence(agentID);
            if (presence != null)
            {
                if (presence.IsBot)
                {
                    //Bots get removed from the sim if they are teleported home
                    IBotManager manager = presence.Scene.RequestModuleInterface<IBotManager>();
                    if (manager != null)
                        manager.RemoveBot(presence.UUID, UUID.Zero); // this sends IncomingCloseAgent(agentId);
                }

                presence.ControllingClient.Close();
                return true;
            }

            // Agent not here
            return false;
        }

        /// <summary>What <see cref="IncomingCloseAgentFromRemote"/> did.</summary>
        public enum RemoteCloseResult
        {
            /// <summary>No such agent here.</summary>
            NotHere,
            /// <summary>The agent was a child agent here and its connection is closed.</summary>
            Closed,
            /// <summary>The agent is a root agent here: nothing was changed.</summary>
            Refused,
        }

        /// <summary>
        /// A close that came over the wire (<c>DELETE /agent/&lt;id&gt;/&lt;handle&gt;/</c>): another region telling this one to drop the child agent it holds for an avatar who logged out or went
        /// out of view. It closes <b>a child agent only</b>. A root agent is never closed by another region's call (a teleport or crossing ends with the release call, which acts on an avatar in transit
        /// and closes nothing), so a call that names one is refused and changes nothing: the key holder who sent it could otherwise remove any avatar from any region (handoff brief 64 follow-up).
        /// Regions of one process call <see cref="IncomingCloseAgent"/>, which the process trusts.
        /// </summary>
        public RemoteCloseResult IncomingCloseAgentFromRemote(UUID agentID)
        {
            ScenePresence presence = m_sceneGraph.GetScenePresence(agentID);
            if (presence == null)
                return RemoteCloseResult.NotHere;

            if (!presence.IsChildAgent)
            {
                m_log.WarnFormat("[SCENE]: A remote close of {0}, a root agent of region {1}, was refused", agentID, RegionInfo.RegionName);
                return RemoteCloseResult.Refused;
            }

            return IncomingCloseAgent(agentID) ? RemoteCloseResult.Closed : RemoteCloseResult.NotHere;
        }

        /// <summary>
        /// Requests information about this region from gridcomms
        /// </summary>
        /// <param name="regionHandle"></param>
        /// <returns></returns>
        public SimpleRegionInfo RequestNeighbouringRegionInfo(ulong regionHandle)
        {
            return _surroundingRegions.GetKnownNeighborByHandle(regionHandle);
        }

        /// <summary>
        /// Requests textures for map from minimum region to maximum region in world cordinates
        /// </summary>
        /// <param name="remoteClient"></param>
        /// <param name="minX"></param>
        /// <param name="minY"></param>
        /// <param name="maxX"></param>
        /// <param name="maxY"></param>
        public void RequestMapBlocks(IClientAPI remoteClient, int minX, int minY, int maxX, int maxY)
        {
            m_log.DebugFormat("[MAPBLOCK]: {0}-{1}, {2}-{3}", minX, minY, maxX, maxY);
            m_sceneGridService.RequestMapBlocks(remoteClient, minX, minY, maxX, maxY);
        }

        /// <summary>
        /// Tries to teleport agent to other region.
        /// </summary>
        /// <param name="remoteClient"></param>
        /// <param name="regionName"></param>
        /// <param name="position"></param>
        /// <param name="lookAt"></param>
        /// <param name="teleportFlags"></param>
        public void RequestTeleportLocation(IClientAPI remoteClient, string regionName, Vector3 position,
                                            Vector3 lookat, uint teleportFlags)
        {
            RegionInfo regionInfo = m_sceneGridService.RequestClosestRegion(regionName);
            if (regionInfo == null)
            {
                // can't find the region: Tell viewer and abort
                remoteClient.SendTeleportFailed("The region '" + regionName + "' could not be found.");
                return;
            }

            RequestTeleportLocation(remoteClient, regionInfo.RegionHandle, position, lookat, (TeleportFlags)teleportFlags);
        }

        /// <summary>
        /// Tries to teleport agent to other region.
        /// </summary>
        /// <param name="remoteClient"></param>
        /// <param name="regionHandle"></param>
        /// <param name="position"></param>
        /// <param name="lookAt"></param>
        /// <param name="teleportFlags"></param>
        public void RequestTeleportLocation(IClientAPI remoteClient, ulong regionHandle, Vector3 position,
                                            Vector3 lookAt, uint teleportFlags)
        {
            ScenePresence sp = null;
            lock (m_scenePresences)
            {
                m_scenePresences.TryGetValue(remoteClient.AgentId, out sp);
            }

            if (sp != null)
            {
                this.RequestTeleportToLocation(sp, regionHandle, position, lookAt, (TeleportFlags)teleportFlags);
            }
        }

        /// <summary>
        /// Tries to teleport agent to other region.
        /// </summary>
        /// <param name="remoteClient"></param>
        /// <param name="regionHandle"></param>
        /// <param name="position"></param>
        /// <param name="lookAt"></param>
        /// <param name="teleportFlags"></param>
        public void RequestTeleportLocation(IClientAPI remoteClient, ulong regionHandle, Vector3 position,
                                            Vector3 lookAt, TeleportFlags teleportFlags)
        {
            ScenePresence sp = null;
            lock (m_scenePresences)
            {
                m_scenePresences.TryGetValue(remoteClient.AgentId, out sp);
            }

            if (sp != null)
            {
                this.RequestTeleportToLocation(sp, regionHandle, position, lookAt, teleportFlags);
            }
        }

        /// <summary>
        /// Tries to teleport agent to landmark.
        /// </summary>
        /// <param name="remoteClient"></param>
        /// <param name="regionHandle"></param>
        /// <param name="position"></param>
        public void RequestTeleportLandmark(IClientAPI remoteClient, UUID regionID, Vector3 position)
        {
            RegionInfo info = CommsManager.GridService.RequestNeighbourInfo(regionID);

            if (info == null)
            {
                // can't find the region: Tell viewer and abort
                remoteClient.SendTeleportFailed("The teleport destination could not be found.");
                return;
            }

            ScenePresence sp = null;
            lock (m_scenePresences)
            {
                m_scenePresences.TryGetValue(remoteClient.AgentId, out sp);
            }

            if (sp != null)
            {
                this.RequestTeleportToLocation(sp, info.RegionHandle,
                    position, Vector3.Zero, TeleportFlags.SetLastToTarget | TeleportFlags.ViaLandmark);
            }
        }

        /// <summary>
        /// Try to teleport an agent to a new region.
        /// </summary>
        /// <param name="remoteClient"></param>
        /// <param name="RegionHandle"></param>
        /// <param name="position"></param>
        /// <param name="lookAt"></param>
        /// <param name="flags"></param>
        public void RequestTeleportToLocation(ScenePresence avatar, ulong regionHandle, Vector3 position,
                                                      Vector3 lookAt, LibreMetaverse.TeleportFlags teleportFlags)
        {
            if (avatar.IsInTransit || avatar.IsChildAgent || avatar.IsHeld)
            {
                // A held avatar has no viewer here to send the teleport to (ADR 0048 point 2): a script's or a god's teleport of it is refused, as for a child.
                m_log.DebugFormat("[SCENE COMMUNICATION SERVICE]: RequestTeleportToLocation cannot teleport {0} [{1}], not in region or held.", avatar.Name, avatar.UUID);
                return;
            }
            if (!Permissions.CanTeleport(avatar.UUID))
                return;

            Vector3 fromPosition = avatar.AbsolutePosition;
            IEventQueue eq = RequestModuleInterface<IEventQueue>();

            //lets just get this check out of the way. if the event queue is null we're totally screwed
            //with the current viewers
            if (eq == null) throw new InvalidOperationException("Can not teleport without an event queue");

            // Reset animations; the viewer does that in teleports.
            avatar.ResetAnimations();

            ulong fromRegionHandle = RegionInfo.RegionHandle;

            LandData fromParcel = CommsManager.GridService.RequestLandData(fromRegionHandle, (uint)fromPosition.X, (uint)fromPosition.Y);
            if (fromParcel == null)
            {
                avatar.ControllingClient.SendTeleportFailed("Teleport not available: Current region not available from grid service.");
                return;
            }

            LandData parcel = CommsManager.GridService.RequestLandData(regionHandle, (uint)position.X, (uint)position.Y);
            if (parcel == null)
            {
                avatar.ControllingClient.SendTeleportFailed("Destination region appears to be down.");
                return;
            }

            SimpleRegionInfo sreg;
            string destRegionName;

            if (regionHandle == fromRegionHandle)
            {
                sreg = RegionInfo;
                destRegionName = "this region";
            } else {
                sreg = RequestNeighbouringRegionInfo(regionHandle);
                if (sreg == null)
                {
                    //no real neighbor information about that region, consult the grid server
                    RegionInfo reg = m_sceneGridService.RequestNeighbouringRegionInfo(regionHandle);
                    if (reg == null)
                    {
                        avatar.ControllingClient.SendTeleportFailed("Destination region could not be found.");
                        return;
                    }
                    sreg = reg;
                    destRegionName = reg.RegionName;
                }
                else
                    destRegionName = String.Format("neighbor at ({0},{1})", sreg.RegionLocX, sreg.RegionLocY);
            }

            // Check for landing point or telehub override.
            if ((teleportFlags & (TeleportFlags.ViaLandmark | TeleportFlags.ViaLocation)) != 0)
            {
                bool set = false;
                EstateSettings neighborEstateSettings = StorageManager.EstateDataStore.LoadEstateSettings(sreg.RegionID);
                //Telehubs only work if allow direct teleport is disabled, and it only works on non estate owners/managers
                if (neighborEstateSettings != null && !neighborEstateSettings.AllowDirectTeleport && !neighborEstateSettings.IsEstateManager(avatar.UUID))
                {
                    //If no spawn points are set, just use the telehub's position
                    Telehub telehub = StorageManager.EstateDataStore.FindTelehub(sreg.RegionID);

                    if (telehub != null)
                    {
                        if (telehub.SpawnPos.Count == 0)
                        {
                            set = true;
                            position = telehub.TelehubLoc;
                        }
                        else
                        {
                            //Randomly put the user at one of the spawn points
                            set = true;
                            int spawnIndex = Util.RandomClass.Next(0, telehub.SpawnPos.Count);
                            position = telehub.SpawnRegionPosition(telehub.SpawnPos[spawnIndex]);   // the stored offset is from the telehub, in the world frame
                        }
                    }
                }

                if (!set && (parcel.OwnerID != avatar.UUID) && (fromParcel.GlobalID != parcel.GlobalID))
                {   // Changing parcels and not the owner.
                    if (!(IsGodUser(avatar.UUID) || IsEstateManager(avatar.UUID) || IsEstateOwnerPartner(avatar.UUID)))
                    {
                        if ((parcel.LandingType == LandingType.LandingPoint) && (parcel.UserLocation != Vector3.Zero))
                        {   // Parcel in landing point mode with a location specified.
                            // Force the user to the landing point.
                            position = parcel.UserLocation;
                            lookAt = parcel.UserLookAt;
                        }
                        else
                        if ((parcel.LandingType == LandingType.Blocked))
                        {
                            avatar.ControllingClient.SendTeleportFailed("Teleport routing at destination parcel is blocked.");
                            return;
                        }
                    }
                }
            }

            // Preserve flying status to viewer; must be set before SendLocalTeleport.
            JoltCharacter pa = avatar.PhysicsActor;
            if (pa != null && pa.Flying)
                teleportFlags |= TeleportFlags.IsFlying;
            else
                teleportFlags &= ~TeleportFlags.IsFlying;

            if (regionHandle == fromRegionHandle)
            {
                // Teleport within the same region
                m_log.DebugFormat(
                    "[SCENE COMMUNICATION SERVICE]: RequestTeleportToLocation {0} within {1}",
                    position, destRegionName);

                if (!Util.IsValidRegionXYZ(position))
                {
                    m_log.WarnFormat(
                        "[SCENE COMMUNICATION SERVICE]: RequestTeleportToLocation() was given an illegal position of {0} for avatar {1}, {2}.  Refusing teleport.",
                        position, avatar.Name, avatar.UUID);
                    return;
                }

                float localAVHeight = avatar.Appearance.AvatarHeight;
                float posZLimit = 0.25f + (float)Heightmap[(int)position.X, (int)position.Y];
                float newPosZ = posZLimit + localAVHeight;
                if (posZLimit >= (position.Z - (localAVHeight / 2)) && !(Single.IsInfinity(newPosZ) || Single.IsNaN(newPosZ)))
                {
                    position = position.WithZ(newPosZ);
                }

                avatar.StandUp(false, true);
                avatar.ControllingClient.SendLocalTeleport(position, lookAt, (uint)teleportFlags);
                avatar.Teleport(position);

                List<SceneObjectGroup> attachments = avatar.GetAttachments();
                foreach (var grp in attachments)
                {
                    grp.TriggerScriptChangedEvent(Changed.TELEPORT);
                }
            }
            else
            {
                m_log.DebugFormat(
                    "[SCENE COMMUNICATION SERVICE]: RequestTeleportToLocation to {0} in {1}",
                    position, destRegionName);

                avatar.StandUp(false, true);

                AvatarTransit.TransitArguments args = new AvatarTransit.TransitArguments
                {
                    DestinationRegion = sreg,
                    LocationInDestination = position,
                    TeleportFlags = teleportFlags,
                    Type = AvatarTransit.TransitType.OutboundTeleport,
                    UserId = avatar.UUID,
                };

                try
                {
                    var task = m_transitController.TryBeginTransit(args);
                    task.Wait();
                }
                catch (AggregateException e)
                {
                    m_log.ErrorFormat("[SCENE]: Teleport failed for {0} {1}", avatar.Name, e);

                    StringBuilder message = new StringBuilder();
                    message.AppendLine("Unable to complete teleport: ");
                    message.AppendLine();
                    foreach (var ex in e.InnerExceptions)
                    {
                        message.AppendLine(ex.Message);
                    }

                    if (avatar.ControllingClient != null) // null if the avatar is already in transit/gone
                        avatar.ControllingClient.SendTeleportFailed(message.ToString());
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[SCENE]: Teleport failed for {0} {1}", avatar.Name, e);
                    if (avatar.ControllingClient != null) // null if the avatar is already in transit/gone
                        avatar.ControllingClient.SendTeleportFailed(e.Message);
                }
            }
        }

        public Task CrossSittingAgentToNewRegion(ScenePresence scenePresence, SceneObjectGroup sceneObjectGroup,
            SceneObjectPart part, ulong newRegionHandle)
        {
            SimpleRegionInfo neighborInfo = _surroundingRegions.GetKnownNeighborByHandle(newRegionHandle);

            if (neighborInfo == null)
            {
                throw new InvalidOperationException(String.Format("Neighbor {0} was not found", newRegionHandle));
            }

            AvatarTransit.TransitArguments args = new AvatarTransit.TransitArguments
            {
                DestinationRegion = neighborInfo,
                LocationInDestination = scenePresence.GetRawPosition(),
                RideOnGroup = sceneObjectGroup,
                RideOnPart = part,
                TeleportFlags = 0,
                Type = AvatarTransit.TransitType.OutboundCrossing,
                UserId = scenePresence.UUID,
            };

            return m_transitController.TryBeginTransit(args);
        }

        /// <summary>Tests only: sees every child agent update this region sends its neighbours.</summary>
        internal Action<AgentPosition, ScenePresence> OutgoingChildAgentUpdateForTest;

        public void SendOutChildAgentUpdates(AgentPosition cadu, ScenePresence presence)
        {
            OutgoingChildAgentUpdateForTest?.Invoke(cadu, presence);
            m_sceneGridService.SendChildAgentDataUpdate(cadu, presence);
        }

#endregion

#region Other Methods

        public List<FriendListItem> GetFriendList(string id)
        {
            UUID avatarID;
            if (!UUID.TryParse(id, out avatarID))
                return new List<FriendListItem>();

            return CommsManager.GetUserFriendList(avatarID);
        }

        public Dictionary<UUID, FriendRegionInfo> GetFriendRegionInfos(List<UUID> uuids)
        {
            return CommsManager.GetFriendRegionInfos(uuids);
        }

        public virtual void StoreAddFriendship(UUID ownerID, UUID friendID, uint perms)
        {
            m_sceneGridService.AddNewUserFriend(ownerID, friendID, perms);
        }

        public virtual void StoreRemoveFriendship(UUID ownerID, UUID ExfriendID)
        {
            m_sceneGridService.RemoveUserFriend(ownerID, ExfriendID);
        }

#endregion

        public void HandleObjectPermissionsUpdate(IClientAPI controller, UUID agentID, UUID sessionID, byte field, uint localId, uint mask, byte set)
        {
            // Check for spoofing..  since this is permissions we're talking about here!
            if ((controller.SessionId == sessionID) && (controller.AgentId == agentID))
            {
                // Tell the object to do permission update
                if (localId != 0)
                {
                    SceneObjectGroup group = GetGroupByPrim(localId);
                    if (group != null)
                    {
                        // group.UpdatePermissions() returns false if the update was blocked because the object was attached.
                        if (!group.UpdatePermissions(agentID, field, localId, mask, set))
                            controller.SendAlertMessage("To change an attachment's permissions, you must first drop it or detach it.");
                    }
                }
            }
        }

        /// <summary>
        /// Causes all clients to get a full object update on all of the objects in the scene.
        /// </summary>
        public void ForceClientUpdate()
        {
            List<EntityBase> EntityList = GetEntities();

            foreach (EntityBase ent in EntityList)
            {
                if (ent is SceneObjectGroup)
                {
                    ((SceneObjectGroup)ent).ScheduleGroupForFullUpdate(PrimUpdateFlags.ForcedFullUpdate);
                }
            }
        }

        public void Show(string[] showParams)
        {
            switch (showParams[0])
            {
                case "users":
                    m_log.Error("Current Region: " + RegionInfo.RegionName);
                    m_log.ErrorFormat("{0,-16}{1,-16}{2,-25}{3,-25}{4,-16}{5,-16}{6,-16}", "Firstname", "Lastname",
                                      "Agent ID", "Session ID", "Circuit", "IP", "World");

                    foreach (ScenePresence scenePresence in GetAvatars())
                    {
                        m_log.ErrorFormat("{0,-16}{1,-16}{2,-25}{3,-25}{4,-16},{5,-16}{6,-16}",
                                          scenePresence.Firstname,
                                          scenePresence.Lastname,
                                          scenePresence.UUID,
                                          scenePresence.ControllingClient.AgentId,
                                          "Unknown",
                                          "Unknown",
                                          RegionInfo.RegionName);
                    }

                    break;
            }
        }

#region Script Handling Methods

        /// <summary>
        /// Console command handler to send script command to script engine.
        /// </summary>
        /// <param name="args"></param>
        public void SendCommandToPlugins(string[] args)
        {
            m_eventManager.TriggerOnPluginConsole(args);
        }

        public LandData GetLandData(float x, float y)
        {
            ILandObject parcel = LandChannel.GetLandObject(x, y);
            if (parcel == null)
                return null;
            return parcel.landData;
        }

        public LandData GetLandData(uint x, uint y)
        {
            ILandObject parcel = LandChannel.GetLandObject((int)x, (int)y);
            if (parcel == null)
                return null;
            return parcel.landData;
        }

        public LandData GetLandDataByID(int localLandID)
        {
            ILandObject parcel = LandChannel.GetLandObject(localLandID);
            if (parcel == null)
                return null;
            return parcel.landData;
        }

        public RegionInfo RequestClosestRegion(string name)
        {
            return m_sceneGridService.RequestClosestRegion(name);
        }

#endregion

#region Script Engine

        private AvatarTransit.AvatarTransitController m_transitController;

        private bool ScriptDanger(SceneObjectPart part, Vector3 pos)
        {
            ILandObject parcel = LandChannel.GetLandObject(pos.X, pos.Y);
            if (part != null)
            {
                if (parcel != null)
                {
                    if ((parcel.landData.Flags & (uint)ParcelFlags.AllowOtherScripts) != 0)
                    {
                        return true;
                    }
                    else if ((parcel.landData.Flags & (uint)ParcelFlags.AllowGroupScripts) != 0)
                    {
                        if (part.OwnerID == parcel.landData.OwnerID
                            || (parcel.landData.IsGroupOwned && part.GroupID == parcel.landData.GroupID)
                            || Permissions.IsGod(part.OwnerID))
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
                        if (part.OwnerID == parcel.landData.OwnerID)
                        {
                            return true;
                        }
                        else
                        {
                            return false;
                        }
                    }
                }
                else
                {
                    // If the object is outside of this region, stop piping events to it.
                    // The only time parcel != null when an object is inside a region is when
                    // there is nothing behind the landchannel.  IE, no land plugin loaded.
                    return Util.IsValidRegionXY(pos);
                }
            }
            else
            {
                return false;
            }
        }

        public bool ScriptDanger(uint localID, Vector3 pos)
        {
            SceneObjectPart part = GetSceneObjectPart(localID);
            if (part != null)
            {
                return ScriptDanger(part, pos);
            }
            else
            {
                return false;
            }
        }

#endregion

#region SceneGraph wrapper methods

        /// <summary>
        ///
        /// </summary>
        /// <param name="localID"></param>
        /// <returns></returns>
        public UUID ConvertLocalIDToFullID(uint localID)
        {
            return m_sceneGraph.ConvertLocalIDToFullID(localID);
        }

        public void SwapRootAgentCount(bool becameChild)
        {
            m_sceneGraph.SwapRootChildAgent(becameChild);
        }

        public void SwapChildToRootAgent(UUID userId, uint oldLocalId, uint newLocalId)
        {
            Entities.SwapChildToRootAgent(userId, oldLocalId, newLocalId);
            m_sceneGraph.SwapRootChildAgent(false);
        }

        public void AddPhysicalObject()
        {
            m_sceneGraph.AddPhysicalObject();
        }

        public void RemovePhysicalObject()
        {
            m_sceneGraph.RemovePhysicalObject();
        }

        //The idea is to have a group of method that return a list of avatars meeting some requirement
        // ie it could be all m_scenePresences within a certain range of the calling prim/avatar.

        /// <summary>
        /// Return a list of all avatars in this region.
        /// This list is a new object, so it can be iterated over without locking.
        /// </summary>
        /// <returns></returns>
        public List<ScenePresence> GetAvatars()
        {
            return m_sceneGraph.GetAvatars();
        }

        /// <summary>The baked textures the agents now in this scene uploaded or were told of by the bake cache (docs/legacy-viewer-paths.md item 1).</summary>
        public readonly BakeUploads BakeUploads = new BakeUploads();

        /// <summary>Whether a texture may be sent over UDP (<c>RequestImage</c>): only a baked texture of this scene is.</summary>
        public bool IsServableBake(UUID textureID)
        {
            if (textureID == UUID.Zero)
                return false;

            // An ID an agent now here uploaded or was told by the bake cache, before its appearance reached the region.
            if (BakeUploads.Contains(textureID))
                return true;

            // Else an ID in a bake slot of the current appearance of any presence, root or child: read now, no cache to invalidate.
            return m_sceneGraph.AnyScenePresence(presence => WearsBake(presence, textureID));
        }

        private static bool WearsBake(ScenePresence presence, UUID textureID)
        {
            Primitive.TextureEntryFace[] faces = presence.Appearance?.Texture?.FaceTextures;
            if (faces == null)
                return false;

            foreach (byte slot in AvatarAppearance.BAKE_INDICES)
            {
                if (slot < faces.Length && faces[slot] != null && faces[slot].TextureID == textureID)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Return a list of all ScenePresences in this region.  This returns child agents as well as root agents.
        /// This list is a new object, so it can be iterated over without locking.
        /// </summary>
        /// <returns></returns>
        public List<ScenePresence> GetScenePresences()
        {
            return m_sceneGraph.GetScenePresences();
        }

        /// <summary>
        /// Request a filtered list of ScenePresences in this region.
        /// This list is a new object, so it can be iterated over without locking.
        /// </summary>
        /// <param name="filter"></param>
        /// <returns></returns>
        public List<ScenePresence> GetScenePresences(FilterAvatarList filter)
        {
            return m_sceneGraph.GetScenePresences(filter);
        }

        public ScenePresence GetScenePresence(string first, string last)
        {
            string name = first + " " + last;
            ScenePresence avatar = null;
            if (TryGetAvatarByName(name, out avatar))
                return avatar;

            return null;
        }

        /// <summary>
        /// Request a scene presence by UUID
        /// </summary>
        /// <param name="avatarID"></param>
        /// <returns></returns>
        public ScenePresence GetScenePresence(UUID avatarID)
        {
            return m_sceneGraph.GetScenePresence(avatarID);
        }

        public ScenePresence GetScenePresence(uint localId)
        {
            return m_sceneGraph.GetScenePresence(localId);
        }

        public override bool PresenceChildStatus(UUID avatarID)
        {
            ScenePresence cp = GetScenePresence(avatarID);

            return cp.IsChildAgent;
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="action"></param>
        public void ForEachScenePresence(Action<ScenePresence> action)
        {
            // We don't want to try to send messages if there are no avatars.
            if (m_scenePresences != null)
            {
                try
                {
                    List<ScenePresence> presenceList = GetScenePresences();
                    foreach (ScenePresence presence in presenceList)
                    {
                        action(presence);
                    }
                }
                catch (Exception e)
                {
                    m_log.Info("[BUG] in " + RegionInfo.RegionName + ": " + e.ToString());
                    m_log.Info("[BUG] Stack Trace: " + e.StackTrace);
                }
            }
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="action"></param>
        //        public void ForEachObject(Action<SceneObjectGroup> action)
        //        {
        //            List<SceneObjectGroup> presenceList;
        //
        //            lock (m_sceneObjects)
        //            {
        //                presenceList = new List<SceneObjectGroup>(m_sceneObjects.Values);
        //            }
        //
        //            foreach (SceneObjectGroup presence in presenceList)
        //            {
        //                action(presence);
        //            }
        //        }

        /// <summary>
        /// Get a named prim contained in this scene (will return the first
        /// found, if there are more than one prim with the same name)
        /// </summary>
        /// <param name="name"></param>
        /// <returns></returns>
        public SceneObjectPart GetSceneObjectPart(string name)
        {
            return m_sceneGraph.GetSceneObjectPart(name);
        }

        /// <summary>
        /// Get a prim via its local id
        /// </summary>
        /// <param name="localID"></param>
        /// <returns></returns>
        public SceneObjectPart GetSceneObjectPart(uint localID)
        {
            return m_sceneGraph.GetSceneObjectPart(localID);
        }

        /// <summary>
        /// Get a prim via its UUID
        /// </summary>
        /// <param name="fullID"></param>
        /// <returns></returns>
        public SceneObjectPart GetSceneObjectPart(UUID fullID)
        {
            return m_sceneGraph.GetPrimByFullId(fullID);
        }

        public bool TryGetAvatar(UUID avatarId, out ScenePresence avatar)
        {
            return m_sceneGraph.TryGetAvatar(avatarId, out avatar);
        }

        public bool TryGetAvatarByName(string avatarName, out ScenePresence avatar)
        {
            return m_sceneGraph.TryGetAvatarByName(avatarName, out avatar);
        }

        public override void ForEachClient(Action<IClientAPI> action)
        {
            m_sceneGraph.ForEachClient(action);
        }

        /// <summary>
        /// Every viewer circuit the region keeps: each presence's client and the parked client of a held avatar (ADR 0048 point 3). The UDP server's outgoing loop goes over these, so that a parked circuit still gets its
        /// acknowledgements, resends and pings and stays open; <see cref="ForEachClient"/> is the presences' own clients, for what is sent to "the avatar's client".
        /// </summary>
        public void ForEachClientCircuit(Action<IClientAPI> action)
        {
            m_sceneGraph.ForEachClientCircuit(action);
        }

        /// <summary>How many held avatars the region has room taken for (ADR 0048 point 2: at most <see cref="HeldRules.PerRegion"/>).</summary>
        internal int HeldSlotsInUse
        {
            get { return Volatile.Read(ref m_heldSlots); }
        }

        private int m_heldSlots;

        /// <summary>Takes one of the region's held slots, or returns false when all <see cref="HeldRules.PerRegion"/> are taken: the count and the taking are one step, so two rides at once cannot both take the last.</summary>
        internal bool TryReserveHeldSlot()
        {
            if (Interlocked.Increment(ref m_heldSlots) <= HeldRules.PerRegion)
                return true;
            Interlocked.Decrement(ref m_heldSlots);
            return false;
        }

        /// <summary>Tests only: the region's way out to the other regions, as the module loader would have set it.</summary>
        internal void SetInterregionCommsForTest(IInterregionCommsOut comms)
        {
            m_interregionCommsOut = comms;
        }

        /// <summary>
        /// Tests only: makes the presence a held rider entry brings to this region (ADR 0048 point 3) in place of the production path (<see cref="NewUserConnection"/> and <see cref="AddNewClient"/>), which needs the
        /// region's capabilities module. Given the entry and the region's stand-in for it, returns the presence it made (a child, in the scene), or null.
        /// </summary>
        internal Func<HeldRiderEntry, HeldClient, ScenePresence> HeldPresenceFactory;

        /// <summary>
        /// The held riders that came with the object <paramref name="group"/> (ADR 0048 point 3): each entry becomes a held avatar of this region, or is not taken, and the ones taken are put in
        /// <paramref name="carriage"/>'s <c>Taken</c> (the answer the sender reads). Called after the object is in the scene, whose <c>AvatarsToExpect</c> counts the entries: an entry that is not taken is counted down
        /// here, and the vehicle's scripts get <c>changed(CHANGED_REGION)</c> when it was the last one expected, as they do when the last rider is held.
        /// </summary>
        internal void TakeHeldRiders(SceneObjectGroup group, HeldRiderCarriage carriage)
        {
            int index = 0;
            foreach (HeldRiderEntry entry in carriage.Entries)
            {
                if (index++ >= HeldRules.PerRegion)
                    break;

                bool taken = false;
                try
                {
                    taken = TakeHeldRider(group, entry, out string capsPath);
                    if (taken && !String.IsNullOrEmpty(capsPath))
                        carriage.Paths[entry.AgentId] = capsPath;
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    m_log.WarnFormat("[CROSSING]: the held rider {0} of {1} was not taken in {2}: {3}", entry.AgentId, group.UUID, RegionInfo.RegionName, e.Message);
                }

                if (taken)
                    carriage.Taken.Add(entry.AgentId);
                else if (group.RidingAvatarArrivedFromOtherSim() == 0)
                    group.TriggerScriptChangedEvent(Changed.REGION);
            }
        }

        /// <summary>
        /// One held rider entry (ADR 0048 point 3, "What C does"): the avatar is made a root of this region on its seat, with the region's stand-in for a client, its attachments rezzed and the vehicle's scripts told,
        /// through the same acceptance a ride's child agent update goes through (the epoch, the region's rules for the avatar, the cap on held avatars). If the region already has a child presence of the viewer (it is a
        /// neighbour of the viewer's region) that presence is the one that is held and its circuit is parked; otherwise the presence is new, made with the entry's circuit data and the stand-in.
        /// </summary>
        private bool TakeHeldRider(SceneObjectGroup group, HeldRiderEntry entry, out string capsPath)
        {
            capsPath = null;
            // What is left of the 30 s now: the time the entry has been on its way here (its preparation, the object's own crossing and what this region did before it) is not left (ADR 0048 point 6).
            TimeSpan timeLeft = entry.Remaining();
            if (timeLeft <= TimeSpan.Zero || entry.State == null || entry.Circuit == null)
                return false;   // an entry with no time left is refused
            if (entry.State.SatOnPrim != entry.SeatPart || group.GetChildPart(entry.SeatPart) == null)
                return false;   // the seat is not on this object

            ScenePresence presence = GetScenePresence(entry.AgentId);
            bool made = false;
            if (presence != null && !presence.IsChildAgent)
            {
                m_log.WarnFormat("[CROSSING]: the held rider {0} was not taken in {1}: the avatar is a root here already", entry.AgentId, RegionInfo.RegionName);
                return false;
            }
            if (presence == null)
            {
                presence = MakePresenceForHeldRider(entry, group);
                if (presence == null)
                    return false;
                made = true;
            }

            ChildAgentUpdate2Response response = IncomingChildAgentDataUpdate2(entry.State, timeLeft, firstRegion: entry.FirstRegion);
            if (response == ChildAgentUpdate2Response.Ok && presence.IsHeld)
            {
                HeldClient standIn = presence.ControllingClient as HeldClient;
                if (standIn != null)
                {
                    foreach (GridInstantMessage im in entry.Messages)
                        standIn.SendInstantMessage(im);
                }
                // The path this region registered for the viewer: the entry's, or a child of the viewer's own that this region already had (it is a neighbour of the viewer's region). The sender tells the viewer's
                // earlier regions that one, so that a redirect names a path this region has.
                capsPath = presence.RegisteredCapsPath;
                return true;
            }

            m_log.InfoFormat("[CROSSING]: the held rider {0} was not taken in {1} ({2})", entry.AgentId, RegionInfo.RegionName, response);
            if (made)
                RemoveClient(entry.AgentId);   // a presence this entry made, with no viewer's circuit to keep
            else
                presence.RestoreForgottenPointer();   // the avatar is where its pointer said
            return false;
        }

        /// <summary>The child presence of a held rider's entry in a region that has none of the viewer: its circuit is registered as expected (<see cref="NewUserConnection"/>, as a teleport's destination does), its client is the region's stand-in, and the presence is made as the path a bot's is.</summary>
        private ScenePresence MakePresenceForHeldRider(HeldRiderEntry entry, SceneObjectGroup group)
        {
            AgentCircuitData circuit = entry.Circuit;
            circuit.child = true;
            circuit.Appearance = entry.State.Appearance;
            SceneObjectPart seat = group == null ? null : group.GetChildPart(entry.SeatPart);
            circuit.startpos = seat != null ? seat.AbsolutePosition : group != null ? group.AbsolutePosition : entry.State.Position;   // an avatar on foot (no vehicle) starts where it stands

            HeldClient standIn = new HeldClient(circuit, circuit.FirstName, circuit.LastName, this, circuit.startpos);
            Func<HeldRiderEntry, HeldClient, ScenePresence> factory = HeldPresenceFactory;
            if (factory != null)
                return factory(entry, standIn);

            if (!NewUserConnection(circuit, out string reason))
            {
                m_log.WarnFormat("[CROSSING]: the held rider {0} was not taken in {1}: {2}", entry.AgentId, RegionInfo.RegionName, reason);
                return null;
            }
            standIn.RefreshGroupMembership();   // this region's own groups service: the sender's word on the avatar's groups is never applied
            AddNewClient(standIn, false);
            return GetScenePresence(entry.AgentId);
        }

        /// <summary>
        /// An avatar on foot whose viewer is late crossed here alone (ADR 0048 point 12, <c>POST /agent2/&lt;agent id&gt;/&lt;region handle&gt;/held</c>): the entry is the held rider entry of point 3 without a vehicle. The avatar is made a
        /// held avatar of this region, standing, at the position and with the velocity it had, through the same acceptance a crossing's update goes through (the epoch, the region's rules for the avatar, the cap on held
        /// avatars). Returns whether it was taken; <paramref name="capsPath"/> is the capability path this region registered for the viewer when it is not the one in the entry (a child of the viewer's already here).
        /// A sender that is not a region the grid has registered near this one, an entry that names a seat or a vehicle, one with no time left, and an avatar that is a root here already are not taken.
        /// </summary>
        internal bool IncomingHeldAvatar(HeldRiderEntry entry, out string capsPath)
        {
            capsPath = null;
            AgentData state = entry?.State;
            if (state == null || entry.Circuit == null || state.AgentID != entry.AgentId || state.SatOnGroup != UUID.Zero || state.SatOnPrim != UUID.Zero)
                return false;
            if ((state.LocomotionFlags & AgentLocomotionFlags.Crossing) == 0 || state.AuthorityEpoch == 0 || state.AuthorityChain == 0)
                return false;   // a held avatar has an epoch: it is sent by a region of this minor, which numbers its crossings
            if (state.RegionHandle == RegionInfo.RegionHandle || !IsRegisteredNeighbour(state.RegionHandle))
                return false;
            TimeSpan timeLeft = entry.Remaining();
            if (timeLeft <= TimeSpan.Zero)
                return false;
            if (timeLeft > HeldRules.Timeout)
                timeLeft = HeldRules.Timeout;   // the sender's word on the time is never longer than the 30 s

            ScenePresence presence = GetScenePresence(entry.AgentId);
            bool made = false;
            if (presence != null && !presence.IsChildAgent)
            {
                m_log.WarnFormat("[CROSSING]: the held avatar {0} was not taken in {1}: it is a root here already", entry.AgentId, RegionInfo.RegionName);
                return false;
            }
            if (presence == null)
            {
                presence = MakePresenceForHeldRider(entry, null);
                if (presence == null)
                    return false;
                made = true;
            }

            ChildAgentUpdate2Response response = IncomingChildAgentDataUpdate2(state, timeLeft, standingEntry: true, firstRegion: entry.FirstRegion);
            if (response == ChildAgentUpdate2Response.Ok && presence.IsHeld)
            {
                HeldClient standIn = presence.ControllingClient as HeldClient;
                if (standIn != null)
                {
                    foreach (GridInstantMessage im in entry.Messages)
                        standIn.SendInstantMessage(im);
                }
                capsPath = presence.RegisteredCapsPath;
                return true;
            }

            m_log.InfoFormat("[CROSSING]: the held avatar {0} was not taken in {1} ({2})", entry.AgentId, RegionInfo.RegionName, response);
            if (made)
                RemoveClient(entry.AgentId);
            else
                presence.RestoreForgottenPointer();
            return false;
        }

        /// <summary>Tests only: replaces how an avatar on foot's entry is sent to the region it reached the border of.</summary>
        internal Func<SimpleRegionInfo, HeldRiderEntry, System.Threading.Tasks.Task<HeldAvatarReply>> HeldAvatarSender;

        /// <summary>The regions that have no route for an avatar on foot (a region of the previous minor: its answer to the probe has not the route's header), and until when they are not asked again (<see cref="Environment.TickCount64"/>): the same minute the chat relay leaves one alone.</summary>
        private readonly System.Collections.Concurrent.ConcurrentDictionary<ulong, long> m_noHeldAvatarRoute = new System.Collections.Concurrent.ConcurrentDictionary<ulong, long>();

        /// <summary>How long a region that has no route for an avatar on foot is not asked again.</summary>
        internal static readonly TimeSpan NoHeldAvatarRouteMemory = TimeSpan.FromSeconds(60);

        /// <summary>Whether the region <paramref name="handle"/> is known to be of the previous minor (it answered 404 or 405 to an avatar on foot's entry in the last minute): nothing is sent to it.</summary>
        internal bool HasNoHeldAvatarRoute(ulong handle)
        {
            return m_noHeldAvatarRoute.TryGetValue(handle, out long until) && Environment.TickCount64 < until;
        }

        /// <summary>
        /// Sends an avatar on foot's entry to <paramref name="target"/> (ADR 0048 point 12) and returns what it answered. A region that is known to have no such route is not called: the reply is a 404 with no call, so that a
        /// walker at the border of a region of the previous minor costs one request a minute, not one every heartbeat.
        /// </summary>
        internal async System.Threading.Tasks.Task<HeldAvatarReply> SendHeldAvatarAsync(SimpleRegionInfo target, HeldRiderEntry entry)
        {
            if (HasNoHeldAvatarRoute(target.RegionHandle))
                return new HeldAvatarReply { Status = 404, NoRoute = true, NothingSent = true };

            HeldAvatarReply reply = null;
            try
            {
                if (HeldAvatarSender != null)
                    reply = await HeldAvatarSender(target, entry).ConfigureAwait(false);
                else if (m_interregionCommsOut != null)
                    reply = await m_interregionCommsOut.SendHeldAvatar(target, entry).ConfigureAwait(false);
                else
                    reply = new HeldAvatarReply { NothingSent = true };   // no way to call a region: the entry never went out
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[CROSSING]: the held avatar {0} could not be sent to region {1} ({2})", entry.AgentId, target.RegionHandle, e.GetType().Name);
            }

            reply = reply ?? HeldAvatarReply.NoAnswer;
            if (reply.HasNoRoute)
                m_noHeldAvatarRoute[target.RegionHandle] = Environment.TickCount64 + (long)NoHeldAvatarRouteMemory.TotalMilliseconds;
            return reply;
        }

        /// <summary>The sender gave up on the vehicle's crossing and deleted the copy here: each held avatar that came with it is undone as a cancel of its own ride does (ADR 0048 point 3).</summary>
        internal void UndoHeldRidersOf(SceneObjectGroup group)
        {
            List<ScenePresence> held = new List<ScenePresence>();
            group.ForEachSittingAvatar(sp =>
            {
                if (sp.IsHeld)
                    held.Add(sp);
            });
            foreach (ScenePresence sp in held)
                sp.UndoHeldOfCancelledObject();
        }

        /// <summary>Gives back a slot <see cref="TryReserveHeldSlot"/> took.</summary>
        internal void ReleaseHeldSlot()
        {
            Interlocked.Decrement(ref m_heldSlots);
        }

        /// <summary>
        /// Whether a held avatar may arrive (its viewer's takeover): a resident banned from the estate or blacklisted while it was held does not arrive inside the estate (the review of A8 stage 1). The other checks of
        /// an entry (the region's limits) were made at the acceptance, which counted the held avatar already.
        /// </summary>
        internal bool HeldMayArrive(UUID agentId, out string reason)
        {
            reason = null;
            if (!m_strictAccessControl)
                return true;
            try
            {
                if (Permissions.IsGod(agentId))
                    return true;
            }
            catch (UserProfileException)
            {
                // the checks below need no profile
            }
            if (IsBlacklistedUser(agentId) || m_regInfo.EstateSettings.IsBanned(agentId))
            {
                reason = String.Format("You are banned from the region '{0}', so your viewer could not arrive there. Please log in to a different region.", RegionInfo.RegionName);
                return false;
            }
            return true;
        }

        /// <summary>
        /// Whether removing this presence ends its session at the user server (<c>logout_of_simulator</c>): a root with its viewer. Not a held avatar, whose session ends through ADR 0048 point 6, nor a child or a
        /// bot. A held avatar's session ends through ADR 0048 point 6 (its stand-in client has no session of a viewer to name), and its removal calling <c>logout_of_simulator</c> would end the session of whoever is logged in now.
        /// </summary>
        internal static bool RemovalLogsOff(ScenePresence avatar)
        {
            return avatar != null && !avatar.IsBot && !avatar.IsChildAgent && !avatar.IsHeld;
        }

        /// <summary>The session <c>logout_of_simulator</c> names for this presence's removal: the one of the viewer it is removed with; zero when there is none (the user server then ends the session it reads).</summary>
        internal static UUID SessionToLogOff(ScenePresence avatar)
        {
            IClientAPI viewer = avatar == null ? null : avatar.ControllingClient;
            return viewer == null ? UUID.Zero : viewer.SessionId;
        }

        public override bool TryGetClient(UUID avatarID, out IClientAPI client)
        {
            Connection.AvatarConnection conn = m_connectionManager.GetConnection(avatarID);
            if (conn != null)
            {
                client = conn.UdpCircuit;
                if (client != null)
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
                client = null;
                return false;
            }
        }

        public bool TryGetClient(System.Net.IPEndPoint remoteEndPoint, out IClientAPI client)
        {
            Connection.AvatarConnection conn = m_connectionManager.GetConnection(remoteEndPoint);
            if (conn != null)
            {
                client = conn.UdpCircuit;
                if (client != null)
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
                client = null;
                return false;
            }
        }

        /// <summary>
        /// Returns a list of the entities in the scene.  This is a new list so operations perform on the list itself
        /// will not affect the original list of objects in the scene.
        /// </summary>
        /// <returns></returns>
        public List<EntityBase> GetEntities()
        {
            return m_sceneGraph.GetEntities();
        }

#endregion

        public void RegionHandleRequest(IClientAPI client, UUID regionID)
        {
            RegionInfo info;
            if (regionID == RegionInfo.RegionID)
                info = RegionInfo;
            else
                info = CommsManager.GridService.RequestNeighbourInfo(regionID);

            if (info != null)
                client.SendRegionHandle(regionID, info.RegionHandle);
        }

        public void SetRootAgentScene(UUID agentID)
        {
            IInventoryTransferModule inv = RequestModuleInterface<IInventoryTransferModule>();
            if (inv == null)
                return;

            inv.SetRootAgentScene(agentID, this);

            EventManager.TriggerSetRootAgentScene(agentID, this);
        }

        /// <summary>
        /// This region still holds <paramref name="agentID"/> as its root after cancelling or rolling back a crossing out of it: the agent's location is stated again (<see cref="EventManager.OnRestateRootAgentScene"/>),
        /// because the region entered reported the agent there if it held it as a rider (ADR 0048). Nothing else does it: the region left may never have been made a child.
        /// </summary>
        public void RestateRootAgentScene(UUID agentID)
        {
            RequestModuleInterface<IInventoryTransferModule>()?.SetRootAgentScene(agentID, this);
            EventManager.TriggerRestateRootAgentScene(agentID, this);
        }

        /// <summary>This region no longer holds <paramref name="agentID"/> as its root and announces nothing (a held rider's hold undone): what recorded its location here forgets it.</summary>
        public void ForgetRootAgentScene(UUID agentID)
        {
            EventManager.TriggerForgetRootAgentScene(agentID, this);
        }

        public bool NeedSceneCacheClear(UUID agentID)
        {
            IInventoryTransferModule inv = RequestModuleInterface<IInventoryTransferModule>();
            if (inv == null)
                return true;

            return inv.NeedSceneCacheClear(agentID, this);
        }

        public void ObjectSaleInfo(IClientAPI client, UUID agentID, UUID sessionID, uint localID, byte saleType, int salePrice)
        {
            SceneObjectPart part = GetSceneObjectPart(localID);
            if (part == null || part.ParentGroup == null)
                return;

            if (part.ParentGroup.IsDeleted)
                return;

            if (client.AgentId != part.OwnerID)    // prevent spoofing/hacking
                return;

            SceneObjectGroup group = part.ParentGroup;
            part = group.RootPart;  // force the part to refer to the root part
            uint eperms = group.GetEffectivePermissions(true);

            // Check to make sure the sale type is valid. Since some viewers 
            // (including SL and IW3 viewers) don't have an Apply button, we can't
            // just outright reject the change, we need to allow it 
            // so that they can change the sale type, but we can warn them.
            switch (saleType)
            {
                case (byte)SaleType.Copy:
                    //make sure the person can actually copy and transfer this object
                    if ((eperms & (uint)PermissionMask.Copy) == 0)
                        client.SendAlertMessage("Warning: Cannot sell a copy of this object which is no-copy or has no-copy Contents.");
                    if ((eperms & (uint)PermissionMask.Transfer) == 0)
                        client.SendAlertMessage("Warning: Cannot transfer this object which is no-transfer or has no-transfer Contents.");
                    break;

                case (byte)SaleType.Original:
                    //make sure the person can actually transfer this object
                    if ((eperms & (uint)PermissionMask.Transfer) == 0)
                        client.SendAlertMessage("Warning: Cannot transfer this object which is no-transfer or has no-transfer Contents.");
                    break;
            }

            part.ObjectSaleType = saleType;
            part.SalePrice = salePrice;

            part.ParentGroup.HasGroupChanged = true;

            part.GetProperties(client);
        }

        /// <summary>
        /// Asks everything a sale must satisfy before anything is charged or handed over (handoff brief 117): the object's permissions for this kind of sale, the buyer's inventory, and, for
        /// contents, the permissions of each item. Changes nothing; the buyer is told why when the answer is false. <see cref="PerformObjectBuy"/> asks the same again as it delivers (nothing
        /// changes between the two but the clock, and the delivery's own failures are the economy's to reverse): the two lists are one list, keep them so.
        /// </summary>
        public bool CheckObjectBuy(IClientAPI remoteClient, uint localID, byte saleType)
        {
            SceneObjectPart part = GetSceneObjectPart(localID);
            if (part == null || part.ParentGroup == null)
                return false;

            SceneObjectGroup group = part.ParentGroup;
            switch (saleType)
            {
                case 1: // Sell as original (in-place sale)
                    if (remoteClient.AgentId == group.OwnerID)
                    {
                        remoteClient.SendAgentAlertMessage("You already own this item.", false);
                        return false;
                    }
                    if ((group.GetEffectivePermissions(true) & (uint)PermissionMask.Transfer) == 0)
                    {
                        remoteClient.SendAgentAlertMessage("This item (or something in the Contents of one of the prims) does not appear to be transferable.", false);
                        return false;
                    }
                    return true;

                case 2: // Sell a copy
                    if (CommsManager.UserService.GetUserDetails(remoteClient.AgentId) == null)
                    {
                        remoteClient.SendAgentAlertMessage("Cannot buy now. Your inventory is unavailable", false);
                        return false;
                    }
                    uint eperms = group.GetEffectivePermissions(true);
                    if ((eperms & (uint)PermissionMask.Copy) == 0)
                    {
                        remoteClient.SendAgentAlertMessage("This item doesn't appear to be copyable.", false);
                        return false;
                    }
                    if ((remoteClient.AgentId != group.OwnerID) && ((eperms & (uint)PermissionMask.Transfer) == 0))
                    {
                        remoteClient.SendAgentAlertMessage("This item doesn't appear to be transferable.", false);
                        return false;
                    }
                    return true;

                case 3: // Sell contents
                    foreach (UUID invID in part.Inventory.GetInventoryList())
                    {
                        TaskInventoryItem item = part.Inventory.GetInventoryItem(invID);
                        if (((item.CurrentPermissions & (uint)PermissionMask.Transfer) == 0) || ((item.CurrentPermissions & (uint)PermissionMask.Copy) == 0))
                        {
                            remoteClient.SendAgentAlertMessage("This item's inventory doesn't appear to be copyable and transferable.", false);
                            return false;
                        }
                    }
                    return true;
            }

            return true;
        }

        /// <summary>How a bought original's owner is changed (<see cref="ChangeLiveSOGOwner"/> when null); tests: an owner change that says true and changes nothing.</summary>
        internal Func<IClientAPI, SceneObjectPart, SceneObjectGroup, bool> LiveOwnerChange;

        public bool PerformObjectBuy(IClientAPI remoteClient, UUID categoryID,
                uint localID, byte saleType)
        {
            SceneObjectPart part = GetSceneObjectPart(localID);

            if (part == null)
                return false;

            if (part.ParentGroup == null)
                return false;

            SceneObjectGroup group = part.ParentGroup;

            switch (saleType)
            {
                case 1: // Sell as original (in-place sale)
                    if (! (LiveOwnerChange ?? ChangeLiveSOGOwner)(remoteClient, part, group))
                    {
                        return false;
                    }

                    // ChangeLiveSOGOwner says true whether or not the owner changed: a sale that did not hand the object over is not a delivery.
                    if (group.OwnerID != remoteClient.AgentId)
                        return false;

                    break;

                case 2: // Sell a copy
                    byte[] sceneObjectBytes = this.DoSerializeSingleGroup(group, SerializationFlags.None);// SceneObjectSerializer.ToOriginalXmlFormat(group, false);

                    CachedUserInfo userInfo =
                        CommsManager.UserService.GetUserDetails(remoteClient.AgentId);

                    if (userInfo != null)
                    {
                        uint eperms = group.GetEffectivePermissions(true);

                        if ((eperms & (uint)PermissionMask.Copy) == 0)
                        {
                            m_dialogModule.SendAlertToUser(remoteClient, "This item doesn't appear to be copyable.");
                            return false;
                        }

                        if ((remoteClient.AgentId != group.OwnerID) && ((eperms & (uint)PermissionMask.Transfer) == 0))
                        {
                            m_dialogModule.SendAlertToUser(remoteClient, "This item doesn't appear to be transferable.");
                            return false;
                        }

                        AssetBase asset = CreateAsset(
                            group.GetPartName(localID),
                            group.GetPartDescription(localID),
                            (sbyte)AssetType.Object,
                            sceneObjectBytes);

                        try
                        {
                            CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.InternalRequest());
                        }
                        catch (AssetServerException e)
                        {
                            m_log.ErrorFormat("[PURCHASE] Unable to create asset for sale of object copy: {0}", e);
                            m_dialogModule.SendAlertToUser(remoteClient, "Internal asset system error.");
                            return false;
                        }

                        InventoryItemBase item = new InventoryItemBase();
                        item.CreatorId = part.CreatorID.ToString();

                        item.ID = UUID.Random();
                        item.Owner = remoteClient.AgentId;
                        item.GroupID = remoteClient.ActiveGroupId;
                        item.AssetID = asset.FullID;
                        item.Description = asset.Description;
                        item.Name = asset.Name;
                        item.AssetType = asset.Type;
                        item.InvType = (int)InventoryType.Object;
                        item.Folder = categoryID;

                        ItemPermissionBlock newPerms = group.GetNewItemPermissions(remoteClient.AgentId);
                        newPerms.ApplyToOther(item);

                        item.CreationDate = Util.UnixTimeSinceEpoch();

                        // The buyer is charged before this method runs (AvatarCurrency, handoff brief 117) and refunded when it answers false:
                        // an item the store did not complete is refused here, the buyer is told, and the payment goes back.
                        if (!InventoryWriteGuard.Run(remoteClient, "Storing the item bought as " + item.ID, () => userInfo.AddItem(item)))
                            return false;

                        // The item is stored: that is the delivery. The viewer's notice of it must not undo it (an exception here would refund a buyer who now has the item).
                        try
                        {
                            remoteClient.SendInventoryItemCreateUpdate(item, 0);
                        }
                        catch (Exception e)
                        {
                            m_log.WarnFormat("[PURCHASE] The viewer was not told of the item {0} it bought, which is stored: {1}", item.ID, e.GetType().Name);
                        }
                    }
                    else
                    {
                        m_dialogModule.SendAlertToUser(remoteClient, "Cannot buy now. Your inventory is unavailable");
                        return false;
                    }
                    break;

                case 3: // Sell contents
                    List<UUID> invList = part.Inventory.GetInventoryList();

                    bool okToSell = true;

                    foreach (UUID invID in invList)
                    {
                        TaskInventoryItem item = part.Inventory.GetInventoryItem(invID);
                        if (((item.CurrentPermissions & (uint)PermissionMask.Transfer) == 0) || ((item.CurrentPermissions & (uint)PermissionMask.Copy) == 0))
                        {
                            okToSell = false;
                            break;
                        }
                    }

                    if (!okToSell)
                    {
                        m_dialogModule.SendAlertToUser(
                            remoteClient, "This item's inventory doesn't appear to be copyable and transferable.");
                        return false;
                    }

                    // AvatarCurrency refunds the buyer when this returns false: contents that could not be delivered (the store did not
                    // complete the write, or the folder was refused) are not sold.
                    if (invList.Count > 0
                        && MoveTaskInventoryItems(remoteClient.AgentId, part.Name, part, invList) == UUID.Zero)
                    {
                        remoteClient.SendAgentAlertMessage("Purchase failed. The contents could not be delivered to your inventory.", false);
                        return false;
                    }
                    break;
            }

            return true;
        }

        /// <summary>
        /// Changes the ownership of a SOG that is currently live and in the scene
        /// </summary>
        /// <param name="newOwner">The controlling client for the new user taking ownership</param>
        /// <param name="part">The root part of the group</param>
        /// <param name="group">The SOG</param>
        /// <returns>Whether the operation succeeded or failed </returns>
        public bool ChangeLiveSOGOwner(IClientAPI newOwner, SceneObjectPart part, SceneObjectGroup group)
        {
            uint effectivePerms = group.GetEffectivePermissions(true);

            if (newOwner.AgentId == group.OwnerID)
            {
                m_dialogModule.SendAlertToUser(newOwner, "You already own this item.");
                return false;
            }
            if ((effectivePerms & (uint)PermissionMask.Transfer) == 0)
            {
                m_dialogModule.SendAlertToUser(newOwner, "This item (or something in the Contents of one of the prims) does not appear to be transferable.");
                return false;
            }

            group.ChangeOwner(newOwner);
            return true;
        }

        public void CleanTempObjects()
        {
            List<EntityBase> objs = GetEntities();

            foreach (EntityBase obj in objs)
            {
                if (obj is SceneObjectGroup)
                {
                    SceneObjectGroup grp = (SceneObjectGroup)obj;

                    if (!(grp.IsDeleted || grp.InTransit))
                    {
                        if ((grp.RootPart.Flags & PrimFlags.TemporaryOnRez) != 0 && !grp.HasSittingAvatars)
                        {
                            if (grp.RootPart.Expires <= DateTime.Now)
                                DeleteSceneObject(grp, false);
                        }
                    }
                }
            }
        }

        public void DeleteFromStorage(UUID uuid)
        {
            m_storageManager.DataStore.RemoveObject(uuid, m_regInfo.RegionID);
        }


        public Scene ConsoleScene()
        {
            if (MainConsole.Instance == null)
                return null;
            if (MainConsole.Instance.ConsoleScene is Scene)
                return (Scene)MainConsole.Instance.ConsoleScene;
            return null;
        }

        private class UpdateCounts
        {
            public uint Terse;
            public uint Full;
            public ulong WeightedTotal;

            public SceneObjectGroup Group;

            public static UpdateCounts operator -(UpdateCounts lhs, UpdateCounts rhs)
            {
                return new UpdateCounts
                {
                    Group = lhs.Group,
                    Terse = lhs.Terse - rhs.Terse,
                    Full = lhs.Full - rhs.Full,
                    WeightedTotal = lhs.WeightedTotal - rhs.WeightedTotal
                };
            }
        }

        public string GetTopUpdatesOutput(string[] showParams)
        {
            Dictionary<SceneObjectPart, UpdateCounts> firstPassUpdateCounts = new Dictionary<SceneObjectPart, UpdateCounts>();
            ExtractUpdateCounts(firstPassUpdateCounts);

            StringBuilder output = new StringBuilder();

            Dictionary<SceneObjectGroup, UpdateCounts> groupCounts1 = new Dictionary<SceneObjectGroup, UpdateCounts>();
            GatherGroupAndWeightedCounts(firstPassUpdateCounts, groupCounts1);

            if (showParams[1] == "total")
            {
                //we have the data we need
                List<UpdateCounts> updList = new List<UpdateCounts>(groupCounts1.Values);
                groupCounts1 = null;

                //sort by weighted total
                updList.Sort(UpdateCountsWeightedComparison());

                OutputUpdateCounts(output, updList);

                return output.ToString();
            }
            else
            {
                //wait 5 seconds and gather counts again
                System.Threading.Thread.Sleep(5000);

                Dictionary<SceneObjectPart, UpdateCounts> secondPassUpdateCounts = new Dictionary<SceneObjectPart, UpdateCounts>();
                ExtractUpdateCounts(secondPassUpdateCounts);

                Dictionary<SceneObjectGroup, UpdateCounts> groupCounts2 = new Dictionary<SceneObjectGroup, UpdateCounts>();
                GatherGroupAndWeightedCounts(secondPassUpdateCounts, groupCounts2);

                List<UpdateCounts> updList = new List<UpdateCounts>();

                //compare the counts and form a new list
                foreach (var gc1kvp in groupCounts1)
                {
                    UpdateCounts secondCount;
                    if (groupCounts2.TryGetValue(gc1kvp.Key, out secondCount))
                    {
                        updList.Add(secondCount - gc1kvp.Value);
                    }
                }

                //sort by weighted total
                updList.Sort(UpdateCountsWeightedComparison());

                OutputUpdateCounts(output, updList);

                return output.ToString();
            }
        }

        private static void OutputUpdateCounts(StringBuilder output, List<UpdateCounts> updList)
        {
            output.AppendLine("********** GROUP UPDATE COUNTS (TOP 10 BY WEIGHT) **********");
            output.AppendFormat("{0,-24} {1,-30} {2,10} {3,9} {4,9}\n", new object[] { "Name", "Location", "WeightedTot", "Terse", "Full" });

            int counter = 0;
            foreach (var upd in updList)
            {
                output.AppendFormat("{0,-24} {1,-30} {2,10} {3,9} {4,9}\n", new object[] { upd.Group.Name, upd.Group.AbsolutePosition, upd.WeightedTotal, upd.Terse, upd.Full });
                if (++counter == 10) break;
            }
        }

        private static Comparison<UpdateCounts> UpdateCountsWeightedComparison()
        {
            //sorts desc
            return (UpdateCounts lhs, UpdateCounts rhs) =>
            {
                if (lhs == rhs) return 0;
                if (lhs.WeightedTotal == rhs.WeightedTotal) return 0;
                if (lhs.WeightedTotal < rhs.WeightedTotal) return 1;

                return -1;
            };
        }

        private static void GatherGroupAndWeightedCounts(Dictionary<SceneObjectPart, UpdateCounts> firstPassUpdateCounts, Dictionary<SceneObjectGroup, UpdateCounts> groupCounts)
        {
            foreach (var countKvp in firstPassUpdateCounts)
            {
                UpdateCounts outCount;
                if (!groupCounts.TryGetValue(countKvp.Key.ParentGroup, out outCount))
                {
                    outCount = new UpdateCounts { Group = countKvp.Key.ParentGroup };
                    groupCounts.Add(countKvp.Key.ParentGroup, outCount);
                }

                outCount.Terse += countKvp.Value.Terse;
                outCount.Full += countKvp.Value.Full;
                outCount.WeightedTotal += (countKvp.Value.Terse * 1) + (countKvp.Value.Full * 2);
            }
        }

        private void ExtractUpdateCounts(Dictionary<SceneObjectPart, UpdateCounts> updateCountDict)
        {
            var entList = SceneGraph.GetEntities();

            foreach (var ent in entList)
            {
                SceneObjectGroup group = ent as SceneObjectGroup;
                if (group != null)
                {
                    group.ForEachPart(
                        (part) =>
                        {
                            updateCountDict.Add(part, new UpdateCounts { Terse = (uint)part.TerseUpdateCounter, Full = (uint)part.FullUpdateCounter });
                        }
                        );
                }
            }
        }

        public bool IncomingWaitScenePresence(UUID agentId, int maxSpWait)
        {
            return this.WaitScenePresence(agentId, maxSpWait) != null;
        }

        internal void CrossWalkingOrFlyingAgentToNewRegion(ScenePresence scenePresence, ulong neighborHandle, SimpleRegionInfo neighborInfo, Vector3 positionInNewRegion)
        {
            AvatarTransit.TransitArguments args = new AvatarTransit.TransitArguments
            {
                DestinationRegion = neighborInfo,
                LocationInDestination = positionInNewRegion,
                RideOnGroup = null,
                RideOnPart = null,
                TeleportFlags = 0,
                Type = AvatarTransit.TransitType.OutboundCrossing,
                UserId = scenePresence.UUID,
            };

            m_transitController.TryBeginTransit(args).FireAndForget(); // Trigger the attempt to transit the agent to the other region, but report any exceptions in the log.
        }

        internal bool AvatarIsInTransit(UUID uuid)
        {
            return m_transitController?.AvatarIsInTransit(uuid) ?? false;
        }

        internal bool AvatarIsInTransitOnPrim(UUID uuid)
        {
            return m_transitController?.AvatarIsInTransitOnPrim(uuid) ?? false;
        }
    }
}
