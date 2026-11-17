using Halcyon.Configuration;
using InWorldz.Testing;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.Permissions;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.FrameworkTests;
using OpenSim.Region.ScriptEngine.Shared.ScriptBase;

using MCompilerFrontend = Halcyon.Phlox.Glue.CompilerFrontend;

namespace InWorldz.Phlox.Engine.Tests
{
    /// <summary>
    /// The gate of the god functions against the real permissions module (finding 1 of the review of bot outfits and the
    /// god functions): a script owner passes it only with a god level of 200 on a grid that has <c>allow_grid_gods</c>,
    /// whether or not permissions are bypassed (a bypassed module answers "yes" to every ordinary permission question,
    /// which is not a god level), and the level is read on every call.
    /// </summary>
    [TestFixture]
    public class GodFunctionsGateTests
    {
        private Scene world;
        private ConfigSource configSource;
        private MockScriptEngine engine;
        private TestCommunicationsManager.TestProfiles profiles;

        [SetUp]
        public void Setup()
        {
            configSource = new ConfigSource();
            configSource.AddConfig("Phlox").Set("AllowGodFunctions", true);
            world = SceneHelper.CreateFullScene(9204, 1000, 1000);
            engine = new MockScriptEngine(world, configSource);
            profiles = ((TestCommunicationsManager)world.CommsManager).Profiles;
        }

        [TearDown]
        public void Teardown()
        {
            SceneHelper.TearDownScene(world);
        }

        /// <summary>The real permissions module, as the simulator loads it, with the settings of <c>[Startup]</c> given.</summary>
        private void LoadPermissions(bool serverSideObjectPermissions, bool allowGridGods)
        {
            var startup = new ConfigSource();
            var config = startup.AddConfig("Startup");
            config.Set("serverside_object_permissions", serverSideObjectPermissions);
            config.Set("allow_grid_gods", allowGridGods);
            new PermissionsModule().Initialize(world, startup);
        }

        private LSLSystemAPI PrimOwnedByAccountWithGodLevel(int godLevel, out SceneObjectPart sop)
        {
            sop = SceneUtil.RandomSOP("Root", 1);
            world.AddNewSceneObject(new SceneObjectGroup(sop), false);
            sop.OwnerMask = 0x7FFFFFFF;
            profiles.Set(sop.OwnerID, godLevel);
            var api = new LSLSystemAPI(engine, sop, 0, UUID.Zero);
            var compiled = new MCompilerFrontend(new Collect()).Compile("default { state_entry() { } }");
            api.Script = new Halcyon.Phlox.VM.Interpreter(compiled, null);
            return api;
        }

        /// <summary>Does the god function go through? llSetObjectPermMask changes the prim's owner mask when it does.</summary>
        private static bool Passes(LSLSystemAPI api, SceneObjectPart sop)
        {
            sop.OwnerMask = 0x7FFFFFFF;
            api.llSetObjectPermMask(ScriptBaseClass.MASK_OWNER, 0x1);
            return sop.OwnerMask == 0x1u;
        }

        [Test]
        public void WithPermissionsBypassedAnOwnerWithoutAGodLevelIsRefused()
        {
            // the configuration that does not set serverside_object_permissions: the module bypasses every check
            LoadPermissions(serverSideObjectPermissions: false, allowGridGods: true);
            var api = PrimOwnedByAccountWithGodLevel(0, out var sop);

            Assert.That(Passes(api, sop), Is.False);
        }

        [Test]
        public void WithPermissionsBypassedAnOwnerWithAGodLevelIsAllowed()
        {
            LoadPermissions(serverSideObjectPermissions: false, allowGridGods: true);
            var api = PrimOwnedByAccountWithGodLevel(200, out var sop);

            Assert.That(Passes(api, sop), Is.True);
        }

        [Test]
        public void WithPermissionsBypassedAndNoAllowGridGodsEvenALevel255IsRefused()
        {
            LoadPermissions(serverSideObjectPermissions: false, allowGridGods: false);
            var api = PrimOwnedByAccountWithGodLevel(255, out var sop);

            Assert.That(Passes(api, sop), Is.False);
        }

        [Test]
        public void WithPermissionsEnforcedAnOwnerWithoutAGodLevelIsRefusedAndOneWithAGodLevelIsAllowed()
        {
            LoadPermissions(serverSideObjectPermissions: true, allowGridGods: true);
            var plain = PrimOwnedByAccountWithGodLevel(199, out var plainSop);
            var god = PrimOwnedByAccountWithGodLevel(200, out var godSop);

            Assert.That(Passes(plain, plainSop), Is.False, "199 is below the god level");
            Assert.That(Passes(god, godSop), Is.True);
        }

        [Test]
        public void WithPermissionsEnforcedAndNoAllowGridGodsEvenALevel255IsRefused()
        {
            LoadPermissions(serverSideObjectPermissions: true, allowGridGods: false);
            var api = PrimOwnedByAccountWithGodLevel(255, out var sop);

            Assert.That(Passes(api, sop), Is.False);
        }

        [Test]
        public void WithNoPermissionsModuleNobodyIsAGod()
        {
            // permissionmodules without DefaultPermissionsModule: the scene answers "yes" to everything it is asked,
            // which must not make a script owner a god
            var api = PrimOwnedByAccountWithGodLevel(255, out var sop);

            Assert.That(Passes(api, sop), Is.False);
        }

        [Test]
        public void WithTheSettingOffAGodIsRefusedWhateverThePermissionsSay()
        {
            configSource.Configs["Phlox"].Set("AllowGodFunctions", false);
            LoadPermissions(serverSideObjectPermissions: false, allowGridGods: true);
            var api = PrimOwnedByAccountWithGodLevel(255, out var sop);

            Assert.That(Passes(api, sop), Is.False);
        }

