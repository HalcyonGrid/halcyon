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
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.Testing
{
    public class SceneHelper
    {
        /// <summary>
        /// Starts the scene's HTTP server on a port nothing else holds. The test projects run in parallel, so a port a test names is a
        /// collision waiting for another project that names the same one ("Address already in use"): this takes a free port from
        /// <see cref="TestPorts"/> and tries again with another when the bind loses a race. Read the port the server got from
        /// <c>((BaseHttpServer)scene.CommsManager.HttpServer).Port</c>.
        /// </summary>
        private static BaseHttpServer StartHttpServer()
        {
            Exception last = null;
            for (int attempt = 0; attempt < 20; attempt++)
            {
                // Not new IPAddress(2130706433): that long is in network order and reads 1.0.0.127 on a little-endian machine.
                BaseHttpServer server = new BaseHttpServer(TestPorts.Free(), System.Net.IPAddress.Loopback);
                try
                {
                    server.Start();
                    return server;
                }
                catch (System.Net.HttpListenerException e)
                {
                    last = e; // in use, or lost to another process between choosing the port and binding it
                    server.Stop();
                }
                catch (System.Net.Sockets.SocketException e)
                {
                    last = e;
                    server.Stop();
                }
            }

            throw new InvalidOperationException("The test scene's HTTP server could not bind a free port after 20 tries.", last);
        }

        /// <summary>
        /// A minimal scene. <paramref name="httpPort"/> is ignored: the scene's HTTP server takes a free port, see
        /// <see cref="StartHttpServer"/> (the parameter stays so that existing tests compile; do not read the port back from it).
        /// </summary>
        /// <summary>The body limit of a test scene's physics world; see <see cref="CreateFullScene(ushort, uint, uint, LibreMetaverse.UUID?, string, System.Action{Halcyon.Configuration.IConfigSource}, Halcyon.Region.Framework.Interfaces.IRegionDataStore, Halcyon.Framework.RegionInfo)"/>.</summary>
        public const int TestJoltBodies = 8192;

        /// <summary>The physics limits of a test world made directly (<c>new JoltWorld(...)</c>): <see cref="TestJoltBodies"/> bodies.</summary>
        public static Halcyon.Physics.JoltWorldLimits SmallJoltLimits()
        {
            return new Halcyon.Physics.JoltWorldLimits { MaxBodies = TestJoltBodies, MaxBodyPairs = TestJoltBodies, MaxContactConstraints = TestJoltBodies / 2 };
        }

        /// <summary>
        /// Gives <paramref name="config"/> the small <c>[Jolt]</c> limits of a test scene (<see cref="TestJoltBodies"/> bodies) unless it names its own, and returns it. Jolt's tables are sized for the limits
        /// and the binding keeps about 40 bytes per body of them after a world is disposed (ADR 0037 "Memory (H11)"): at the default of 131,072 bodies each of the thousands of test worlds of a run
        /// leaked 5.3 MB (Halcyon.Region.Tests reached 14 GB and Halcyon.Physics.Tests 7 GB; the CI runner was killed: brief 120 row B). A test that needs more sets <c>max_bodies</c> itself.
        /// </summary>
        public static Halcyon.Configuration.IConfigSource SmallJoltLimits(Halcyon.Configuration.IConfigSource config)
        {
            Halcyon.Configuration.IConfig jolt = config.Configs[Halcyon.Physics.JoltScene.CONFIG_SECTION] ?? config.AddConfig(Halcyon.Physics.JoltScene.CONFIG_SECTION);
            if (!jolt.Contains("max_bodies"))
                jolt.Set("max_bodies", TestJoltBodies.ToString());
            if (!jolt.Contains("max_body_pairs"))
                jolt.Set("max_body_pairs", TestJoltBodies.ToString());
            if (!jolt.Contains("max_contact_constraints"))
                jolt.Set("max_contact_constraints", (TestJoltBodies / 2).ToString());
            return config;
        }

        public static Scene CreateScene(ushort httpPort, uint xloc, uint yloc)
        {
            BaseHttpServer server = StartHttpServer();
            var commsManager = new Halcyon.Framework.Communications.CommunicationsManager(new Halcyon.Framework.NetworkServersInfo(), server,
                    CreateLocalAssetStore(), new LibraryRootFolder(".", "Library"));
            var gridSvc = new SceneCommunicationService(commsManager);
            var regionInfo =  new Halcyon.Framework.RegionInfo(xloc, yloc,
                    new System.Net.IPEndPoint(new System.Net.IPAddress(2130706433), 9001),
                    "127.0.0.1");

            var restComms = new RESTInterregionComms();
            gridSvc.UnitTest_SetCommsOut(restComms);
            Scene scene = new Scene(regionInfo, commsManager, gridSvc);

            restComms.Initialize_Unittest(scene);

            return scene;
        }

        private static readonly System.Lazy<double[,]> s_defaultTerrain = new System.Lazy<double[,]>(() => (double[,])new Halcyon.Region.Framework.Scenes.TerrainChannel().GetDoubles().Clone());

        /// <summary>
        /// A complete scene (scene graph, permissions, terrain, estate and region settings) on the
        /// null region store, with a Jolt physics scene, so object, terrain and archive code can run.
        /// Nothing is persisted. <paramref name="httpPort"/> is ignored, as in <see cref="CreateScene"/>.
        /// </summary>
        public static Scene CreateFullScene(ushort httpPort, uint xloc, uint yloc)
        {
            return CreateFullScene(httpPort, xloc, yloc, null, null);
        }

        /// <summary>
        /// As above, with the region's ID and name set (a test region has no ID otherwise, and two of them in one process would be one
        /// region to anything keyed by it, such as the region metrics).
        /// </summary>
        public static Scene CreateFullScene(ushort httpPort, uint xloc, uint yloc, LibreMetaverse.UUID? regionId, string regionName)
        {
            return CreateFullScene(httpPort, xloc, yloc, regionId, regionName, null);
        }

        /// <summary>
        /// As above, with <paramref name="configure"/> run on the scene's configuration before the scene reads it. With <paramref name="region"/> the scene is made for that
        /// region definition (one a test loaded from a region file) and not for one made here; its ID and name are changed only when <paramref name="regionId"/> and
        /// <paramref name="regionName"/> are given.
        /// </summary>
        public static Scene CreateFullScene(ushort httpPort, uint xloc, uint yloc, LibreMetaverse.UUID? regionId, string regionName,
            System.Action<Halcyon.Configuration.IConfigSource> configure, Halcyon.Region.Framework.Interfaces.IRegionDataStore store = null,
            Halcyon.Framework.RegionInfo region = null)
        {
            var config = new Halcyon.Configuration.ConfigSource();
            config.AddConfig("Startup");
            config.AddConfig("Network").Set("grid_send_key", "test");
            configure?.Invoke(config);
            SmallJoltLimits(config);

            BaseHttpServer server = StartHttpServer();
            var assetStore = CreateLocalAssetStore();
            // The mesher and others fetch the asset store from the registry, as the simulator registers it.
            Halcyon.Framework.ProviderRegistry.Instance.RegisterInterface<Halcyon.Framework.AssetStore>(assetStore);
            var commsManager = new TestCommunicationsManager(new Halcyon.Framework.NetworkServersInfo(), server,
                    assetStore, new LibraryRootFolder(".", "Library"));
            var gridSvc = new SceneCommunicationService(commsManager);
            var regionInfo = region ?? new Halcyon.Framework.RegionInfo(xloc, yloc,
                    new System.Net.IPEndPoint(new System.Net.IPAddress(2130706433), 9001),
                    "127.0.0.1");
            if (regionId.HasValue)
                regionInfo.RegionID = regionId.Value;
            if (regionName != null)
                regionInfo.RegionName = regionName;

            var restComms = new RESTInterregionComms();
            gridSvc.UnitTest_SetCommsOut(restComms);
            var storage = store != null ? new Halcyon.Region.Framework.StorageManager(store) : new Halcyon.Region.Framework.StorageManager("null", "", "");
            Scene scene = new Scene(regionInfo, commsManager, gridSvc, storage,
                    new Halcyon.Region.Framework.ModuleLoader(config), false, false, config);
            restComms.Initialize_Unittest(scene);

            scene.LandChannel = new NoParcelsLandChannel();
            // The null store has no terrain to load, so the scene generates the default one (a noise field of 65,536 cells: about 70 ms, on every test's scene).
            // That field is the same every time: generate it once for the process and give each scene its own copy, as LoadWorldMap would have made it (revision 1).
            if (store == null)
            {
                scene.Heightmap = new Halcyon.Region.Framework.Scenes.TerrainChannel((double[,])s_defaultTerrain.Value.Clone());
                scene.Heightmap.IncrementRevisionNumber();
            }
            else
            {
                scene.LoadWorldMap();
                // The store has no terrain to load; the simulator would generate a default one.
                if (scene.Heightmap == null) scene.Heightmap = new Halcyon.Region.Framework.Scenes.TerrainChannel();
            }
            var physics = new Halcyon.Physics.JoltScene();
            physics.Initialize(config, scene.RegionInfo.RegionID);
            scene.PhysicsScene = physics;
            scene.PhysicsScene.TerrainChannel = scene.Heightmap;
            scene.PhysicsScene.RegionSettings = scene.RegionInfo.RegionSettings;
            scene.PhysicsScene.SetStartupTerrain(scene.Heightmap.GetFloatsSerialized(), scene.Heightmap.RevisionNumber);
            scene.PhysicsScene.SetWaterLevel((float)regionInfo.RegionSettings.WaterHeight);
            return scene;
        }

        public static void TearDownScene(Scene scene)
        {
            ((BaseHttpServer)scene.CommsManager.HttpServer).Stop();

            // What a closed region stops (Scene.Close does these, after a half-second wait for kicked agents that a test has no use for): the statistics timer and the neighbour
            // heartbeat. Left running they keep the scene, its 512 KB terrain and its caches reachable for the rest of the process: about 0.9 MB for each of the thousands of scenes a
            // test run builds (brief 120 row B; ClosedSceneCollectabilityTests holds the same for a closed scene).
            scene.StatsReporter?.Measurements.Unregister();
            scene.StatsReporter?.Stop();
            scene.SurroundingRegions?.Close();

            // A Jolt scene runs two threads until it is disposed. Only a full scene has one
            // (a minimal scene has no scene graph to hold it).
            if (scene.SceneGraph != null && scene.PhysicsScene != null)
                scene.PhysicsScene.Dispose();
        }
    
        /// <summary>
        /// An asset store with no asset server behind it: Chattel's local storage in a
        /// throwaway directory. Real reads and writes, nothing shared between test runs. The directory is under
        /// <see cref="TestTemp"/>'s root, which is removed when the test process exits (one directory per call was
        /// left behind before, and 161,000 of them exhausted the inodes of /tmp).
        /// </summary>
        public static Halcyon.Framework.AssetStore CreateLocalAssetStore()
        {
            string directory = TestTemp.NewDirectory("assets");
            return new Halcyon.Framework.AssetStore(new Chattel.ChattelConfiguration(directory));
        }
    }
}
