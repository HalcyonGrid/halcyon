using Halcyon.Configuration;
using InWorldz.Testing;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.FrameworkTests;
using OpenSim.Region.ScriptEngine.Shared.ScriptBase;

using MCompilerFrontend = Halcyon.Phlox.Glue.CompilerFrontend;

namespace InWorldz.Phlox.Engine.Tests
{
    /// <summary>
    /// The god functions (HalcyonGrid/phlox#7, brief 23 item 4): llSetObjectPermMask, llSetInventoryPermMask and
    /// llGodLikeRezObject all pass one gate, the engine setting AllowGodFunctions (default off) and the owner's god level
    /// (<see cref="ScenePermissions.HasGodLevel"/>), and do nothing, silently, when either fails.
    /// </summary>
    /// <remarks>
    /// Not covered here: the enabled llGodLikeRezObject path (parse the asset id, rez through <c>Scene.RezObject</c>). It ends
    /// in chat and region modules the unit scene does not have (<c>ChatFromObject</c> needs IWorldComm), so it is tested with
    /// scripts that run in real regions: <c>GodRezObjectTests</c> in Halcyon.ViewerTests.
    /// </remarks>
    [TestFixture]
    public class GodFunctionsTests
    {
        private Scene world;
        private ConfigSource configSource;
        private MockScriptEngine engine;
        private bool isGod;

        [SetUp]
        public void Setup()
        {
            configSource = new ConfigSource();
            configSource.AddConfig("InWorldz.Phlox");
            world = SceneHelper.CreateFullScene(9203, 1000, 1000);
            engine = new MockScriptEngine(world, configSource);
            isGod = true;
            // the god level check, stood in for here; GodFunctionsGateTests runs the real permissions module
            world.Permissions.OnHasGodLevel += (user, confirmFresh, scene) => isGod;
        }

        [TearDown]
        public void Teardown()
        {
            SceneHelper.TearDownScene(world);
        }

        private void AllowGodFunctions(bool on)
        {
            configSource.Configs["InWorldz.Phlox"].Set("AllowGodFunctions", on);
        }

        private LSLSystemAPI PrimWithItem(out SceneObjectPart sop, out TaskInventoryItem item)
        {
            sop = SceneUtil.RandomSOP("Root", 1);
            world.AddNewSceneObject(new SceneObjectGroup(sop), false);
            sop.BaseMask = 0x7FFFFFFF;
            sop.OwnerMask = 0x7FFFFFFF;
            item = new TaskInventoryItem
            {
                ItemID = UUID.Random(),
                Name = "thing",
                AssetID = UUID.Random(),
                OwnerID = sop.OwnerID,
                InvType = (int)InventoryType.Object,
                BasePermissions = 0x7FFFFFFF,
                CurrentPermissions = 0x7FFFFFFF,
                GroupPermissions = 0x1,
                EveryonePermissions = 0x2,
                NextPermissions = 0x3,
            };
            sop.Inventory.AddInventoryItem(item, false, false);
            var api = new LSLSystemAPI(engine, sop, 0, UUID.Zero);
            // the error messages the functions shout end in ScriptSleep, which needs a running script behind the API
            var compiled = new MCompilerFrontend(new Collect(new System.Collections.Generic.List<string>())).Compile("default { state_entry() { } }");
            api.Script = new Halcyon.Phlox.VM.Interpreter(compiled, null);
            return api;
        }

        [Test]
        public void ByDefaultTheSettingIsOffAndNothingChanges()
        {
            var api = PrimWithItem(out var sop, out var item);

            api.llSetInventoryPermMask("thing", ScriptBaseClass.MASK_NEXT, 0x6);
            api.llSetObjectPermMask(ScriptBaseClass.MASK_OWNER, 0x1);

            Assert.That(item.NextPermissions, Is.EqualTo(0x3u));
            Assert.That(sop.OwnerMask, Is.EqualTo(0x7FFFFFFFu));
        }