        [Test]
        public void TheLevelIsReadOnEveryCallSoARevokedGodStopsAtOnceEvenWhenTheRegionStillCachesTheOldProfile()
        {
            LoadPermissions(serverSideObjectPermissions: true, allowGridGods: true);
            var api = PrimOwnedByAccountWithGodLevel(200, out var sop);
            Assert.That(Passes(api, sop), Is.True, "while the account is a god");

            // the user server now says level 0; the region's cache of the profile (five minutes) still says 200
            profiles.ChangeInStorageOnly(sop.OwnerID, 0);

            Assert.That(Passes(api, sop), Is.False, "the first call after the level was taken away: the bound is the user server's own cache"
                + " ([UserServer] profile_cache_seconds, 0 by default), not the region's five minutes");
        }

        [Test]
        public void AGodLevelGrantedAfterTheRegionCachedAProfileIsSeenWhenTheCacheExpires()
        {
            // the other direction is the safe one: a grant is late by at most the region's cache (five minutes), never early
            LoadPermissions(serverSideObjectPermissions: true, allowGridGods: true);
            var api = PrimOwnedByAccountWithGodLevel(0, out var sop);
            Assert.That(Passes(api, sop), Is.False);

            profiles.ChangeInStorageOnly(sop.OwnerID, 200);

            Assert.That(Passes(api, sop), Is.False, "still the cached profile");
            profiles.Set(sop.OwnerID, 200); // the region's cache expired and reads the account again
            Assert.That(Passes(api, sop), Is.True);
        }

        [Test]
        public void AnOwnerWhoIsNotAGodNeverCostsAReadOfTheUserServer()
        {
            LoadPermissions(serverSideObjectPermissions: true, allowGridGods: true);
            var api = PrimOwnedByAccountWithGodLevel(0, out var sop);

            for (int i = 0; i < 20; i++)
                Passes(api, sop);

            Assert.That(profiles.Refreshes, Is.Zero, "a script loop of a non-god must not become a load on the user server");
        }

        [Test]
        public void ThePrimsOwnerOfTheMomentCounts()
        {
            // a prim handed to another account (a give, a sale) is judged by its new owner on the next call
            LoadPermissions(serverSideObjectPermissions: true, allowGridGods: true);
            var api = PrimOwnedByAccountWithGodLevel(200, out var sop);
            Assert.That(Passes(api, sop), Is.True);

            var newOwner = UUID.Random();
            profiles.Set(newOwner, 0);
            sop.OwnerID = newOwner;
            Assert.That(Passes(api, sop), Is.False, "the new owner is not a god");

            var godOwner = UUID.Random();
            profiles.Set(godOwner, 255);
            sop.OwnerID = godOwner;
            Assert.That(Passes(api, sop), Is.True, "and a god, given the prim, may use it");
        }

        [Test]
        public void AGroupDeededPrimIsRefusedEvenWhenTheGroupsIdLooksLikeAGod()
        {
            LoadPermissions(serverSideObjectPermissions: true, allowGridGods: true);
            var api = PrimOwnedByAccountWithGodLevel(200, out var sop);
            // a deeded prim is owned by its group; whatever profile that id might resolve to is not a person
            sop.GroupID = sop.OwnerID;
            int refreshes = profiles.Refreshes;

            Assert.That(Passes(api, sop), Is.False);
            Assert.That(profiles.Refreshes, Is.EqualTo(refreshes), "and no profile is looked up for a group");
        }

        // Start-up: the functions are made for a grid that enforces permissions. Refusing to start is the safer answer for a
        // bypassed one, because a log line is missed and the cost of the mistake is a grid whose permissions are cut by
        // scripts; it costs the operator one line of configuration (and bypassing is a development setting).

        private static ConfigSource Settings(bool allowGodFunctions)
        {
            var source = new ConfigSource();
            source.AddConfig("Phlox").Set("AllowGodFunctions", allowGodFunctions);
            return source;
        }

        [Test]
        public void TheSimulatorDoesNotStartWithGodFunctionsOnAndPermissionsBypassed()
        {
            string problem = EngineInterface.GodFunctionsConfigurationProblem(Settings(true), permissionsBypassed: true);

            Assert.That(problem, Is.Not.Null);
            Assert.That(problem, Does.Contain("AllowGodFunctions").And.Contain("serverside_object_permissions"));
        }

        [Test]
        public void GodFunctionsOnWithEnforcedPermissionsOrOffWithBypassedPermissionsStartAsBefore()
        {
            Assert.That(EngineInterface.GodFunctionsConfigurationProblem(Settings(true), permissionsBypassed: false), Is.Null);
            Assert.That(EngineInterface.GodFunctionsConfigurationProblem(Settings(false), permissionsBypassed: true), Is.Null);
            Assert.That(EngineInterface.GodFunctionsConfigurationProblem(new ConfigSource(), permissionsBypassed: true), Is.Null, "no section at all: off");
        }

        /// <summary>The engine's section was renamed [Phlox] (ADR 0039) with no alias: the old name is not read (ObsoleteSettings warns).</summary>
        [Test]
        public void TheOldSectionNameIsNotRead()
        {
            var source = new ConfigSource();
            source.AddConfig("InWorldz.Phlox").Set("AllowGodFunctions", true);

            Assert.That(EngineInterface.GodFunctionsConfigurationProblem(source, permissionsBypassed: true), Is.Null);
        }

        private sealed class Collect : Halcyon.Phlox.Types.ILSLListener
        {
            public void Info(string message) { }
            public void Error(string message) { }
            public bool HasErrors() { return false; }
            public void CompilationFinished() { }
        }
    }
}
