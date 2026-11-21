using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Phlox.Glue;
using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.CoreModules.World.Permissions;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NSubstitute;
using NUnit.Framework;

using MCompilerFrontend = Halcyon.Phlox.Glue.CompilerFrontend;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llSetEnvironment</c> (docs/environment.md "llSetEnvironment"), run through the real compiler, VM, shim and LSLSystemAPI against a region with the real permissions module and the extended
    /// environment module: the constants have the wiki's values, the call compiles with its signature, the script's OWNER needs the rights the viewers ask a person for, what it sets is what
    /// <c>llGetEnvironment</c> then reads, a wrong rule list is a fixed phrase on the debug channel and a return value, a loop is throttled and does not flood the agents, and there is no delay.
    /// </summary>
    [TestFixture]
    public class EnvironmentSetFunctionTests
    {
        private Scene world;
        private MockScriptEngine engine;
        private ExtEnvironmentModule module;
        private ILandObject parcel;
        private LandData land;
        private IEstateModule estate;
        private Chat chat;
        private TestCommunicationsManager.TestProfiles profiles;
        private readonly List<int> delays = new List<int>();
        private long now;

        private readonly UUID parcelOwner = UUID.Random();
        private readonly UUID manager = UUID.Random();
        private readonly UUID stranger = UUID.Random();

        private sealed class Chat : IWorldComm
        {
            public readonly List<string> Debug = new List<string>();
            public void SetWorkArrivedDelegate(Halcyon.Region.Framework.Interfaces.WorkArrivedDelegate workArrived) { }
            public int Listen(uint LocalID, UUID itemID, UUID hostID, int channel, string name, UUID id, string msg) { return 0; }
            public void DeliverMessage(ChatTypeEnum type, int channel, string name, UUID id, string msg, UUID DestID)
            {
                if (channel == int.MaxValue)
                    Debug.Add(msg);
            }
            public bool HasMessages() { return false; }
            public IWorldCommListenerInfo GetNextMessage() { return null; }
            public void ListenControl(UUID itemID, int handle, int active) { }
            public void ListenRemove(UUID itemID, int handle) { }
            public void DeleteListener(UUID itemID) { }
            public object[] GetSerializationData(UUID itemID) { return null; }
            public void CreateFromData(uint localID, UUID itemID, UUID hostID, object[] data) { }
            public bool UUIDIsPrim(UUID id) { return false; }
        }

        private sealed class Errors : ILSLListener
        {
            public readonly List<string> Messages = new List<string>();
            public void Info(string message) { }
            public void Error(string message) { Messages.Add(message); }
            public bool HasErrors() { return Messages.Count > 0; }
            public void CompilationFinished() { }
        }

        [SetUp]
        public void Setup()
        {
            now = 9_000_000;
            var configSource = new ConfigSource();
            configSource.AddConfig("Phlox");
            world = SceneHelper.CreateFullScene(9268, 1000, 1000);
            profiles = ((TestCommunicationsManager)world.CommsManager).Profiles;
            ConfigSource startup = new ConfigSource();
            IConfig config = startup.AddConfig("Startup");
            config.Set("serverside_object_permissions", true);
            config.Set("allow_grid_gods", true);
            new PermissionsModule().Initialize(world, startup);
            profiles.Set(manager, 0);
            world.RegionInfo.EstateSettings.AddEstateManager(manager);

            land = new LandData { GlobalID = UUID.Random(), OwnerID = parcelOwner, LocalID = 3 };
            parcel = Substitute.For<ILandObject>();
            parcel.landData.Returns(land);
            ILandChannel channel = Substitute.For<ILandChannel>();
            channel.GetLandObject(Arg.Any<float>(), Arg.Any<float>()).Returns((ILandObject)null);
            channel.GetLandObject(128f, 128f).Returns(parcel);
            channel.GetLandObject(3).Returns(parcel);
            channel.AllParcels().Returns(new List<ILandObject> { parcel });
            world.LandChannel = channel;

            estate = Substitute.For<IEstateModule>();
            world.RegisterModuleInterface<IEstateModule>(estate);
            chat = new Chat();
            world.RegisterModuleInterface<IWorldComm>(chat);
            engine = new MockScriptEngine(world, configSource);
            module = new ExtEnvironmentModule { Clock = () => now };
            module.Initialize(new ConfigSource());
            module.AddRegion(world);
            delays.Clear();
        }

        [TearDown]
        public void Teardown()
        {
            SceneHelper.TearDownScene(world);
        }

        private SceneObjectPart Host(UUID owner)
        {
            SceneObjectPart sop = SceneUtil.RandomSOP("Root", 1);
            sop.OwnerID = owner;
            new SceneObjectGroup(sop);
            return sop;
        }

        private Interpreter Run(SceneObjectPart host, string source, UUID? item = null)
        {
            var errors = new Errors();
            CompiledScript script = new MCompilerFrontend(errors).Compile(source);
            Assert.That(script, Is.Not.Null, string.Join("; ", errors.Messages));

            var api = new LSLSystemAPI(engine, host, host.LocalId, item ?? UUID.Random());
            var shim = new SyscallShim(call => { });
            shim.SystemAPI = api;
            var interpreter = new Interpreter(script, shim);
            shim.Interpreter = interpreter;
            api.Script = interpreter;

            Pump(interpreter);
            EventInfo entry = interpreter.Script.FindEvent(interpreter.ScriptState.LSLState, (int)SupportedEventList.Events.STATE_ENTRY);
            interpreter.ScriptState.DoEvent(entry, new PostedEvent { EventType = SupportedEventList.Events.STATE_ENTRY, Args = new object[0] }, new object[0]);
            Pump(interpreter);
            return interpreter;
        }

        private void Pump(Interpreter interpreter)
        {
            int guard = 0;
            while (true)
            {
                RuntimeState.Status state = interpreter.ScriptState.RunState;
                if (state == RuntimeState.Status.Running)
                    interpreter.Tick();
                else if (state == RuntimeState.Status.Sleeping)
                {
                    delays.Add((int)(interpreter.ScriptState.NextWakeup - Halcyon.Framework.Util.GetLongTickCount()));
                    interpreter.ScriptState.RunState = RuntimeState.Status.Running;
                }
                else
                    break;
                Assert.That(++guard, Is.LessThan(5000000), "the script did not finish");
            }
        }

        private static EnvironmentState StateOf(ExtEnvironmentModule m)
        {
            return (EnvironmentState)typeof(ExtEnvironmentModule).GetField("m_state", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(m);
        }

        private void GiveTheParcelADay()
        {
            string body = OSDParser.SerializeLLSDXmlString(new OSDMap { ["environment"] = new OSDMap { ["day_cycle"] = DefaultEnvironments.DefaultDayCycle() } });
            ExtEnvironmentCaps caps = new ExtEnvironmentCaps(world, StateOf(module), module, parcelOwner);
            Assert.That(caps.Set(new NameValueCollection { ["parcelid"] = "3" }, body).Status, Is.EqualTo(200));
        }

        // ---- signature and constants

        [Test]
        public void TheConstantsHaveTheWikisValuesAndTheCallCompilesWithItsSignature()
        {
            Interpreter interpreter = Run(Host(manager), @"
integer a; integer b; integer c; integer d; integer e; integer f; integer g; integer h; integer i; integer j; integer k; integer l;
default { state_entry() {
  a = ENV_OK; b = ENV_NO_ENVIRONMENT; c = ENV_INVALID_RULE; d = ENV_VALIDATION_FAIL; e = ENV_THROTTLE; f = ENV_NO_PERMISSIONS;
  g = SKY_CLOUD_TEXTURE; h = SKY_MOON_TEXTURE; i = SKY_SUN_TEXTURE; j = SKY_BLUE; k = SKY_HAZE; l = WATER_NORMAL_TEXTURE;
} }");
            Assert.That(interpreter.ScriptState.Globals.Take(12), Is.EqualTo(new object[] { 1, -3, -5, -6, -8, -9, 19, 20, 21, 22, 23, 107 }));

            Assert.That(new MCompilerFrontend(new Errors()).Compile("default { state_entry() { integer i = llSetEnvironment(<-1,-1,0>, [SKY_GAMMA, 1.0]); } }"), Is.Not.Null, "it returns an integer");
            Assert.That(new MCompilerFrontend(new Errors()).Compile("default { state_entry() { list l = llSetEnvironment(<-1,-1,0>, []); } }"), Is.Null);
            Assert.That(new MCompilerFrontend(new Errors()).Compile("default { state_entry() { llSetEnvironment(1, []); } }"), Is.Null, "the position is a vector");
            Assert.That(new MCompilerFrontend(new Errors()).Compile("default { state_entry() { llSetEnvironment(<-1,-1,0>, 5); } }"), Is.Null, "the rules are a list");
        }

        // ---- what it does

        [Test]
        public void AnEstateManagersScriptSetsTheRegionsSkyAndWaterAndReadsThemBack()
        {
            Interpreter interpreter = Run(Host(manager), @"
integer gOk; list gGamma; list gFog; list gSun;
default { state_entry() {
  gOk = llSetEnvironment(<-1, -1, 0>, [SKY_GAMMA, 7.5, WATER_FOG, <0.5, 0.25, 0.125>, 3.0, 4.0, SKY_SUN, ZERO_ROTATION, 2.0, <1, 0.5, 0.25>]);
  gGamma = llGetEnvironment(<-1, -1, 0>, [SKY_GAMMA]);
  gFog = llGetEnvironment(<-1, -1, 0>, [WATER_FOG]);
  gSun = llGetEnvironment(<-1, -1, 0>, [SKY_SUN]);
} }");
            object[] g = interpreter.ScriptState.Globals;

            Assert.That(g[0], Is.EqualTo(1));
            Assert.That(((LSLList)g[1]).Data, Is.EqualTo(new object[] { 7.5f }));
            object[] fog = ((LSLList)g[2]).Data;
            Assert.That((Vector3)fog[0], Is.EqualTo(new Vector3(0.5f, 0.25f, 0.125f)));
            Assert.That(fog[1], Is.EqualTo(3f));
            Assert.That(fog[2], Is.EqualTo(4f));
            object[] sun = ((LSLList)g[3]).Data;
            Assert.That(sun[1], Is.EqualTo(2f), "the sun's scale");
            Assert.That((Vector3)sun[2], Is.EqualTo(new Vector3(1, 0.5f, 0.25f)));
        }

        [Test]
        public void AnEmptyListRemovesWhatTheScriptSet()
        {
            Interpreter interpreter = Run(Host(manager), @"
list gBefore; list gSet; list gAfter; integer gOk;
default { state_entry() {
  gBefore = llGetEnvironment(<-1, -1, 0>, [SKY_GAMMA]);
  llSetEnvironment(<-1, -1, 0>, [SKY_GAMMA, 7.5]);
  gSet = llGetEnvironment(<-1, -1, 0>, [SKY_GAMMA]);
  gOk = llSetEnvironment(<-1, -1, -1>, []);
  gAfter = llGetEnvironment(<-1, -1, 0>, [SKY_GAMMA]);
} }");
            object[] g = interpreter.ScriptState.Globals;

            Assert.That(((LSLList)g[1]).Data, Is.EqualTo(new object[] { 7.5f }));
            Assert.That(g[3], Is.EqualTo(1));
            Assert.That(((LSLList)g[2]).Data, Is.EqualTo(((LSLList)g[0]).Data));
        }

        [Test]
        public void ASetIsStoredWithTheRegionLikeAViewersAndSurvivesARestart()
        {
            Run(Host(manager), "default { state_entry() { llSetEnvironment(<-1, -1, 0>, [SKY_GAMMA, 7.5]); } }");

            module = new ExtEnvironmentModule { Clock = () => now };
            module.Initialize(new ConfigSource());
            module.AddRegion(world);   // the region restarts

            Assert.That(module.ReadEnvironment(new Vector3(-1, -1, 0), new[] { EnvironmentRule.SKY_GAMMA }, 0, out List<object> values, out _), Is.EqualTo(EnvironmentReadStatus.Ok));
            Assert.That(values, Is.EqualTo(new object[] { 7.5f }));
        }

        // ---- who

        [Test]
        public void AScriptOfSomeoneWhoMayNotChangeTheRegionGetsNoPermissionsAndNothingChanges()
        {
            Interpreter interpreter = Run(Host(stranger), @"
integer gOwnerOfParcel; list gGamma; list gBefore;
default { state_entry() {
  gBefore = llGetEnvironment(<-1, -1, 0>, [SKY_GAMMA]);
  gOwnerOfParcel = llSetEnvironment(<-1, -1, 0>, [SKY_GAMMA, 7.5]);
  gGamma = llGetEnvironment(<-1, -1, 0>, [SKY_GAMMA]);
} }");
            object[] g = interpreter.ScriptState.Globals;

            Assert.That(g[0], Is.EqualTo(-9));
            Assert.That(((LSLList)g[1]).Data, Is.EqualTo(((LSLList)g[2]).Data));
        }

        [Test]
        public void TheParcelOwnersScriptChangesItsParcelOnceItHasAnEnvironmentAndNotTheRegion()
        {
            Interpreter noDay = Run(Host(parcelOwner), "integer g; default { state_entry() { g = llSetEnvironment(<128, 128, 20>, [SKY_GAMMA, 7.5]); } }");
            Assert.That(noDay.ScriptState.Globals[0], Is.EqualTo(-3), "the parcel has no environment of its own: ENV_NO_ENVIRONMENT");

            GiveTheParcelADay();
            Interpreter withDay = Run(Host(parcelOwner), @"
integer gOk; integer gRegion; list gParcel; list gRegionGamma; list gBefore;
default { state_entry() {
  gBefore = llGetEnvironment(<-1, -1, 0>, [SKY_GAMMA]);
  gOk = llSetEnvironment(<128, 128, 20>, [SKY_GAMMA, 7.5]);
  gRegion = llSetEnvironment(<-1, -1, 0>, [SKY_GAMMA, 7.5]);
  gParcel = llGetEnvironment(<128, 128, 20>, [SKY_GAMMA]);
  gRegionGamma = llGetEnvironment(<-1, -1, 0>, [SKY_GAMMA]);
} }");
            object[] g = withDay.ScriptState.Globals;

            Assert.That(g[0], Is.EqualTo(1));
            Assert.That(g[1], Is.EqualTo(-9), "owning a parcel is not owning the region");
            Assert.That(((LSLList)g[2]).Data, Is.EqualTo(new object[] { 7.5f }));
            Assert.That(((LSLList)g[3]).Data, Is.EqualTo(((LSLList)g[4]).Data), "the region is as it was");
        }

        [Test]
        public void AnAttachmentActsForItsWearerWhoIsItsOwner()
        {
            SceneObjectPart worn = Host(manager);
            worn.Shape.State = 1;   // attached: the owner is the wearer

            Interpreter interpreter = Run(worn, "integer g; default { state_entry() { g = llSetEnvironment(<-1, -1, 0>, [SKY_GAMMA, 7.5]); } }");

            Assert.That(interpreter.ScriptState.Globals[0], Is.EqualTo(1));
        }

        [Test]
        public void AnAttachmentWornByAStrangerIsRefusedAndOneWornByTheParcelOwnerMayChangeTheParcelButNotTheRegion()
        {
            SceneObjectPart wornByStranger = Host(stranger);
            wornByStranger.Shape.State = 1;
            Assert.That(Run(wornByStranger, "integer g; default { state_entry() { g = llSetEnvironment(<-1, -1, 0>, [SKY_GAMMA, 7.5]); } }").ScriptState.Globals[0], Is.EqualTo(-9));

            GiveTheParcelADay();
            SceneObjectPart wornByOwner = Host(parcelOwner);
            wornByOwner.Shape.State = 1;
            Interpreter interpreter = Run(wornByOwner, "integer gParcel; integer gRegion; default { state_entry() { gParcel = llSetEnvironment(<128, 128, 20>, [SKY_GAMMA, 7.5]); gRegion = llSetEnvironment(<-1, -1, 0>, [SKY_GAMMA, 7.5]); } }");

            Assert.That(interpreter.ScriptState.Globals[0], Is.EqualTo(1));
            Assert.That(interpreter.ScriptState.Globals[1], Is.EqualTo(-9), "the wearer owns a parcel, not the region");
        }

        [Test]
        public void AParcelWithTheSwitchOffIsRefusedToItsOwnersScript()
        {
            GiveTheParcelADay();
            module.SetAllowParcelEnvironment(false);

            Interpreter interpreter = Run(Host(parcelOwner), "integer g; default { state_entry() { g = llSetEnvironment(<128, 128, 20>, [SKY_GAMMA, 7.5]); } }");

            Assert.That(interpreter.ScriptState.Globals[0], Is.EqualTo(-9));
        }

        // ---- wrong lists

        [Test]
        public void AWrongRuleListIsAReturnValueAndAFixedPhraseOnTheDebugChannelThatNeverEchoesIt()
        {
            Interpreter interpreter = Run(Host(manager), @"
integer gUnknown; integer gRange; integer gType; integer gShort; integer gTexture; integer gReadOnly;
default { state_entry() {
  gUnknown = llSetEnvironment(<-1, -1, 0>, [987654]);
  gRange = llSetEnvironment(<-1, -1, 0>, [SKY_GAMMA, 123456.789]);
  gType = llSetEnvironment(<-1, -1, 0>, [SKY_GAMMA, ""SECRET-TEXT-VALUE""]);
  gShort = llSetEnvironment(<-1, -1, 0>, [SKY_GLOW, 1.0]);
  gTexture = llSetEnvironment(<-1, -1, 0>, [SKY_CLOUD_TEXTURE, ""SECRET-NO-SUCH-TEXTURE""]);
  gReadOnly = llSetEnvironment(<-1, -1, 0>, [SKY_TRACKS, 1.0, 2.0, 3.0]);
} }");
            object[] g = interpreter.ScriptState.Globals;

            Assert.That(g.Take(6), Is.EqualTo(new object[] { -5, -6, -5, -5, -6, -5 }));
            Assert.That(chat.Debug, Has.Count.EqualTo(6));
            Assert.That(chat.Debug, Has.All.StartWith("llSetEnvironment"));
            Assert.That(string.Join("|", chat.Debug), Does.Not.Contain("987654").And.Not.Contain("123456").And.Not.Contain("SECRET"));
        }

        [Test]
        public void ATextureIsNamedByAnItemOfTheScriptsOwnPrimOrByAKeyAndNothingElseIsAName()
        {
            SceneObjectPart host = Host(manager);
            UUID sky = UUID.Random();
            host.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "my-sky", Type = (int)AssetType.Texture, InvType = (int)InventoryType.Texture, AssetID = sky, OwnerID = manager, CreatorID = manager }, false, false);
            host.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "a-note", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, AssetID = UUID.Random(), OwnerID = manager, CreatorID = manager }, false, false);

            Interpreter interpreter = Run(host, @"
integer gName; integer gKey; integer gNotecard; list gClouds;
default { state_entry() {
  gName = llSetEnvironment(<-1, -1, 0>, [SKY_CLOUD_TEXTURE, ""my-sky""]);
  gClouds = llGetEnvironment(<-1, -1, 0>, [SKY_CLOUDS]);
  gKey = llSetEnvironment(<-1, -1, 0>, [SKY_MOON_TEXTURE, ""00000000-0000-0000-0000-0000000000aa""]);
  gNotecard = llSetEnvironment(<-1, -1, 0>, [SKY_SUN_TEXTURE, ""a-note""]);
} }");
            object[] g = interpreter.ScriptState.Globals;

            Assert.That(g[0], Is.EqualTo(1));
            Assert.That(g[1], Is.EqualTo(1), "a key is taken as it is");
            Assert.That(g[2], Is.EqualTo(-6), "the name of an item that is not a texture names nothing");
            Assert.That(((LSLList)g[3]).Data.Last(), Is.EqualTo(0), "the cloud texture is no longer the default");
        }

        // ---- delay and flood

        [Test]
        public void ThereIsNoDelay()
        {
            Run(Host(manager), "default { state_entry() { llSetEnvironment(<-1, -1, 0>, [SKY_GAMMA, 7.5]); llSetEnvironment(<-1, -1, 0>, [SKY_GAMMA, 6.5]); } }");

            Assert.That(delays, Is.Empty);
        }

        [Test]
        public void ALoopIsThrottledTheScriptGoesOnAndTheAgentsAreToldOnceAtTheStart()
        {
            estate.ClearReceivedCalls();

            Interpreter interpreter = Run(Host(manager), @"
integer gOk; integer gThrottled; integer gOther; integer gDone;
default { state_entry() {
  integer i;
  for (i = 0; i < 300; ++i)
  {
    integer r = llSetEnvironment(<-1, -1, -1>, [SKY_GAMMA, 1.0 + (i % 19)]);
    if (r == ENV_OK) ++gOk;
    else if (r == ENV_THROTTLE) ++gThrottled;
    else ++gOther;
  }
  gDone = 1;
} }");
            object[] g = interpreter.ScriptState.Globals;

            Assert.That(g[3], Is.EqualTo(1), "the script ran to the end");
            Assert.That((int)g[0], Is.EqualTo(10), "the burst of one script");
            Assert.That((int)g[1], Is.EqualTo(290));
            Assert.That((int)g[2], Is.Zero);
            module.FlushBroadcasts();
            Assert.That(estate.ReceivedCalls().Count(c => c.GetMethodInfo().Name == "sendRegionInfoPacketToAll"), Is.EqualTo(1), "the whole burst is one telling");
            Assert.That(chat.Debug, Is.Empty, "a throttled call is its return value and no noise");
        }
    }
}
