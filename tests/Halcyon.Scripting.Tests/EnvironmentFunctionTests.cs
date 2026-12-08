using System.Collections.Generic;
using Halcyon.Configuration;
using Halcyon.Phlox.Glue;
using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

using MCompilerFrontend = Halcyon.Phlox.Glue.CompilerFrontend;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llGetEnvironment</c> (handoff brief 16 item 5), run through the real compiler, VM, shim and LSLSystemAPI against a region with the extended environment module: the constants exist with the
    /// wiki's values, the call compiles with its signature, and a script gets back the values of the rules in order with the types LSL gives them.
    /// </summary>
    [TestFixture]
    public class EnvironmentFunctionTests
    {
        private Scene world;
        private MockScriptEngine engine;

        [SetUp]
        public void Setup()
        {
            var configSource = new ConfigSource();
            configSource.AddConfig("Phlox");
            world = SceneHelper.CreateFullScene(9266, 1000, 1000);
            engine = new MockScriptEngine(world, configSource);
            var module = new ExtEnvironmentModule();
            module.Initialize(new ConfigSource());
            module.AddRegion(world);
        }

        [TearDown]
        public void Teardown()
        {
            SceneHelper.TearDownScene(world);
        }

        private sealed class Errors : ILSLListener
        {
            public readonly List<string> Messages = new List<string>();
            public void Info(string message) { }
            public void Error(string message) { Messages.Add(message); }
            public bool HasErrors() { return Messages.Count > 0; }
            public void CompilationFinished() { }
        }

        private Interpreter Run(string source)
        {
            var errors = new Errors();
            CompiledScript script = new MCompilerFrontend(errors).Compile(source);
            Assert.That(script, Is.Not.Null, string.Join("; ", errors.Messages));

            var sop = SceneUtil.RandomSOP("Root", 1);
            new SceneObjectGroup(sop);
            var api = new LSLSystemAPI(engine, sop, 0, UUID.Zero);
            var shim = new SyscallShim(call => { });
            shim.SystemAPI = api;
            var interpreter = new Interpreter(script, shim);
            shim.Interpreter = interpreter;
            api.Script = interpreter;

            while (interpreter.ScriptState.RunState == RuntimeState.Status.Running)
                interpreter.Tick();
            EventInfo entry = interpreter.Script.FindEvent(interpreter.ScriptState.LSLState, (int)SupportedEventList.Events.STATE_ENTRY);
            interpreter.ScriptState.DoEvent(entry, new PostedEvent { EventType = SupportedEventList.Events.STATE_ENTRY, Args = new object[0] }, new object[0]);
            int guard = 0;
            while (interpreter.ScriptState.RunState == RuntimeState.Status.Running)
            {
                interpreter.Tick();
                Assert.That(++guard, Is.LessThan(100000), "the script did not finish");
            }
            return interpreter;
        }

        [Test]
        public void TheConstantsHaveTheWikisValuesAndTheCallCompilesWithItsSignature()
        {
            var errors = new Errors();
            Interpreter interpreter = Run(@"
integer gSky; integer gDay; integer gWater; integer gTracks; list g;
default { state_entry() { gSky = SKY_SUN; gDay = ENVIRONMENT_DAYINFO; gWater = WATER_WAVE_DIRECTION; gTracks = SKY_TRACKS; g = llGetEnvironment(<-1, -1, 0>, []); } }");
            object[] globals = interpreter.ScriptState.Globals;

            Assert.That(globals[0], Is.EqualTo(14));
            Assert.That(globals[1], Is.EqualTo(200));
            Assert.That(globals[2], Is.EqualTo(106));
            Assert.That(globals[3], Is.EqualTo(15));
            Assert.That(new MCompilerFrontend(errors).Compile("default { state_entry() { integer i = llGetEnvironment(<-1,-1,0>, []); } }"), Is.Null, "it returns a list");
        }

        [Test]
        public void AScriptGetsTheRegionsSkyAndWaterValuesInTheOrderItAsked()
        {
            Interpreter interpreter = Run(@"
list gTracks; list gDay; list gWater; list gMixed; list gNone;
default
{
    state_entry()
    {
        gTracks = llGetEnvironment(<-1, -1, 0>, [SKY_TRACKS]);
        gDay = llGetEnvironment(<-1, -1, 0>, [ENVIRONMENT_DAYINFO]);
        gWater = llGetEnvironment(<-1, -1, 0>, [WATER_FOG]);
        gMixed = llGetEnvironment(<-1, -1, 20>, [SKY_GAMMA, WATER_FRESNEL, SKY_STAR_BRIGHTNESS]);
        gNone = llGetEnvironment(<-1, -1, 20>, []);
    }
}");
            object[] g = interpreter.ScriptState.Globals;

            Assert.That(((LSLList)g[0]).Data, Is.EqualTo(new object[] { 1000f, 2000f, 3000f }));
            object[] day = ((LSLList)g[1]).Data;
            Assert.That(day[0], Is.EqualTo(14400));
            Assert.That(day[1], Is.EqualTo(57600));
            Assert.That(day[2], Is.InstanceOf<float>());
            object[] water = ((LSLList)g[2]).Data;
            Assert.That(water.Length, Is.EqualTo(3));
            Assert.That(water[0], Is.InstanceOf<Vector3>());
            Assert.That(((LSLList)g[3]).Data.Length, Is.EqualTo(4), "gamma, two fresnel values, the stars");
            Assert.That(((LSLList)g[4]).Data, Is.Empty);
        }

        [Test]
        public void APositionWithNoParcelGivesAnEmptyList()
        {
            // The test region has no land module: a position (not -1, -1) finds no parcel. (An unknown rule shouts an error on the debug channel, which needs the chat module: EnvironmentValuesTests has the rule.)
            Interpreter interpreter = Run(@"
list gParcel;
default
{
    state_entry()
    {
        gParcel = llGetEnvironment(<128, 128, 20>, [SKY_GAMMA]);
    }
}");
            object[] g = interpreter.ScriptState.Globals;

            Assert.That(((LSLList)g[0]).Data, Is.Empty);
        }
        private sealed class FailingEnvironment : IExtEnvironment
        {
            public int ParcelEnvironmentVersion(UUID parcelId) { return -1; }
            public bool AllowParcelEnvironment { get { return true; } }
            public bool SetAllowParcelEnvironment(bool allow) { return true; }
            public EnvironmentReadStatus ReadEnvironment(Vector3 position, IReadOnlyList<int> rules, double epochSeconds, out List<object> values, out int badRule)
            {
                throw new System.InvalidOperationException("the scene went away");
            }
            public int SetEnvironment(UUID ownerId, UUID scriptId, Vector3 position, IReadOnlyList<object> rules, System.Func<string, UUID?> resolveTexture, out string reason)
            {
                throw new System.InvalidOperationException("the scene went away");
            }
            public string ExportRegionEnvironment() { return null; }
            public bool ImportRegionEnvironment(string llsdXml) { return false; }
            public bool ImportParcelEnvironment(UUID parcelId, int parcelLocalId, string llsdXml) { return false; }
            public bool ImportScriptOverrides(UUID parcelId, int parcelLocalId, IReadOnlyList<object> rules) { return false; }
            public int ReplaceEnvironment(UUID ownerId, UUID scriptId, Vector3 position, string environment, int trackNo, int dayLength, int dayOffset, System.Func<string, UUID?> findInObject, out string reason, out bool say) { reason = null; say = false; return -3; }
        }

        [Test]
        public void AnExceptionFromTheRegionSideIsAnEmptyListNotAScriptFault()
        {
            // The region's environment module goes away or fails (a removed region, a store that throws): the script gets an empty list, as it does for a position with no parcel.
            IExtEnvironment real = world.RequestModuleInterface<IExtEnvironment>();
            world.UnregisterModuleInterface(real);
            world.RegisterModuleInterface<IExtEnvironment>(new FailingEnvironment());

            Interpreter interpreter = Run(@"
list gGot; integer gAfter;
default { state_entry() { gGot = llGetEnvironment(<-1, -1, 0>, [SKY_GAMMA]); gAfter = 1; } }");
            object[] g = interpreter.ScriptState.Globals;

            Assert.That(((LSLList)g[0]).Data, Is.Empty);
            Assert.That(g[1], Is.EqualTo(1), "the script went on");
        }

        [Test]
        public void ARegionThatHasGoneAwayAnswersNoParcelForTheRegionsOwnEnvironmentToo()
        {
            ExtEnvironmentModule module = new ExtEnvironmentModule();
            module.Initialize(new ConfigSource());
            Scene other = SceneHelper.CreateFullScene(9267, 1000, 1000);
            try
            {
                module.AddRegion(other);
                module.RemoveRegion(other);

                Assert.That(module.ReadEnvironment(new Vector3(-1, -1, 0), new[] { EnvironmentRule.SKY_GAMMA }, 0, out List<object> values, out _), Is.EqualTo(EnvironmentReadStatus.NoParcel));
                Assert.That(values, Is.Empty);
            }
            finally
            {
                SceneHelper.TearDownScene(other);
            }
        }
    }
}
