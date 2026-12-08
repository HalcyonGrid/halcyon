using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.MapNotices;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules.MapNotices
{
    /// <summary>
    /// What the module tests share (handoff brief 123 item M1): a region, a map service on a local port, a module started the way the simulator starts it, and the waits. The module's
    /// times are shortened after it reads its settings (the settings hold whole seconds): a debounce of 150 ms, a stop timeout of 500 ms.
    /// </summary>
    public abstract class MapNoticeFixture
    {
        protected const int DebounceMs = 150;

        protected MapServiceStandIn Service;
        protected RecordingDataStore Store;
        protected Scene Scene;
        protected MapNoticeShared Shared;
        protected readonly ConcurrentQueue<TimeSpan> RetryWaits = new ConcurrentQueue<TimeSpan>();
        protected readonly List<MapNoticeModule> Modules = new List<MapNoticeModule>();
        private readonly List<Scene> m_scenes = new List<Scene>();

        [SetUp]
        public void SetUpTheServiceAndTheRegion()
        {
            // NUnit uses one instance of the fixture for all its tests: nothing may be left over from the last.
            RetryWaits.Clear();
            Modules.Clear();
            m_scenes.Clear();
            Service = new MapServiceStandIn();
            Store = new RecordingDataStore();
            Scene = NewScene(Store);
            Shared = new MapNoticeShared
            {
                // A retry waits no time at all, and the wait it asked for is recorded.
                RetryDelay = (time, cancel) =>
                {
                    RetryWaits.Enqueue(time);
                    return Task.CompletedTask;
                },
            };
        }

        [TearDown]
        public void TearDownTheServiceAndTheRegions()
        {
            foreach (MapNoticeModule module in Modules)
            {
                try
                {
                    module.Close();
                }
                catch (Exception)
                {
                }
            }
            Service.Dispose();
            foreach (Scene scene in m_scenes)
                SceneHelper.TearDownScene(scene);
        }

        protected Scene NewScene(RecordingDataStore store = null)
        {
            Scene scene = SceneHelper.CreateFullScene(0, (uint)(1000 + m_scenes.Count), 1000, UUID.Random(), "Map Test " + m_scenes.Count, null, store ?? new RecordingDataStore());
            m_scenes.Add(scene);
            return scene;
        }

        protected static ConfigSource Config(string baseUrl, string key, params (string Key, string Value)[] more)
        {
            ConfigSource config = new ConfigSource();
            IConfig section = config.AddConfig("MapNotices");
            if (baseUrl != null)
                section.Set("base_url", baseUrl);
            if (key != null)
                section.Set("key", key);
            foreach ((string name, string value) in more)
                section.Set(name, value);
            return config;
        }

        /// <summary>A module for the scene as the simulator makes one (initialised, added, loaded), with the test's times and the test's shared state. The region is not yet online.</summary>
        protected MapNoticeModule Start(Scene scene, ConfigSource config = null, Action<MapNoticeSettings> times = null)
        {
            MapNoticeModule module = new MapNoticeModule { Shared = Shared };
            Modules.Add(module);
            module.Initialize(config ?? Config(Service.BaseUrl, MapServiceStandIn.Key));
            if (module.Settings != null)
            {
                module.Settings.Debounce = TimeSpan.FromMilliseconds(DebounceMs);
                module.Settings.StopTimeout = TimeSpan.FromMilliseconds(500);
                module.Settings.RulesRefresh = TimeSpan.FromMinutes(10);
                times?.Invoke(module.Settings);
            }
            module.AddRegion(scene);
            module.RegionLoaded(scene);
            return module;
        }

        /// <summary>The region comes online and its start notice has arrived.</summary>
        protected async Task<MapNoticeModule> StartOnline(Action<MapNoticeSettings> times = null)
        {
            MapNoticeModule module = Start(Scene, null, times);
            Scene.EventManager.TriggerRegionOnline();
            MapServiceStandIn.Seen[] seen = await Service.WaitForUpdates(1, Scene.RegionInfo.RegionID.Guid);
            Assert.That(seen, Has.Length.EqualTo(1), "the start notice");
            return module;
        }

        protected Guid RegionId { get { return Scene.RegionInfo.RegionID.Guid; } }

        /// <summary>Waits long enough for several debounce windows to pass with nothing sent.</summary>
        protected static Task Quiet()
        {
            return Task.Delay(DebounceMs * 5);
        }

        /// <summary>A prim a map shows (over a metre every way, not physical, not temporary), put in the region.</summary>
        protected static SceneObjectGroup AddPrim(Scene scene, float y = 100f)
        {
            SceneObjectPart root = new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), new Vector3(100f, y, 40f), Quaternion.Identity, Vector3.Zero, false) { Name = "map prim" };
            root.Scale = new Vector3(3f, 3f, 3f);
            SceneObjectGroup group = new SceneObjectGroup(root);
            scene.AddNewSceneObject(group, true);
            return group;
        }

        protected static string[] Changes(MapServiceStandIn.Seen update)
        {
            return update.Changes;
        }
    }
}
