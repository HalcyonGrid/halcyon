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
    /// <c>llReplaceEnvironment</c> (docs/environment.md "llReplaceEnvironment", brief 123 item B4), run through the real compiler, VM, shim and LSLSystemAPI against a region with the real permissions module and the
    /// extended environment module: the call compiles with its signature, it puts a settings asset (a name in the script's own prim or a key the owner may name) on the region or a parcel as a viewer's change does,
    /// the script's OWNER needs the rights the viewers ask a person for, what <c>llSetEnvironment</c> layered survives, an environment can be removed, a wrong argument is a return value and a fixed phrase, and a loop is throttled.
    /// </summary>
    [TestFixture]
    public class LslReplaceEnvironmentTests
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


        // ---- assets and items

        private static OSDMap SkyWithGamma(double gamma)
        {
            OSDMap sky = DefaultEnvironments.ClearDaySky();
            sky["gamma"] = OSD.FromReal(gamma);
            return sky;
        }

        private UUID StoreAsset(OSDMap settings)
        {
            AssetBase asset = new AssetBase { FullID = UUID.Random(), Type = (sbyte)AssetType.Settings, Data = SettingsAsset.ToAssetBytes(settings) };
            world.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.InternalRequest());
            return asset.FullID;
        }

        /// <summary>A settings item in the host's own prim, made by <paramref name="creator"/> and held by <paramref name="owner"/>, no-transfer when asked.</summary>
        private UUID Item(SceneObjectPart host, string name, OSDMap settings, UUID creator, bool noTransfer = false, int type = (int)AssetType.Settings, int invType = (int)InventoryType.Settings)
        {
            UUID asset = StoreAsset(settings);
            uint all = (uint)(PermissionMask.Copy | PermissionMask.Modify | PermissionMask.Transfer | PermissionMask.Move);
            uint current = noTransfer ? all & ~(uint)PermissionMask.Transfer : all;
            host.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = name, Type = type, InvType = invType, AssetID = asset, OwnerID = host.OwnerID, CreatorID = creator, BasePermissions = all, CurrentPermissions = current, NextPermissions = all }, false, false);
            return asset;
        }

        private double RegionGamma()
        {
            module.ReadEnvironment(new Vector3(-1, -1, 0), new[] { EnvironmentRule.SKY_GAMMA }, 0, out List<object> values, out _);
            return (float)values[0];
        }

        private double ParcelGamma()
        {
            module.ReadEnvironment(new Vector3(128, 128, 0), new[] { EnvironmentRule.SKY_GAMMA }, 0, out List<object> values, out _);
            return (float)values[0];
        }

        // ---- signature

        [Test]
        public void TheCallCompilesWithItsSignature()
        {
            Assert.That(new MCompilerFrontend(new Errors()).Compile("default { state_entry() { integer i = llReplaceEnvironment(<-1,-1,-1>, \"sky\", -1, -1, -1); } }"), Is.Not.Null, "it returns an integer");
            Assert.That(new MCompilerFrontend(new Errors()).Compile("default { state_entry() { string s = llReplaceEnvironment(<-1,-1,-1>, \"sky\", -1, -1, -1); } }"), Is.Null);
            Assert.That(new MCompilerFrontend(new Errors()).Compile("default { state_entry() { llReplaceEnvironment(1, \"sky\", -1, -1, -1); } }"), Is.Null, "the position is a vector");
            Assert.That(new MCompilerFrontend(new Errors()).Compile("default { state_entry() { llReplaceEnvironment(<-1,-1,-1>, 5, -1, -1, -1); } }"), Is.Null, "the environment is a string");
            Assert.That(new MCompilerFrontend(new Errors()).Compile("default { state_entry() { llReplaceEnvironment(<-1,-1,-1>, \"sky\", -1, -1); } }"), Is.Null, "five arguments");
            Assert.That(new MCompilerFrontend(new Errors()).Compile("default { state_entry() { llReplaceEnvironment(<-1,-1,-1>, \"sky\", 1.5, -1, -1); } }"), Is.Null, "the track is an integer");
        }

        // ---- what it does

        [Test]
        public void AnEstateManagersScriptReplacesTheRegionsSkyWithAnItemOfItsPrimAndReadsItBack()
        {
            SceneObjectPart host = Host(manager);
            Item(host, "my sky", SkyWithGamma(3), manager);

            Interpreter interpreter = Run(host, @"
integer gOk; list gGamma;
default { state_entry() {
  gOk = llReplaceEnvironment(<-1, -1, -1>, ""my sky"", -1, -1, -1);
  gGamma = llGetEnvironment(<-1, -1, 0>, [SKY_GAMMA]);
} }");
            object[] g = interpreter.ScriptState.Globals;

            Assert.That(g[0], Is.EqualTo(1));
            Assert.That(((LSLList)g[1]).Data, Is.EqualTo(new object[] { 3f }));
        }

        [Test]
        public void TheSameAssetByItsKeyIsTheSameAsLongAsItIsAnItemOfThePrimTheOwnersRightToIt()
        {
            SceneObjectPart host = Host(manager);
            UUID asset = Item(host, "my sky", SkyWithGamma(3), manager);

            Interpreter interpreter = Run(host, "integer gOk; default { state_entry() { gOk = llReplaceEnvironment(<-1, -1, -1>, \"" + asset + "\", -1, -1, -1); } }");

            Assert.That(interpreter.ScriptState.Globals[0], Is.EqualTo(1));
            Assert.That(RegionGamma(), Is.EqualTo(3));
        }

        [Test]
        public void AnItemIsFoundByNameBeforeAKeyAndAnItemNamedLikeAKeyDoesNotMakeThatKeyTheItem()
        {
            SceneObjectPart host = Host(manager);
            UUID mine = Item(host, "00000000-0000-0000-0000-0000000000bb", SkyWithGamma(4), manager);
            UUID other = StoreAsset(SkyWithGamma(9));

            Interpreter interpreter = Run(host, "integer gA; integer gB; default { state_entry() { gA = llReplaceEnvironment(<-1, -1, -1>, \"00000000-0000-0000-0000-0000000000bb\", -1, -1, -1); gB = llReplaceEnvironment(<-1, -1, -1>, \"" + other + "\", -1, -1, -1); } }");

            Assert.That(interpreter.ScriptState.Globals[0], Is.EqualTo(1), "the name is the item");
            Assert.That(interpreter.ScriptState.Globals[1], Is.EqualTo(-3), "a key that is not an item of the prim and not in the owner's inventory names nothing the owner may use");
            Assert.That(RegionGamma(), Is.EqualTo(4));
        }

        [Test]
        public void AnAssetNobodyGaveTheOwnerAnItemForIsNotFoundAndTheAnswerDoesNotSayItExists()
        {
            UUID unrelated = StoreAsset(SkyWithGamma(9));

            Interpreter interpreter = Run(Host(manager), "integer gThere; integer gNot; default { state_entry() { gThere = llReplaceEnvironment(<-1, -1, -1>, \"" + unrelated + "\", -1, -1, -1); gNot = llReplaceEnvironment(<-1, -1, -1>, \"" + UUID.Random() + "\", -1, -1, -1); } }");

            Assert.That(interpreter.ScriptState.Globals[0], Is.EqualTo(-3));
            Assert.That(interpreter.ScriptState.Globals[1], Is.EqualTo(-3), "the same answer for an id that exists and one that does not");
            Assert.That(RegionGamma(), Is.EqualTo(1));
            Assert.That(chat.Debug, Has.Count.EqualTo(2));
            Assert.That(chat.Debug, Has.All.StartWith("llReplaceEnvironment"));
            Assert.That(string.Join("|", chat.Debug), Does.Not.Contain(unrelated.ToString()));
        }

        [Test]
        public void ANameThatIsNoItemAndNoKeyIsNotFoundAndIsNotEchoed()
        {
            Interpreter interpreter = Run(Host(manager), "integer g; default { state_entry() { g = llReplaceEnvironment(<-1, -1, -1>, \"SECRET-NO-SUCH-ITEM\", -1, -1, -1); } }");

            Assert.That(interpreter.ScriptState.Globals[0], Is.EqualTo(-3));
            Assert.That(chat.Debug, Has.Count.EqualTo(1));
            Assert.That(chat.Debug[0], Does.Not.Contain("SECRET"));
        }

        [Test]
        public void AnItemThatIsNotASettingsItemIsNotAnEnvironment()
        {
            SceneObjectPart host = Host(manager);
            Item(host, "a-note", SkyWithGamma(3), manager, type: (int)AssetType.Notecard, invType: (int)InventoryType.Notecard);

            Interpreter interpreter = Run(host, "integer g; default { state_entry() { g = llReplaceEnvironment(<-1, -1, -1>, \"a-note\", -1, -1, -1); } }");

            Assert.That(interpreter.ScriptState.Globals[0], Is.EqualTo(-3));
            Assert.That(RegionGamma(), Is.EqualTo(1));
        }

        [Test]
        public void ANoTransferSettingsItemSomeoneElseMadeIsNotShownToARegionFullOfPeopleButOneTheOwnerMadeIs()
        {
            SceneObjectPart host = Host(manager);
            Item(host, "theirs", SkyWithGamma(3), stranger, noTransfer: true);
            Item(host, "mine", SkyWithGamma(4), manager, noTransfer: true);

            Interpreter interpreter = Run(host, "integer gTheirs; integer gMine; default { state_entry() { gTheirs = llReplaceEnvironment(<-1, -1, -1>, \"theirs\", -1, -1, -1); gMine = llReplaceEnvironment(<-1, -1, -1>, \"mine\", -1, -1, -1); } }");

            Assert.That(interpreter.ScriptState.Globals[0], Is.EqualTo(-3));
            Assert.That(interpreter.ScriptState.Globals[1], Is.EqualTo(1));
            Assert.That(RegionGamma(), Is.EqualTo(4));
        }

        [Test]
        public void TheLengthAndTheOffsetAreSetAndMinusOneLeavesThem()
        {
            SceneObjectPart host = Host(manager);
            Item(host, "my sky", SkyWithGamma(3), manager);

            Interpreter interpreter = Run(host, @"
integer gOk; integer gLength; integer gOffset; integer gLength2; integer gOffset2; integer gUtc;
default { state_entry() {
  gOk = llReplaceEnvironment(<-1, -1, -1>, ""my sky"", -1, 21600, 3600);
  gLength = llGetRegionDayLength(); gOffset = llGetRegionDayOffset();
  llReplaceEnvironment(<-1, -1, -1>, ""my sky"", -1, -1, -1);
  gLength2 = llGetRegionDayLength(); gOffset2 = llGetRegionDayOffset();
  llReplaceEnvironment(<-1, -1, -1>, ""my sky"", -1, -1, 0);
  gUtc = llGetRegionDayOffset();
} }");
            object[] g = interpreter.ScriptState.Globals;

            Assert.That(g.Take(6), Is.EqualTo(new object[] { 1, 21600, 3600, 21600, 3600, 0 }));
        }

        [Test]
        public void WhatLlSetEnvironmentLayeredSurvivesAReplacementAndOnlyItsOwnEmptyListTakesItOff()
        {
            SceneObjectPart host = Host(manager);
            Item(host, "my sky", SkyWithGamma(3), manager);

            Interpreter interpreter = Run(host, @"
list gLayered; list gAfter; list gCleared;
default { state_entry() {
  llSetEnvironment(<-1, -1, -1>, [SKY_GAMMA, 7.5]);
  llReplaceEnvironment(<-1, -1, -1>, ""my sky"", -1, -1, -1);
  gLayered = llGetEnvironment(<-1, -1, 0>, [SKY_GAMMA]);
  llSetEnvironment(<-1, -1, -1>, []);
  gAfter = llGetEnvironment(<-1, -1, 0>, [SKY_GAMMA]);
} }");
            object[] g = interpreter.ScriptState.Globals;

            Assert.That(((LSLList)g[0]).Data, Is.EqualTo(new object[] { 7.5f }), "the override is still on the new sky");
            Assert.That(((LSLList)g[1]).Data, Is.EqualTo(new object[] { 3f }), "and the sky under it is the replacement");
        }

        [Test]
        public void ASkyOnTheWaterTrackAndAWaterOnASkyTrackAndATrackThatDoesNotExistAreValidationFailures()
        {
            SceneObjectPart host = Host(manager);
            Item(host, "my sky", SkyWithGamma(3), manager);
            Item(host, "my water", DefaultEnvironments.CalmWater(), manager);

            Interpreter interpreter = Run(host, @"
integer gSkyOnWater; integer gWaterOnSky; integer gHigh; integer gLow; integer gWater; integer gSky2;
default { state_entry() {
  gSkyOnWater = llReplaceEnvironment(<-1, -1, -1>, ""my sky"", 0, -1, -1);
  gWaterOnSky = llReplaceEnvironment(<-1, -1, -1>, ""my water"", 2, -1, -1);
  gHigh = llReplaceEnvironment(<-1, -1, -1>, ""my sky"", 5, -1, -1);
  gLow = llReplaceEnvironment(<-1, -1, -1>, ""my sky"", -2, -1, -1);
  gWater = llReplaceEnvironment(<-1, -1, -1>, ""my water"", 0, -1, -1);
  gSky2 = llReplaceEnvironment(<-1, -1, -1>, ""my sky"", 2, -1, -1);
} }");
            object[] g = interpreter.ScriptState.Globals;

            Assert.That(g.Take(6), Is.EqualTo(new object[] { -6, -6, -6, -6, 1, 1 }));
            Assert.That(chat.Debug, Has.Count.EqualTo(4));
            Assert.That(chat.Debug, Has.All.StartWith("llReplaceEnvironment"));
        }

        [Test]
        public void ALengthOrAnOffsetTheRegionCannotKeepIsAValidationFailureAndTheSkyIsNotPutOnEither()
        {
            SceneObjectPart host = Host(manager);
            Item(host, "my sky", SkyWithGamma(3), manager);

            Interpreter interpreter = Run(host, "integer gShort; integer gOffset; default { state_entry() { gShort = llReplaceEnvironment(<-1, -1, -1>, \"my sky\", -1, 100, -1); gOffset = llReplaceEnvironment(<-1, -1, -1>, \"my sky\", -1, -1, 90000); } }");

            Assert.That(interpreter.ScriptState.Globals[0], Is.EqualTo(-6));
            Assert.That(interpreter.ScriptState.Globals[1], Is.EqualTo(1), "an offset past a day is a time of day: 90000 is one o'clock, as 3600");
            Assert.That(RegionGamma(), Is.EqualTo(3));
        }

        // ---- removing

        [Test]
        public void AnEmptyStringAndTheNullKeyRemoveTheRegionsEnvironmentAndPutTheDefaultDayBack()
        {
            SceneObjectPart host = Host(manager);
            Item(host, "my sky", SkyWithGamma(3), manager);

            Interpreter interpreter = Run(host, @"
integer gOk; integer gOk2; list gAfter; list gAfter2;
default { state_entry() {
  llReplaceEnvironment(<-1, -1, -1>, ""my sky"", -1, 21600, 3600);
  gOk = llReplaceEnvironment(<-1, -1, -1>, """", -1, -1, -1);
  gAfter = llGetEnvironment(<-1, -1, 0>, [SKY_GAMMA]);
  llReplaceEnvironment(<-1, -1, -1>, ""my sky"", -1, -1, -1);
  gOk2 = llReplaceEnvironment(<-1, -1, -1>, NULL_KEY, -1, -1, -1);
  gAfter2 = llGetEnvironment(<-1, -1, 0>, [SKY_GAMMA]);
} }");
            object[] g = interpreter.ScriptState.Globals;

            Assert.That(g[0], Is.EqualTo(1));
            Assert.That(g[1], Is.EqualTo(1));
            Assert.That(((LSLList)g[2]).Data, Is.EqualTo(new object[] { 1f }));
            Assert.That(((LSLList)g[3]).Data, Is.EqualTo(new object[] { 1f }));
        }

        [Test]
        public void TheWaterAndTheGroundTrackCannotBeRemovedItIsNoPermissionsAndOneLineOnTheDebugChannel()
        {
            SceneObjectPart host = Host(manager);
            Item(host, "my sky", SkyWithGamma(3), manager);

            Interpreter interpreter = Run(host, @"
integer gWater; integer gGround; integer gSky; list gGamma;
default { state_entry() {
  llReplaceEnvironment(<-1, -1, -1>, ""my sky"", -1, -1, -1);
  gWater = llReplaceEnvironment(<-1, -1, -1>, """", 0, -1, -1);
  gGround = llReplaceEnvironment(<-1, -1, -1>, NULL_KEY, 1, -1, -1);
  gSky = llReplaceEnvironment(<-1, -1, -1>, """", 3, -1, -1);
  gGamma = llGetEnvironment(<-1, -1, 0>, [SKY_GAMMA]);
} }");
            object[] g = interpreter.ScriptState.Globals;

            Assert.That(g.Take(3), Is.EqualTo(new object[] { -9, -9, 1 }));
            Assert.That(((LSLList)g[3]).Data, Is.EqualTo(new object[] { 3f }), "the ground track is still the replacement");
            Assert.That(chat.Debug, Has.Count.EqualTo(2));
            Assert.That(chat.Debug, Has.All.StartWith("llReplaceEnvironment"));
        }

        [Test]
        public void AParcelOwnersScriptReplacesAndRemovesItsParcelsEnvironmentWithoutAnEnvironmentOfItsOwnFirst()
        {
            SceneObjectPart host = Host(parcelOwner);
            Item(host, "my sky", SkyWithGamma(3), parcelOwner);

            Interpreter interpreter = Run(host, @"
integer gOk; list gParcel; list gRegion; integer gRemoved; list gAfter;
default { state_entry() {
  gOk = llReplaceEnvironment(<128, 128, 20>, ""my sky"", -1, -1, -1);
  gParcel = llGetEnvironment(<128, 128, 20>, [SKY_GAMMA]);
  gRegion = llGetEnvironment(<-1, -1, 0>, [SKY_GAMMA]);
  gRemoved = llReplaceEnvironment(<128, 128, 20>, """", -1, -1, -1);
  gAfter = llGetEnvironment(<128, 128, 20>, [SKY_GAMMA]);
} }");
            object[] g = interpreter.ScriptState.Globals;

            Assert.That(g[0], Is.EqualTo(1));
            Assert.That(((LSLList)g[1]).Data, Is.EqualTo(new object[] { 3f }));
            Assert.That(((LSLList)g[2]).Data, Is.EqualTo(new object[] { 1f }), "the region is as it was");
            Assert.That(g[3], Is.EqualTo(1));
            Assert.That(((LSLList)g[4]).Data, Is.EqualTo(new object[] { 1f }), "the parcel is the region's again");
        }

        // ---- who

        [Test]
        public void AScriptOfSomeoneWhoMayNotChangeTheRegionIsNoPermissionsEvenWithAnItemAndNothingChanges()
        {
            SceneObjectPart host = Host(stranger);
            Item(host, "my sky", SkyWithGamma(3), stranger);

            Interpreter interpreter = Run(host, "integer gRegion; integer gRemove; default { state_entry() { gRegion = llReplaceEnvironment(<-1, -1, -1>, \"my sky\", -1, -1, -1); gRemove = llReplaceEnvironment(<-1, -1, -1>, \"\", -1, -1, -1); } }");

            Assert.That(interpreter.ScriptState.Globals[0], Is.EqualTo(-9));
            Assert.That(interpreter.ScriptState.Globals[1], Is.EqualTo(-9));
            Assert.That(RegionGamma(), Is.EqualTo(1));
            Assert.That(chat.Debug, Is.Empty, "a permission is a return value and no noise");
        }

        [Test]
        public void TheParcelOwnersScriptMayNotReplaceTheRegionAndAStrangerMayNotReplaceTheParcel()
        {
            SceneObjectPart owners = Host(parcelOwner);
            Item(owners, "my sky", SkyWithGamma(3), parcelOwner);
            SceneObjectPart strangers = Host(stranger);
            Item(strangers, "my sky", SkyWithGamma(4), stranger);

            Interpreter byOwner = Run(owners, "integer g; default { state_entry() { g = llReplaceEnvironment(<-1, -1, -1>, \"my sky\", -1, -1, -1); } }");
            Interpreter byStranger = Run(strangers, "integer g; default { state_entry() { g = llReplaceEnvironment(<128, 128, 20>, \"my sky\", -1, -1, -1); } }");

            Assert.That(byOwner.ScriptState.Globals[0], Is.EqualTo(-9), "owning a parcel is not owning the region");
            Assert.That(byStranger.ScriptState.Globals[0], Is.EqualTo(-9));
            Assert.That(RegionGamma(), Is.EqualTo(1));
            Assert.That(ParcelGamma(), Is.EqualTo(1));
        }

        [Test]
        public void APositionWithNoParcelAndAParcelWithTheSwitchOffAreNoPermissions()
        {
            SceneObjectPart host = Host(parcelOwner);
            Item(host, "my sky", SkyWithGamma(3), parcelOwner);

            Interpreter outside = Run(host, "integer g; default { state_entry() { g = llReplaceEnvironment(<500, 500, 20>, \"my sky\", -1, -1, -1); } }");
            module.SetAllowParcelEnvironment(false);
            Interpreter off = Run(host, "integer g; default { state_entry() { g = llReplaceEnvironment(<128, 128, 20>, \"my sky\", -1, -1, -1); } }");

            Assert.That(outside.ScriptState.Globals[0], Is.EqualTo(-9));
            Assert.That(off.ScriptState.Globals[0], Is.EqualTo(-9));
        }

        [Test]
        public void AnAttachmentActsForItsWearerWhoIsItsOwner()
        {
            SceneObjectPart worn = Host(manager);
            worn.Shape.State = 1;
            Item(worn, "my sky", SkyWithGamma(3), manager);

            Interpreter interpreter = Run(worn, "integer g; default { state_entry() { g = llReplaceEnvironment(<-1, -1, -1>, \"my sky\", -1, -1, -1); } }");

            Assert.That(interpreter.ScriptState.Globals[0], Is.EqualTo(1));
        }

        // ---- telling the viewers, delay and flood

        [Test]
        public void TheAgentsAreToldOnceAtTheStartAndThenAtMostOnceAnIntervalWhateverTheNumberOfCalls()
        {
            SceneObjectPart host = Host(manager);
            Item(host, "my sky", SkyWithGamma(3), manager);
            Item(host, "other sky", SkyWithGamma(4), manager);
            estate.ClearReceivedCalls();
            int Told() { return estate.ReceivedCalls().Count(c => c.GetMethodInfo().Name == "sendRegionInfoPacketToAll"); }

            Run(host, "default { state_entry() { llReplaceEnvironment(<-1, -1, -1>, \"my sky\", -1, -1, -1); llReplaceEnvironment(<-1, -1, -1>, \"other sky\", -1, -1, -1); } }");
            module.FlushBroadcasts();
            Assert.That(Told(), Is.EqualTo(1), "two calls before a frame are one telling");

            Run(host, "default { state_entry() { llReplaceEnvironment(<-1, -1, -1>, \"my sky\", -1, -1, -1); } }");
            module.FlushBroadcasts();
            Assert.That(Told(), Is.EqualTo(1), "a change inside the interval waits");

            now += ExtEnvironmentModule.ScriptBroadcastIntervalMs + 1;
            module.FlushBroadcasts();
            Assert.That(Told(), Is.EqualTo(2), "and is told when the interval is over");
        }

        [Test]
        public void AParcelsAgentsAreToldItsNewVersion()
        {
            SceneObjectPart host = Host(parcelOwner);
            Item(host, "my sky", SkyWithGamma(3), parcelOwner);
            parcel.ClearReceivedCalls();

            Run(host, "default { state_entry() { llReplaceEnvironment(<128, 128, 20>, \"my sky\", -1, -1, -1); } }");
            module.FlushBroadcasts();

            parcel.Received(1).sendLandUpdateToAvatarsOverParcel();
        }

        [Test]
        public void ThereIsNoDelay()
        {
            SceneObjectPart host = Host(manager);
            Item(host, "my sky", SkyWithGamma(3), manager);

            Run(host, "default { state_entry() { llReplaceEnvironment(<-1, -1, -1>, \"my sky\", -1, -1, -1); llReplaceEnvironment(<-1, -1, -1>, \"\", -1, -1, -1); } }");

            Assert.That(delays, Is.Empty);
        }

        [Test]
        public void ALoopIsThrottledTheScriptGoesOnAndThereIsNoNoise()
        {
            SceneObjectPart host = Host(manager);
            Item(host, "my sky", SkyWithGamma(3), manager);
            Item(host, "other sky", SkyWithGamma(4), manager);

            Interpreter interpreter = Run(host, @"
integer gOk; integer gThrottled; integer gOther; integer gDone;
default { state_entry() {
  integer i;
  for (i = 0; i < 200; ++i)
  {
    string name = ""my sky"";
    if (i % 2) name = ""other sky"";
    integer r = llReplaceEnvironment(<-1, -1, -1>, name, -1, -1, -1);
    if (r == ENV_OK) ++gOk;
    else if (r == ENV_THROTTLE) ++gThrottled;
    else ++gOther;
  }
  gDone = 1;
} }");
            object[] g = interpreter.ScriptState.Globals;

            Assert.That(g[3], Is.EqualTo(1), "the script ran to the end");
            Assert.That((int)g[0], Is.EqualTo(10), "the burst of one script");
            Assert.That((int)g[1], Is.EqualTo(190));
            Assert.That((int)g[2], Is.Zero);
            Assert.That(chat.Debug, Is.Empty);
        }

        [Test]
        public void ARefusedCallTakesNothingFromTheThrottleAndItsOwnersOtherScriptsKeepTheirShare()
        {
            SceneObjectPart strangerHost = Host(stranger);
            Item(strangerHost, "my sky", SkyWithGamma(3), stranger);
            Run(strangerHost, "default { state_entry() { integer i; for (i = 0; i < 100; ++i) llReplaceEnvironment(<-1, -1, -1>, \"my sky\", -1, -1, -1); } }");

            SceneObjectPart managerHost = Host(manager);
            Item(managerHost, "my sky", SkyWithGamma(3), manager);
            Interpreter interpreter = Run(managerHost, "integer g; default { state_entry() { g = llReplaceEnvironment(<-1, -1, -1>, \"my sky\", -1, -1, -1); } }");

            Assert.That(interpreter.ScriptState.Globals[0], Is.EqualTo(1));
        }

        [Test]
        public void ARegionWithoutTheEnvironmentModuleAnswersNoEnvironmentAndNeverFaults()
        {
            IExtEnvironment real = world.RequestModuleInterface<IExtEnvironment>();
            world.UnregisterModuleInterface(real);

            Interpreter interpreter = Run(Host(manager), "integer g; integer gDone; default { state_entry() { g = llReplaceEnvironment(<-1, -1, -1>, \"x\", -1, -1, -1); gDone = 1; } }");

            Assert.That(interpreter.ScriptState.Globals[0], Is.EqualTo(-3));
            Assert.That(interpreter.ScriptState.Globals[1], Is.EqualTo(1));
        }
    }
}