        [Test]
        public void WithTheSettingOnAndAGodTheInventoryMaskChanges()
        {
            AllowGodFunctions(true);
            var api = PrimWithItem(out var sop, out var item);

            api.llSetInventoryPermMask("thing", ScriptBaseClass.MASK_BASE, 0x1000);
            api.llSetInventoryPermMask("thing", ScriptBaseClass.MASK_OWNER, 0x2000);
            api.llSetInventoryPermMask("thing", ScriptBaseClass.MASK_GROUP, 0x4);
            api.llSetInventoryPermMask("thing", ScriptBaseClass.MASK_EVERYONE, 0x5);
            api.llSetInventoryPermMask("thing", ScriptBaseClass.MASK_NEXT, 0x6);

            Assert.That(item.BasePermissions, Is.EqualTo(0x1000u));
            Assert.That(item.CurrentPermissions, Is.EqualTo(0x2000u));
            Assert.That(item.GroupPermissions, Is.EqualTo(0x4u));
            Assert.That(item.EveryonePermissions, Is.EqualTo(0x5u));
            Assert.That(item.NextPermissions, Is.EqualTo(0x6u));
            Assert.That(api.llGetInventoryPermMask("thing", ScriptBaseClass.MASK_NEXT), Is.EqualTo(6), "what llGetInventoryPermMask reads");
        }

        [Test]
        public void WithTheSettingOnButNotAGodNothingChanges()
        {
            AllowGodFunctions(true);
            isGod = false;
            var api = PrimWithItem(out var sop, out var item);

            api.llSetInventoryPermMask("thing", ScriptBaseClass.MASK_NEXT, 0x6);
            api.llSetObjectPermMask(ScriptBaseClass.MASK_OWNER, 0x1);

            Assert.That(item.NextPermissions, Is.EqualTo(0x3u));
            Assert.That(sop.OwnerMask, Is.EqualTo(0x7FFFFFFFu));
        }

        [Test]
        public void AnUnknownItemOrMaskChangesNothingAndDoesNotThrow()
        {
            AllowGodFunctions(true);
            var api = PrimWithItem(out _, out var item);

            Assert.DoesNotThrow(() => api.llSetInventoryPermMask("no such item", ScriptBaseClass.MASK_NEXT, 0x6));
            Assert.DoesNotThrow(() => api.llSetInventoryPermMask("thing", 99, 0x6));

            Assert.That(item.NextPermissions, Is.EqualTo(0x3u));
            Assert.That(item.BasePermissions, Is.EqualTo(0x7FFFFFFFu));
        }

        [Test]
        public void LlSetObjectPermMaskStillWorksBehindTheSameGate()
        {
            AllowGodFunctions(true);
            var api = PrimWithItem(out var sop, out _);

            api.llSetObjectPermMask(ScriptBaseClass.MASK_NEXT, 0x8);

            Assert.That(sop.NextOwnerMask, Is.EqualTo(0x8u));
        }

        [Test]
        public void LlGodLikeRezObjectDoesNothingWhenOffOrNotAGod()
        {
            var api = PrimWithItem(out var sop, out _);
            int before = world.SceneGraph.GetTotalObjectsCount();

            api.llGodLikeRezObject(UUID.Random().ToString(), new Vector3(1, 1, 1));
            AllowGodFunctions(true);
            isGod = false;
            api.llGodLikeRezObject(UUID.Random().ToString(), new Vector3(1, 1, 1));

            Assert.That(world.SceneGraph.GetTotalObjectsCount(), Is.EqualTo(before));
        }

        [Test]
        public void TheFunctionsCompile()
        {
            string source = "default { state_entry() { llSetInventoryPermMask(\"a\", MASK_NEXT, 0); llGodLikeRezObject((key)\"00000000-0000-0000-0000-000000000001\", <1,1,1>); llSetObjectPermMask(MASK_NEXT, 0); } }";
            var errors = new System.Collections.Generic.List<string>();
            Assert.That(new MCompilerFrontend(new Collect(errors)).Compile(source), Is.Not.Null, string.Join("; ", errors));
        }

        private sealed class Collect : Halcyon.Phlox.Types.ILSLListener
        {
            private readonly System.Collections.Generic.List<string> errors;
            public Collect(System.Collections.Generic.List<string> errors) { this.errors = errors; }
            public void Info(string message) { }
            public void Error(string message) { errors.Add(message); }
            public bool HasErrors() { return errors.Count > 0; }
            public void CompilationFinished() { }
        }
    }
}
