using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Materials;
using Halcyon.Phlox.Glue;
using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using Halcyon.Region.CoreModules.Agent.SceneView;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

using MCompilerFrontend = Halcyon.Phlox.Glue.CompilerFrontend;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>PRIM_RENDER_MATERIAL</c>, the four <c>PRIM_GLTF_*</c> rules, <c>llSetRenderMaterial</c>, <c>llSetLinkRenderMaterial</c>, <c>llGetRenderMaterial</c>, <c>llSetLinkGLTFOverrides</c> and
    /// <c>llIsLinkGLTFMaterial</c> (handoff brief 17 stage f, ADR 0042 point 7), run through the real compiler, VM, shim and LSLSystemAPI against a region: what each does at a normal value, at its range
    /// ends and beyond them, with <c>""</c> and <c>NULL_KEY</c>, on one face and on <c>ALL_SIDES</c>, on a link; which material a script may name (the name of a material item in its own prim's contents,
    /// or a key the linkset already holds, or the blank material, and nothing else); the invariants of the apply path; the delays; and that a loop of changes is coalesced for the viewers. The model
    /// is <c>AnimatedObjectFunctionTests</c>; what the pages say is in <c>docs/pbr-materials.md</c> "What a script sees".
    /// </summary>
    [TestFixture]
    public class GltfMaterialFunctionTests
    {
        private const uint Full = (uint)(PermissionMask.Copy | PermissionMask.Modify | PermissionMask.Transfer);

        private Scene world;
        private MockScriptEngine engine;
        private Chat chat;
        private readonly UUID owner = UUID.Random();
        private readonly List<int> delays = new List<int>();
        private int nextLocalId = 9100;

        // Materials in the asset store (what a script is allowed to name must also be a stored, checked material).
        private UUID bark, stone, twin, leaf, shared, nobodys, broken, notStored;
        private UUID grass, moss;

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

        private static ushort FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }

        [SetUp]
        public void Setup()
        {
            Make(null);
        }

        private void Make(Action<IConfigSource> configure)
        {
            if (world != null)
                SceneHelper.TearDownScene(world);
            var configSource = new ConfigSource();
            configSource.AddConfig("Phlox");
            world = SceneHelper.CreateFullScene(FreePort(), 1000, 1000, null, null, configure);
            new SceneViewModule().AddRegion(world);
            chat = new Chat();
            world.RegisterModuleInterface<IWorldComm>(chat);
            engine = new MockScriptEngine(world, configSource);
            delays.Clear();

            bark = StoreMaterial(0.1f);
            stone = StoreMaterial(0.2f);
            twin = StoreMaterial(0.3f);
            leaf = StoreMaterial(0.4f);
            shared = StoreMaterial(0.5f);
            nobodys = StoreMaterial(0.6f);
            broken = StoreUnchecked((sbyte)AssetType.Material, new byte[] { 1, 2, 3 });
            notStored = UUID.Random();
            grass = UUID.Random();
            moss = UUID.Random();
        }

        [TearDown]
        public void Teardown()
        {
            SceneHelper.TearDownScene(world);
        }

        private UUID StoreMaterial(float metallic)
        {
            Assert.That(GltfMaterialDocument.TryReadJson("{\"asset\":{\"version\":\"2.0\"},\"materials\":[{\"pbrMetallicRoughness\":{\"metallicFactor\":" + metallic.ToString(CultureInfo.InvariantCulture) + "}}]}",
                out GltfMaterialValues values, out string reason), Is.True, reason);
            AssetBase asset = new AssetBase { FullID = UUID.Random(), Name = "material", Type = (sbyte)AssetType.Material, Data = GltfMaterialDocument.ToAssetBytes(values) };
            world.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.GenericNetRequest());
            return asset.FullID;
        }

        /// <summary>Stored through the store's own private write: no checker, as a store from before the check, or a path outside a region, did.</summary>
        private UUID StoreUnchecked(sbyte type, byte[] data, UUID id = default(UUID))
        {
            AssetBase asset = new AssetBase { FullID = id == UUID.Zero ? UUID.Random() : id, Name = "material", Type = type, Data = data };
            typeof(AssetStore).GetMethod("Store", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(world.CommsManager.AssetCache, new object[] { asset });
            return asset.FullID;
        }

        private sealed class Errors : ILSLListener
        {
            public readonly List<string> Messages = new List<string>();
            public void Info(string message) { }
            public void Error(string message) { Messages.Add(message); }
            public bool HasErrors() { return Messages.Count > 0; }
            public void CompilationFinished() { }
        }

        /// <summary>
        /// An object of two prims, both boxes (six faces). The root holds material items "bark" and "stone", a texture "pebble", a notecard and a material that are both named "twin", a material
        /// item whose asset is stored but is not a valid material ("broken") and one whose asset is not stored ("ghost"); the child holds the material "leaf". The owner has every permission.
        /// </summary>
        private SceneObjectPart Rez(out SceneObjectPart child)
        {
            SceneObjectPart root = new SceneObjectPart(owner, PrimitiveBaseShape.CreateBox(), new Vector3(100, 100, 40), Quaternion.Identity, Vector3.Zero, false) { Name = "Root", OwnerID = owner, OwnerMask = Full };
            SceneObjectGroup group = new SceneObjectGroup(root);
            child = new SceneObjectPart(owner, PrimitiveBaseShape.CreateBox(), new Vector3(101, 100, 40), Quaternion.Identity, Vector3.Zero, false) { Name = "Child", OwnerID = owner, OwnerMask = Full };
            group.AddPart(child);
            world.AddNewSceneObject(group, false);

            AddItem(root, "bark", AssetType.Material, InventoryType.Material, bark);
            AddItem(root, "stone", AssetType.Material, InventoryType.Material, stone);
            AddItem(root, "pebble", AssetType.Texture, InventoryType.Texture, grass);
            AddItem(root, "twin", AssetType.Notecard, InventoryType.Notecard, UUID.Random());
            // Two items of one name: the inventory renames a second one that is added, so a material with a notecard's name is the shape a restored object has.
            root.Inventory.RestoreSingleInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "twin", Type = (int)AssetType.Material, InvType = (int)InventoryType.Material, AssetID = twin, OwnerID = owner, CreatorID = owner });
            AddItem(root, "broken", AssetType.Material, InventoryType.Material, broken);
            AddItem(root, "ghost", AssetType.Material, InventoryType.Material, notStored);
            AddItem(child, "leaf", AssetType.Material, InventoryType.Material, leaf);
            return root;
        }

        private static void AddItem(SceneObjectPart part, string name, AssetType type, InventoryType inventoryType, UUID asset)
        {
            part.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = name, Type = (int)type, InvType = (int)inventoryType, AssetID = asset, OwnerID = part.OwnerID, CreatorID = part.OwnerID,
            }, false, false);
        }

        private Interpreter Run(SceneObjectPart host, string source)
        {
            var errors = new Errors();
            CompiledScript script = new MCompilerFrontend(errors).Compile(source);
            Assert.That(script, Is.Not.Null, string.Join("; ", errors.Messages));

            var api = new LSLSystemAPI(engine, host, host.LocalId, UUID.Zero);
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

        /// <summary>Runs the script until it stops; a delay is recorded (in milliseconds, as the script asked for it) and then skipped, as the scheduler would wait it out.</summary>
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
                Assert.That(++guard, Is.LessThan(2000000), "the script did not finish");
            }
        }

        private static string Show(object value)
        {
            switch (value)
            {
                case float f: return f.ToString("R", CultureInfo.InvariantCulture);
                case int i: return i.ToString(CultureInfo.InvariantCulture);
                case Vector3 v: return "<" + Show(v.X) + "," + Show(v.Y) + "," + Show(v.Z) + ">";
                default: return Convert.ToString(value, CultureInfo.InvariantCulture);
            }
        }

        private static string Global(Interpreter interpreter, int index)
        {
            object value = interpreter.ScriptState.Globals[index];
            LSLList list = value as LSLList;
            return list == null ? Show(value) : string.Join("|", list.Data.Select(Show));
        }

        private static string Faces(SceneObjectPart part)
        {
            return string.Join(",", part.Shape.GltfMaterials.Select(m => m.Face + ":" + m.Asset));
        }

        private GltfOverride OverrideOf(SceneObjectPart part, int face)
        {
            return part.Shape.RenderMaterials?.GetOverride((uint)face);
        }

        private static string Id(UUID id) { return id.ToString(); }

        // ---- the signatures and the constants

        [Test]
        public void TheFunctionsCompileWithTheKeywordFilesSignatures()
        {
            var errors = new Errors();
            Assert.That(new MCompilerFrontend(errors).Compile(@"default { state_entry() {
                llSetRenderMaterial(""m"", ALL_SIDES); llSetLinkRenderMaterial(LINK_SET, ""m"", 0); string s = llGetRenderMaterial(0);
                llSetLinkGLTFOverrides(LINK_THIS, 0, [OVERRIDE_GLTF_BASE_ALPHA, 0.5]); integer b = llIsLinkGLTFMaterial(LINK_THIS, ALL_SIDES);
                list l = llGetPrimitiveParams([PRIM_RENDER_MATERIAL, 0, PRIM_GLTF_NORMAL, 0]); } }"), Is.Not.Null, string.Join("; ", errors.Messages));
            Assert.That(new MCompilerFrontend(new Errors()).Compile("default { state_entry() { integer i = llSetRenderMaterial(\"m\", 0); } }"), Is.Null, "llSetRenderMaterial returns nothing");
            Assert.That(new MCompilerFrontend(new Errors()).Compile("default { state_entry() { integer s = llGetRenderMaterial(0); } }"), Is.Null, "llGetRenderMaterial returns a string");
            Assert.That(new MCompilerFrontend(new Errors()).Compile("default { state_entry() { llSetRenderMaterial(1, 0); } }"), Is.Null, "the material is a string");
            Assert.That(new MCompilerFrontend(new Errors()).Compile("default { state_entry() { llSetLinkGLTFOverrides(0, 0, 1); } }"), Is.Null, "the overrides are a list");
            Assert.That(new MCompilerFrontend(new Errors()).Compile("default { state_entry() { string s = llIsLinkGLTFMaterial(0, 0); } }"), Is.Null, "llIsLinkGLTFMaterial returns an integer");
        }

        [Test]
        public void TheConstantsHaveTheKeywordFilesValuesInThePhloxTableAndInTheScriptBaseClass()
        {
            SceneObjectPart root = Rez(out _);
            Interpreter interpreter = Run(root, @"
list g;
default { state_entry() { g = [PRIM_GLTF_NORMAL, PRIM_GLTF_EMISSIVE, PRIM_GLTF_METALLIC_ROUGHNESS, PRIM_GLTF_BASE_COLOR, PRIM_RENDER_MATERIAL,
    PRIM_GLTF_ALPHA_MODE_OPAQUE, PRIM_GLTF_ALPHA_MODE_BLEND, PRIM_GLTF_ALPHA_MODE_MASK,
    OVERRIDE_GLTF_BASE_COLOR_FACTOR, OVERRIDE_GLTF_BASE_ALPHA, OVERRIDE_GLTF_BASE_ALPHA_MODE, OVERRIDE_GLTF_BASE_ALPHA_MASK, OVERRIDE_GLTF_BASE_DOUBLE_SIDED,
    OVERRIDE_GLTF_METALLIC_FACTOR, OVERRIDE_GLTF_ROUGHNESS_FACTOR, OVERRIDE_GLTF_EMISSIVE_FACTOR, INVENTORY_MATERIAL]; } }");

            Assert.That(Global(interpreter, 0), Is.EqualTo("45|46|47|48|49|0|1|2|1|2|3|4|5|6|7|8|57"));
            Assert.That(new[] { ScriptBaseClass.PRIM_GLTF_NORMAL, ScriptBaseClass.PRIM_GLTF_EMISSIVE, ScriptBaseClass.PRIM_GLTF_METALLIC_ROUGHNESS, ScriptBaseClass.PRIM_GLTF_BASE_COLOR, ScriptBaseClass.PRIM_RENDER_MATERIAL,
                ScriptBaseClass.PRIM_GLTF_ALPHA_MODE_OPAQUE, ScriptBaseClass.PRIM_GLTF_ALPHA_MODE_BLEND, ScriptBaseClass.PRIM_GLTF_ALPHA_MODE_MASK,
                ScriptBaseClass.OVERRIDE_GLTF_BASE_COLOR_FACTOR, ScriptBaseClass.OVERRIDE_GLTF_BASE_ALPHA, ScriptBaseClass.OVERRIDE_GLTF_BASE_ALPHA_MODE, ScriptBaseClass.OVERRIDE_GLTF_BASE_ALPHA_MASK,
                ScriptBaseClass.OVERRIDE_GLTF_BASE_DOUBLE_SIDED, ScriptBaseClass.OVERRIDE_GLTF_METALLIC_FACTOR, ScriptBaseClass.OVERRIDE_GLTF_ROUGHNESS_FACTOR, ScriptBaseClass.OVERRIDE_GLTF_EMISSIVE_FACTOR,
                ScriptBaseClass.INVENTORY_MATERIAL },
                Is.EqualTo(new[] { 45, 46, 47, 48, 49, 0, 1, 2, 1, 2, 3, 4, 5, 6, 7, 8, 57 }));
        }

        [Test]
        public void AMaterialItemIsFoundByTheInventoryFunctionsOfItsOwnType()
        {
            SceneObjectPart root = Rez(out _);
            Interpreter interpreter = Run(root, @"
string gFirst; integer gCount; integer gType;
default { state_entry() { gCount = llGetInventoryNumber(INVENTORY_MATERIAL); gFirst = llGetInventoryName(INVENTORY_MATERIAL, 0); gType = llGetInventoryType(""bark""); } }");

            Assert.That(Global(interpreter, 0), Is.EqualTo("bark"), "the first material item by name");
            Assert.That(Global(interpreter, 1), Is.EqualTo("5"), "bark, broken, ghost, stone and the material named twin: the notecard is not one");
            Assert.That(Global(interpreter, 2), Is.EqualTo("57"));
        }

        // ---- llSetRenderMaterial and llGetRenderMaterial: which material a script may name

        [Test]
        public void AScriptNamesAMaterialItemOfItsOwnPrimAndTheGetsReturnTheItemsName()
        {
            SceneObjectPart root = Rez(out _);
            Interpreter interpreter = Run(root, @"
string gA; string gB; list gC; string gD;
default { state_entry() {
    llSetRenderMaterial(""bark"", 0);
    gA = llGetRenderMaterial(0);
    llSetRenderMaterial(""stone"", ALL_SIDES);
    gB = llGetRenderMaterial(3);
    gC = llGetPrimitiveParams([PRIM_RENDER_MATERIAL, 1]);
    gD = llGetRenderMaterial(ALL_SIDES);
} }");

            Assert.That(Global(interpreter, 0), Is.EqualTo("bark"));
            Assert.That(Global(interpreter, 1), Is.EqualTo("stone"));
            Assert.That(Global(interpreter, 2), Is.EqualTo("stone"));
            Assert.That(Global(interpreter, 3), Is.EqualTo("stone"), "ALL_SIDES answers for face zero (the wiki)");
            Assert.That(Faces(root), Is.EqualTo(string.Join(",", Enumerable.Range(0, 6).Select(f => f + ":" + stone))));
            Assert.That(chat.Debug, Is.Empty);
        }

        [Test]
        public void ANameThatIsAlsoANotecardsNameFindsTheMaterialAfterIt()
        {
            SceneObjectPart root = Rez(out _);
            Run(root, "default { state_entry() { llSetRenderMaterial(\"twin\", 2); } }");

            Assert.That(Faces(root), Is.EqualTo("2:" + twin), "an item of that name that is not a material is skipped, as llStartObjectAnimation skips one that is not an animation");
            Assert.That(chat.Debug, Is.Empty);
        }

        [Test]
        public void ANameThatIsATextureItemIsAnErrorAndChangesNothing()
        {
            SceneObjectPart root = Rez(out _);
            Run(root, "default { state_entry() { llSetRenderMaterial(\"pebble\", 0); } }");

            Assert.That(root.Shape.GltfMaterials, Is.Empty);
            Assert.That(chat.Debug, Has.Count.EqualTo(1));
            Assert.That(chat.Debug[0], Does.StartWith("llSetRenderMaterial"));
            Assert.That(chat.Debug[0], Does.Not.Contain("pebble"), "the error never echoes the input");
        }

        [Test]
        public void ANameThatIsInNoItemAndIsNotAKeyIsAnErrorAndChangesNothing()
        {
            SceneObjectPart root = Rez(out _);
            Run(root, "default { state_entry() { llSetRenderMaterial(\"nothing-called-this\", 0); llSetRenderMaterial(\"\", 0); } }");

            Assert.That(root.Shape.GltfMaterials, Is.Empty);
            Assert.That(chat.Debug, Has.Count.EqualTo(2));
            Assert.That(chat.Debug.All(m => !m.Contains("nothing-called-this")), Is.True);
        }

        [Test]
        public void AKeyOfAMaterialInThePrimsOwnContentsIsAcceptedAndTheGetNamesTheItem()
        {
            SceneObjectPart root = Rez(out _);
            Interpreter interpreter = Run(root, "string gA; default { state_entry() { llSetRenderMaterial(\"" + Id(bark) + "\", 1); gA = llGetRenderMaterial(1); } }");

            Assert.That(Faces(root), Is.EqualTo("1:" + bark));
            Assert.That(Global(interpreter, 0), Is.EqualTo("bark"));
            Assert.That(chat.Debug, Is.Empty);
        }

        [Test]
        public void AKeyOfAMaterialInAnotherPrimOfTheLinksetsContentsIsAcceptedAndTheGetReturnsTheKey()
        {
            SceneObjectPart root = Rez(out _);
            Interpreter interpreter = Run(root, "string gA; default { state_entry() { llSetRenderMaterial(\"" + Id(leaf) + "\", 1); gA = llGetRenderMaterial(1); } }");

            Assert.That(Faces(root), Is.EqualTo("1:" + leaf), "the linkset holds it");
            Assert.That(Global(interpreter, 0), Is.EqualTo(Id(leaf)), "not in this prim's own contents: the key, as the owner has every permission");
        }

        [Test]
        public void AKeyAFaceOfTheLinksetAlreadyHasIsAccepted()
        {
            SceneObjectPart root = Rez(out SceneObjectPart child);
            world.GltfMaterials.SetMaterial(child, 0, shared, null);

            Run(root, "default { state_entry() { llSetRenderMaterial(\"" + Id(shared) + "\", 3); } }");

            Assert.That(Faces(root), Is.EqualTo("3:" + shared));
            Assert.That(chat.Debug, Is.Empty);
        }

        [Test]
        public void AKeyNobodyInTheLinksetHoldsIsAcceptedAsItIsAndTheStoreIsNotReadForIt()
        {
            // Second Life (beta grid, 17-gltf cases prm-key-foreign, lsrm-key-foreign, lslrm-key-foreign): the key of a material that is not in the contents is accepted and reads back as that key. The earlier rule (a script may
            // only name a key its linkset already holds) is gone; the region reads nothing for a key it is given.
            SceneObjectPart root = Rez(out SceneObjectPart child);
            world.GltfMaterials.SetMaterial(root, 1, bark, new GltfOverride { Metallic = 0.5f });
            long before = world.StoredMaterialReads;

            Interpreter interpreter = Run(root, "string gA; default { state_entry() { llSetRenderMaterial(\"" + Id(nobodys) + "\", ALL_SIDES); gA = llGetRenderMaterial(3); } }");

            Assert.That(Faces(root), Is.EqualTo(string.Join(",", Enumerable.Range(0, 6).Select(f => f + ":" + nobodys))));
            Assert.That(OverrideOf(root, 1), Is.Null, "the new material cleared the override, as a new material does");
            Assert.That(Global(interpreter, 0), Is.EqualTo(Id(nobodys)), "read back as that key");
            Assert.That(chat.Debug, Is.Empty);
            Assert.That(world.StoredMaterialReads - before, Is.EqualTo(0), "a key is taken as it is: nothing is read from the store");
        }

        [Test]
        public void AKeyThatNamesNoMaterialOrANameThatIsNoItemIsHandledAsSecondLifeDoes()
        {
            // The key of a texture of the prim, and a key that names nothing the object holds, are materials as far as the script can tell (prm-key-of-a-texture): the face holds the key; a read gives the name of an item of
            // the prim that holds the asset, of whatever type, else the key.
            SceneObjectPart root = Rez(out _);
            Interpreter interpreter = Run(root, "string gA; string gB; string gC; default { state_entry() { llSetRenderMaterial(\"" + Id(grass) + "\", 0); gA = llGetRenderMaterial(0); llSetRenderMaterial(\"" + Id(moss) + "\", 1); gB = llGetRenderMaterial(1); llSetRenderMaterial(\"pebble\", 2); gC = llGetRenderMaterial(2); } }");

            Assert.That(Faces(root), Is.EqualTo("0:" + grass + ",1:" + moss));
            Assert.That(Global(interpreter, 0), Is.EqualTo("pebble"), "the name of the item that holds it, a texture");
            Assert.That(Global(interpreter, 1), Is.EqualTo(Id(moss)));
            Assert.That(Global(interpreter, 2), Is.EqualTo(Id(UUID.Zero)), "a texture's name is no material's name: refused, nothing set");
            Assert.That(chat.Debug, Has.Count.EqualTo(1));
        }

        [Test]
        public void AnItemWhoseAssetIsNotStoredOrNotAValidMaterialIsAnErrorAndAKeyOfEitherIsAccepted()
        {
            SceneObjectPart root = Rez(out _);
            Run(root, "default { state_entry() { llSetRenderMaterial(\"broken\", 0); llSetRenderMaterial(\"ghost\", 0); } }");

            Assert.That(root.Shape.GltfMaterials, Is.Empty, "the item is in the prim, and the asset is read through the store and checked before it is applied");
            Assert.That(chat.Debug, Has.Count.EqualTo(2));
            Assert.That(chat.Debug.Distinct().Count(), Is.EqualTo(1), "the same fixed phrase for each");

            chat.Debug.Clear();
            Run(root, "default { state_entry() { llSetRenderMaterial(\"" + Id(broken) + "\", 0); llSetRenderMaterial(\"" + Id(notStored) + "\", 1); } }");
            Assert.That(Faces(root), Is.EqualTo("0:" + broken + ",1:" + notStored), "a key is not read: whether it names a material is for the viewers");
            Assert.That(chat.Debug, Is.Empty);
        }

        [Test]
        public void TheBlankMaterialIsAcceptedByKeyWhenItIsStoredAndTheNullKeyRemovesAMaterialAndItsOverride()
        {
            SceneObjectPart root = Rez(out _);
            StoreUnchecked((sbyte)AssetType.Material, StoreBytes(), GltfMaterialDocument.BlankAssetId);
            Interpreter interpreter = Run(root, @"
string gA; string gB;
default { state_entry() {
    llSetRenderMaterial(""" + Id(GltfMaterialDocument.BlankAssetId) + @""", 0);
    gA = llGetRenderMaterial(0);
    llSetRenderMaterial(""bark"", 1);
    llSetLinkGLTFOverrides(LINK_THIS, 1, [OVERRIDE_GLTF_METALLIC_FACTOR, 0.5]);
    llSetRenderMaterial(NULL_KEY, 1);
    gB = llGetRenderMaterial(1);
} }");

            Assert.That(Global(interpreter, 0), Is.EqualTo(Id(GltfMaterialDocument.BlankAssetId)));
            Assert.That(Faces(root), Is.EqualTo("0:" + GltfMaterialDocument.BlankAssetId));
            Assert.That(Global(interpreter, 1), Is.EqualTo(Id(UUID.Zero)));
            Assert.That(OverrideOf(root, 1), Is.Null, "removing the material takes the override");
            Assert.That(chat.Debug, Is.Empty);
        }

        private static byte[] StoreBytes()
        {
            Assert.That(GltfMaterialDocument.TryReadJson("{\"asset\":{\"version\":\"2.0\"},\"materials\":[{}]}", out GltfMaterialValues values, out string reason), Is.True, reason);
            return GltfMaterialDocument.ToAssetBytes(values);
        }

        [Test]
        public void TheNameIsLookedUpInTheScriptsOwnPrimAndNeverInTheTargetsAndTheKeyRuleStillHolds()
        {
            SceneObjectPart root = Rez(out SceneObjectPart child);
            Run(root, @"default { state_entry() {
    llSetLinkRenderMaterial(2, ""leaf"", 0);
    llSetLinkRenderMaterial(2, ""bark"", 1);
} }");

            Assert.That(Faces(child), Is.EqualTo("1:" + bark), "bark is an item of the script's prim: it names it; leaf is the child's, and a name is looked up in the script's own prim");
            Assert.That(chat.Debug, Has.Count.EqualTo(1));
        }

        [Test]
        public void AFaceThatDoesNotExistFailsSilentlyAndAnotherLinkIsTargeted()
        {
            SceneObjectPart root = Rez(out SceneObjectPart child);
            Interpreter interpreter = Run(root, @"
string gA; integer gB;
default { state_entry() {
    llSetRenderMaterial(""bark"", 6); llSetRenderMaterial(""bark"", 100);
    llSetLinkRenderMaterial(9, ""bark"", 0);
    gA = llGetRenderMaterial(6);
    llSetLinkRenderMaterial(LINK_ALL_CHILDREN, ""stone"", 4);
    gB = llIsLinkGLTFMaterial(2, 4);
} }");

            Assert.That(root.Shape.GltfMaterials, Is.Empty);
            Assert.That(Faces(child), Is.EqualTo("4:" + stone));
            Assert.That(Global(interpreter, 0), Is.EqualTo(Id(UUID.Zero)), "the get of a face that does not exist answers NULL_KEY (the wiki)");
            Assert.That(Global(interpreter, 1), Is.EqualTo("1"));
            Assert.That(chat.Debug, Is.Empty);
        }

        [Test]
        public void AFaceBelowAllSidesIsAllSidesForASetAndForAGet()
        {
            // Second Life (beta grid, cases lsrm-face-minus-2, prm-face-minus-2, o-face-minus-2, len-*-minus-2): any face below -1 means every face.
            SceneObjectPart root = Rez(out _);
            Interpreter interpreter = Run(root, @"
integer gLen; integer gMat; list gOverrideAll; list gOverrideLow; integer gLink; integer gRule;
default { state_entry() {
    llSetRenderMaterial(""bark"", -2);
    llSetPrimitiveParams([PRIM_RENDER_MATERIAL, -7, ""stone""]);
    gMat = llGetListLength(llGetPrimitiveParams([PRIM_RENDER_MATERIAL, -2]));
    llSetLinkGLTFOverrides(LINK_THIS, -2, [OVERRIDE_GLTF_METALLIC_FACTOR, 0.25]);
    gOverrideAll = llGetPrimitiveParams([PRIM_GLTF_METALLIC_ROUGHNESS, ALL_SIDES]);
    gOverrideLow = llGetPrimitiveParams([PRIM_GLTF_METALLIC_ROUGHNESS, -2]);
    gLen = llGetListLength(gOverrideLow);
    llSetPrimitiveParams([PRIM_GLTF_NORMAL, -3, ""pebble"", <2.0, 2.0, 0.0>, <0.0, 0.0, 0.0>, 0.0]);
    gRule = llGetListLength(llGetPrimitiveParams([PRIM_GLTF_NORMAL, -9]));
} }");

            Assert.That(Faces(root), Is.EqualTo(string.Join(",", Enumerable.Range(0, 6).Select(f => f + ":" + stone))), "the last set, on face -7, reached every face");
            Assert.That(Global(interpreter, 1), Is.EqualTo("6"), "six materials, one a face");
            Assert.That(Enumerable.Range(0, 6).All(f => OverrideOf(root, f).Metallic == 0.25f), Is.True, "llSetLinkGLTFOverrides on face -2 set every face");
            Assert.That(Global(interpreter, 3), Is.EqualTo(Global(interpreter, 2)), "a get of face -2 is a get of ALL_SIDES");
            Assert.That(Global(interpreter, 0), Is.EqualTo("36"));
            Assert.That(Enumerable.Range(0, 6).All(f => OverrideOf(root, f).NormalTexture == grass.Guid), Is.True);
            Assert.That(Global(interpreter, 5), Is.EqualTo("24"), "a get of the normal rule on face -9: all six faces' four values");
            Assert.That(chat.Debug, Is.Empty);
        }

        [Test]
        public void AFaceThatDoesNotExistSetsNothingAndAGetOfItAnswersOneFacesWorthOfNothingSet()
        {
            // Second Life (beta grid, cases len-*-6 and len-*-45, n-face-6, o-face-6, prm-face-6): past the last face a PRIM_GLTF_* get answers the values of a face that overrides nothing (4, 5, 6 or 9 of them),
            // PRIM_RENDER_MATERIAL answers none, and a set changes nothing.
            SceneObjectPart root = Rez(out _);
            Interpreter interpreter = Run(root, @"
list gNormal; list gBase; list gMat; integer gMetallic;
default { state_entry() {
    llSetRenderMaterial(""bark"", ALL_SIDES);
    llSetPrimitiveParams([PRIM_GLTF_NORMAL, 6, ""pebble"", <2.0, 2.0, 0.0>, <0.0, 0.0, 0.0>, 0.0]);
    llSetLinkGLTFOverrides(LINK_THIS, 45, [OVERRIDE_GLTF_METALLIC_FACTOR, 0.25]);
    gNormal = llGetPrimitiveParams([PRIM_GLTF_NORMAL, 6]);
    gBase = llGetPrimitiveParams([PRIM_GLTF_BASE_COLOR, 45]);
    gMat = llGetPrimitiveParams([PRIM_RENDER_MATERIAL, 6]);
    gMetallic = llGetListLength(llGetPrimitiveParams([PRIM_GLTF_METALLIC_ROUGHNESS, 45]));
} }");

            Assert.That(root.Shape.RenderMaterials?.GetOverrides() ?? new List<GltfOverride>(), Is.Empty);
            Assert.That(Global(interpreter, 0), Is.EqualTo("|<1,1,0>|<0,0,0>|0"));
            Assert.That(Global(interpreter, 1), Is.EqualTo("|<1,1,0>|<0,0,0>|0|||||"));
            Assert.That(Global(interpreter, 2), Is.EqualTo(""));
            Assert.That(Global(interpreter, 3), Is.EqualTo("6"));
        }

        [Test]
        public void LinkOneOfAnObjectOfOnePrimIsNoPrimAndLinkZeroAndThisAre()
        {
            // Second Life (beta grid, case lslrm-root): llSetLinkRenderMaterial(1, ...) on a single prim does nothing; 0 and LINK_THIS set it.
            SceneObjectPart single = new SceneObjectPart(owner, PrimitiveBaseShape.CreateBox(), new Vector3(120, 100, 40), Quaternion.Identity, Vector3.Zero, false) { Name = "Single", OwnerID = owner, OwnerMask = Full };
            world.AddNewSceneObject(new SceneObjectGroup(single), false);
            AddItem(single, "bark", AssetType.Material, InventoryType.Material, bark);

            Run(single, "default { state_entry() { llSetLinkRenderMaterial(1, \"bark\", 0); } }");
            Assert.That(single.Shape.GltfMaterials, Is.Empty);
            Run(single, "default { state_entry() { llSetLinkRenderMaterial(0, \"bark\", 1); llSetLinkRenderMaterial(LINK_THIS, \"bark\", 2); } }");
            Assert.That(Faces(single), Is.EqualTo("1:" + bark + ",2:" + bark));
            Assert.That(chat.Debug, Is.Empty);
        }

        [Test]
        public void LinkSetTargetsEveryPrimAndPrimLinkTargetReachesAChild()
        {
            SceneObjectPart root = Rez(out SceneObjectPart child);
            Run(root, @"default { state_entry() {
    llSetLinkPrimitiveParamsFast(LINK_SET, [PRIM_RENDER_MATERIAL, 0, ""bark""]);
    llSetPrimitiveParams([PRIM_LINK_TARGET, 2, PRIM_RENDER_MATERIAL, 5, ""stone""]);
} }");

            Assert.That(Faces(root), Is.EqualTo("0:" + bark));
            Assert.That(Faces(child), Is.EqualTo("0:" + bark + ",5:" + stone));
        }

        [Test]
        public void AGetOfAFaceWithNoMaterialIsNullKeyAndTheKeyIsHiddenWhenTheOwnerLacksFullPermissions()
        {
            SceneObjectPart root = Rez(out SceneObjectPart child);
            world.GltfMaterials.SetMaterial(root, 0, nobodys, null);
            Interpreter interpreter = Run(root, "string gA; string gB; list gC; default { state_entry() { gA = llGetRenderMaterial(1); gB = llGetRenderMaterial(0); gC = llGetPrimitiveParams([PRIM_RENDER_MATERIAL, 1, PRIM_RENDER_MATERIAL, 7]); } }");
            Assert.That(Global(interpreter, 0), Is.EqualTo(Id(UUID.Zero)));
            Assert.That(Global(interpreter, 1), Is.EqualTo(Id(nobodys)));
            Assert.That(Global(interpreter, 2), Is.EqualTo(Id(UUID.Zero)), "a face with no material; a face that does not exist adds nothing");

            root.OwnerMask = (uint)(PermissionMask.Copy | PermissionMask.Modify);
            interpreter = Run(root, "string gA; default { state_entry() { gA = llGetRenderMaterial(0); } }");
            Assert.That(Global(interpreter, 0), Is.EqualTo(Id(UUID.Zero)), "NULL_KEY when the owner does not have full permissions and the material is not in the prim's inventory (the wiki)");

            world.GltfMaterials.SetMaterial(root, 0, bark, null);
            interpreter = Run(root, "string gA; default { state_entry() { gA = llGetRenderMaterial(0); } }");
            Assert.That(Global(interpreter, 0), Is.EqualTo("bark"), "the name of an item in the prim is always given");
        }

        [Test]
        public void TheDelaysAreTheKeywordFilesTwoTenthsOfASecondForTheSettersAndNoneForTheGetsAndLinkOverrides()
        {
            SceneObjectPart root = Rez(out _);

            Run(root, "default { state_entry() { llSetRenderMaterial(\"bark\", 0); } }");
            Assert.That(delays, Has.Count.EqualTo(1));
            Assert.That(delays[0], Is.InRange(100, 200), "llSetRenderMaterial sleeps 0.2 s");
            delays.Clear();

            Run(root, "default { state_entry() { llSetLinkRenderMaterial(LINK_THIS, \"bark\", 0); } }");
            Assert.That(delays, Has.Count.EqualTo(1));
            Assert.That(delays[0], Is.InRange(100, 200), "llSetLinkRenderMaterial sleeps 0.2 s");
            delays.Clear();

            Run(root, @"default { state_entry() { string s = llGetRenderMaterial(0); llSetLinkGLTFOverrides(LINK_THIS, 0, [OVERRIDE_GLTF_METALLIC_FACTOR, 0.5]); integer i = llIsLinkGLTFMaterial(LINK_THIS, 0);
                list l = llGetPrimitiveParams([PRIM_GLTF_NORMAL, 0]); llSetLinkPrimitiveParamsFast(LINK_THIS, [PRIM_RENDER_MATERIAL, 1, ""bark""]); } }");
            Assert.That(delays, Is.Empty, "no delay for the gets, llSetLinkGLTFOverrides, llIsLinkGLTFMaterial and the Fast set");
        }

        // ---- PRIM_RENDER_MATERIAL: what it clears

        [Test]
        public void SettingAMaterialClearsTheFactorsAndTexturesOfTheFaceAndKeepsRepeatsOffsetsAndRotation()
        {
            SceneObjectPart root = Rez(out _);
            Run(root, @"default { state_entry() {
    llSetRenderMaterial(""bark"", ALL_SIDES);
    llSetPrimitiveParams([PRIM_GLTF_NORMAL, 0, ""pebble"", <2.0, 3.0, 0.0>, <0.5, -0.25, 0.0>, 1.5]);
    llSetPrimitiveParams([PRIM_GLTF_BASE_COLOR, 0, NULL_KEY, <4.0, 5.0, 0.0>, <0.0, 0.5, 0.0>, 0.75, <0.5, 0.5, 0.5>, 0.25, PRIM_GLTF_ALPHA_MODE_BLEND, 0.5, TRUE]);
    llSetPrimitiveParams([PRIM_GLTF_METALLIC_ROUGHNESS, 0, ""pebble"", <1.0, 1.0, 0.0>, <0.0, 0.0, 0.0>, 0.0, 0.25, 0.75]);
    llSetPrimitiveParams([PRIM_RENDER_MATERIAL, 0, ""stone""]);
} }");

            Assert.That(Faces(root), Is.EqualTo(string.Join(",", Enumerable.Range(0, 6).Select(f => f + ":" + (f == 0 ? stone : bark)))));
            GltfOverride face0 = OverrideOf(root, 0);
            Assert.That(face0, Is.Not.Null);
            Assert.That(face0.NormalTexture, Is.Null, "the texture goes");
            Assert.That(face0.BaseColorTexture, Is.Null);
            Assert.That(face0.MetallicRoughnessTexture, Is.Null);
            Assert.That(face0.BaseColor, Is.Null, "the tint and alpha go");
            Assert.That(face0.Metallic, Is.Null, "the factors go");
            Assert.That(face0.AlphaMode, Is.Null);
            Assert.That(face0.AlphaCutoff, Is.Null);
            Assert.That(face0.DoubleSided, Is.Null);
            Assert.That(face0.NormalTransform.Scale, Is.EqualTo(new[] { 2f, 3f }), "repeats stay");
            Assert.That(face0.NormalTransform.Offset, Is.EqualTo(new[] { 0.5f, -0.25f }), "offsets stay");
            Assert.That(face0.NormalTransform.Rotation, Is.EqualTo(1.5f), "rotation stays");
            Assert.That(face0.BaseColorTransform.Scale, Is.EqualTo(new[] { 4f, 5f }));
            Assert.That(face0.MetallicRoughnessTransform.Rotation, Is.EqualTo(0f), "a rotation of zero is still an override");
        }

        // ---- the four PRIM_GLTF_* rules

        [Test]
        public void ThePrimGltfNormalRuleSetsTheTextureRepeatsOffsetsAndRotationAndReadsThemBack()
        {
            SceneObjectPart root = Rez(out _);
            Interpreter interpreter = Run(root, @"
list gGet; list gOther;
default { state_entry() {
    llSetRenderMaterial(""bark"", 0);
    llSetPrimitiveParams([PRIM_GLTF_NORMAL, 0, ""pebble"", <2.0, 3.0, 0.0>, <0.5, -0.25, 0.0>, 1.5]);
    gGet = llGetPrimitiveParams([PRIM_GLTF_NORMAL, 0]);
    gOther = llGetPrimitiveParams([PRIM_GLTF_EMISSIVE, 0]);
} }");

            Assert.That(Global(interpreter, 0), Is.EqualTo(Id(grass) + "|<2,3,0>|<0.5,-0.25,0>|1.5"), "an override's texture reads back as its key (Second Life, beta grid), never the item's name");
            GltfOverride stored = OverrideOf(root, 0);
            Assert.That(stored.NormalTexture, Is.EqualTo(grass.Guid));
            Assert.That(stored.NormalTransform.Scale, Is.EqualTo(new[] { 2f, 3f }));
            Assert.That(stored.NormalTransform.Offset, Is.EqualTo(new[] { 0.5f, -0.25f }));
            Assert.That(stored.NormalTransform.Rotation, Is.EqualTo(1.5f));
            Assert.That(stored.EmissiveTexture, Is.Null, "the other rules' values are untouched");
            Assert.That(Global(interpreter, 1), Is.EqualTo("|<1,1,0>|<0,0,0>|0|"), "a get answers the override, not the effective value: what is not overridden is the empty string (Second Life, beta grid), the texture transforms apart, which read their defaults");
            Assert.That(delays, Has.Count.EqualTo(2), "llSetRenderMaterial and llSetPrimitiveParams are the ones that sleep: 0.2 s each");
            Assert.That(delays, Has.All.InRange(100, 200));
            Assert.That(chat.Debug, Is.Empty);
        }

        [Test]
        public void ThePrimGltfEmissiveRuleSetsTheTintInLinearColour()
        {
            SceneObjectPart root = Rez(out _);
            Interpreter interpreter = Run(root, @"
list gGet;
default { state_entry() {
    llSetRenderMaterial(""bark"", 0);
    llSetPrimitiveParams([PRIM_GLTF_EMISSIVE, 0, """ + Id(moss) + @""", <1.0, 1.0, 0.0>, <0.0, 0.0, 0.0>, 0.0, <1.0, 0.5, 0.25>]);
    gGet = llGetPrimitiveParams([PRIM_GLTF_EMISSIVE, 0]);
} }");

            Assert.That(Global(interpreter, 0), Is.EqualTo(Id(moss) + "|<1,1,0>|<0,0,0>|0|<1,0.5,0.25>"), "a texture that is not in the prim's contents is a key, and is kept as one (the wiki: a UUID has no permission consequences)");
            Assert.That(OverrideOf(root, 0).Emissive, Is.EqualTo(new[] { 1f, 0.5f, 0.25f }));
            Assert.That(OverrideOf(root, 0).EmissiveTexture, Is.EqualTo(moss.Guid));
        }

        [Test]
        public void ThePrimGltfMetallicRoughnessRuleSetsTheFactors()
        {
            SceneObjectPart root = Rez(out _);
            Interpreter interpreter = Run(root, @"
list gGet;
default { state_entry() {
    llSetRenderMaterial(""bark"", 0);
    llSetPrimitiveParams([PRIM_GLTF_METALLIC_ROUGHNESS, 0, ""pebble"", <1.0, 1.0, 0.0>, <0.0, 0.0, 0.0>, 0.0, 0.25, 0.75]);
    gGet = llGetPrimitiveParams([PRIM_GLTF_METALLIC_ROUGHNESS, 0]);
} }");

            Assert.That(Global(interpreter, 0), Is.EqualTo(Id(grass) + "|<1,1,0>|<0,0,0>|0|0.25|0.75"));
            Assert.That(OverrideOf(root, 0).Metallic, Is.EqualTo(0.25f));
            Assert.That(OverrideOf(root, 0).Roughness, Is.EqualTo(0.75f));
        }

        [Test]
        public void ThePrimGltfBaseColorRuleSetsTintAlphaModeCutoffAndDoubleSided()
        {
            SceneObjectPart root = Rez(out _);
            Interpreter interpreter = Run(root, @"
list gGet;
default { state_entry() {
    llSetRenderMaterial(""bark"", 0);
    llSetPrimitiveParams([PRIM_GLTF_BASE_COLOR, 0, ""pebble"", <1.0, 1.0, 0.0>, <0.0, 0.0, 0.0>, 0.0, <0.5, 0.25, 0.125>, 0.75, PRIM_GLTF_ALPHA_MODE_MASK, 0.4, TRUE]);
    gGet = llGetPrimitiveParams([PRIM_GLTF_BASE_COLOR, 0]);
} }");

            Assert.That(Global(interpreter, 0), Is.EqualTo(Id(grass) + "|<1,1,0>|<0,0,0>|0|<0.5,0.25,0.125>|0.75|2|0.4|1"));
            GltfOverride stored = OverrideOf(root, 0);
            Assert.That(stored.BaseColor, Is.EqualTo(new[] { 0.5f, 0.25f, 0.125f, 0.75f }));
            Assert.That(stored.AlphaMode, Is.EqualTo(2));
            Assert.That(stored.AlphaCutoff, Is.EqualTo(0.4f));
            Assert.That(stored.DoubleSided, Is.True);
        }

        [Test]
        public void TheDoubleSidedValueAndTheAlphaModeAreIntegersInTheList()
        {
            // Second Life (beta grid, 17-gltf case types-base, and b-double-*): the double-sided flag is an integer in the list, so llGetListEntryType says TYPE_INTEGER (1); Halcyon put an LSLInteger
            // object in, which the type function did not know (0), so a script that dispatched on the type saw a string "0" or "1".
            SceneObjectPart root = Rez(out _);
            Interpreter interpreter = Run(root, @"
list gGet; integer gAlphaModeType; integer gDoubleSidedType; integer gDoubleSided;
default { state_entry() {
    llSetRenderMaterial(""bark"", 0);
    llSetPrimitiveParams([PRIM_GLTF_BASE_COLOR, 0, """", """", """", """", """", """", PRIM_GLTF_ALPHA_MODE_MASK, """", TRUE]);
    gGet = llGetPrimitiveParams([PRIM_GLTF_BASE_COLOR, 0]);
    gAlphaModeType = llGetListEntryType(gGet, 6);
    gDoubleSidedType = llGetListEntryType(gGet, 8);
    gDoubleSided = llList2Integer(gGet, 8);
} }");

            Assert.That(Global(interpreter, 1), Is.EqualTo("1"), "the alpha mode is an integer");
            Assert.That(Global(interpreter, 2), Is.EqualTo("1"), "the double-sided flag is an integer (TYPE_INTEGER)");
            Assert.That(Global(interpreter, 3), Is.EqualTo("1"));
        }

        [Test]
        public void ARuleWithTheValuesAtTheEndsOfTheirRangesIsKeptAsItIs()
        {
            SceneObjectPart root = Rez(out _);
            Interpreter interpreter = Run(root, @"
list gGet;
default { state_entry() {
    llSetRenderMaterial(""bark"", 0);
    llSetPrimitiveParams([PRIM_GLTF_METALLIC_ROUGHNESS, 0, NULL_KEY, <10000.0, -10000.0, 0.0>, <1.0, -1.0, 0.0>, 3.0, 0.0, 1.0]);
    gGet = llGetPrimitiveParams([PRIM_GLTF_METALLIC_ROUGHNESS, 0]);
} }");

            Assert.That(Global(interpreter, 0), Is.EqualTo(Id(UUID.Zero) + "|<10000,-10000,0>|<1,-1,0>|3|0|1"));
            Assert.That(chat.Debug, Is.Empty);
        }

        [Test]
        public void ARuleWithFactorsBeyondTheirRangesIsClampedAndRepeatsAndOffsetsAreKeptAsGiven()
        {
            SceneObjectPart root = Rez(out _);
            Interpreter interpreter = Run(root, @"
list gGet; list gColor;
default { state_entry() {
    llSetRenderMaterial(""bark"", 0);
    llSetPrimitiveParams([PRIM_GLTF_METALLIC_ROUGHNESS, 0, NULL_KEY, <20000.0, -30000.0, 0.0>, <5.0, -5.0, 0.0>, 3.0, -1.0, 2.5]);
    gGet = llGetPrimitiveParams([PRIM_GLTF_METALLIC_ROUGHNESS, 0]);
    llSetPrimitiveParams([PRIM_GLTF_BASE_COLOR, 0, NULL_KEY, <1.0, 1.0, 0.0>, <0.0, 0.0, 0.0>, 0.0, <2.0, -2.0, 0.5>, 3.0, 9, -4.0, 7]);
    gColor = llGetPrimitiveParams([PRIM_GLTF_BASE_COLOR, 0]);
} }");

            Assert.That(Global(interpreter, 0), Is.EqualTo(Id(UUID.Zero) + "|<20000,-30000,0>|<5,-5,0>|3|0|1"), "repeats and offsets are not clamped (Second Life, beta grid: 10001, 20000 and an offset of 1.5 read back as given); the factors are");
            Assert.That(Global(interpreter, 1), Is.EqualTo(Id(UUID.Zero) + "|<1,1,0>|<0,0,0>|0|<1,0,0.5>|1|2|0|1"), "an alpha mode past 2 is 2, a cutoff and a colour are within 0 to 1; a double-sided other than zero is TRUE");
            Assert.That(chat.Debug, Is.Empty);
        }

        [Test]
        public void AnEmptyStringInASlotClearsThatOverrideAndNullKeyOverridesAnImageToNone()
        {
            SceneObjectPart root = Rez(out _);
            Interpreter interpreter = Run(root, @"
list gA; list gB; list gC;
default { state_entry() {
    llSetRenderMaterial(""bark"", 0);
    llSetPrimitiveParams([PRIM_GLTF_METALLIC_ROUGHNESS, 0, ""pebble"", <2.0, 2.0, 0.0>, <0.5, 0.5, 0.0>, 1.0, 0.25, 0.75]);
    llSetPrimitiveParams([PRIM_GLTF_METALLIC_ROUGHNESS, 0, """", """", <0.5, 0.5, 0.0>, """", 0.25, """"]);
    gA = llGetPrimitiveParams([PRIM_GLTF_METALLIC_ROUGHNESS, 0]);
    llSetPrimitiveParams([PRIM_GLTF_NORMAL, 0, NULL_KEY, """", """", """"]);
    gB = llGetPrimitiveParams([PRIM_GLTF_NORMAL, 0]);
} }");

            GltfOverride stored = OverrideOf(root, 0);
            Assert.That(stored.MetallicRoughnessTexture, Is.Null, "an empty string clears the texture override");
            Assert.That(stored.MetallicRoughnessTransform.Scale, Is.Null, "and the repeats");
            Assert.That(stored.MetallicRoughnessTransform.Offset, Is.EqualTo(new[] { 0.5f, 0.5f }), "and only what it is given in place of");
            Assert.That(stored.MetallicRoughnessTransform.Rotation, Is.Null);
            Assert.That(stored.Metallic, Is.EqualTo(0.25f));
            Assert.That(stored.Roughness, Is.Null);
            Assert.That(stored.NormalTexture, Is.EqualTo(GltfOverride.OverrideToNoTexture), "NULL_KEY is an override to no image");
            Assert.That(stored.NormalTransform, Is.Null, "an override with only empty strings is no override");
            Assert.That(Global(interpreter, 0), Is.EqualTo("|<1,1,0>|<0.5,0.5,0>|0|0.25|"), "the cleared texture and roughness read back as the empty string");
            Assert.That(Global(interpreter, 1), Is.EqualTo(Id(UUID.Zero) + "|<1,1,0>|<0,0,0>|0"), "the null key is an override to no image, and it reads back as the null key");
            Assert.That(chat.Debug, Is.Empty);
        }

        [Test]
        public void AnAllEmptyRuleLeavesNoOverrideAtAllAndAnAlphaWithoutATintMakesTheTintTheDefault()
        {
            SceneObjectPart root = Rez(out _);
            Interpreter interpreter = Run(root, @"
list gA;
default { state_entry() {
    llSetRenderMaterial(""bark"", 0);
    llSetPrimitiveParams([PRIM_GLTF_NORMAL, 0, ""pebble"", <2.0, 2.0, 0.0>, <0.0, 0.0, 0.0>, 0.0]);
    llSetPrimitiveParams([PRIM_GLTF_NORMAL, 0, """", """", """", """"]);
    llSetPrimitiveParams([PRIM_GLTF_BASE_COLOR, 0, """", """", """", """", """", 0.5, """", """", """"]);
    gA = llGetPrimitiveParams([PRIM_GLTF_BASE_COLOR, 0]);
} }");

            Assert.That(OverrideOf(root, 0).NormalTexture, Is.Null);
            Assert.That(OverrideOf(root, 0).BaseColor, Is.EqualTo(new[] { 1f, 1f, 1f, 0.5f }), "the colour and the alpha are one override: setting one gives the other its default (the wiki, llSetLinkGLTFOverrides)");
            Assert.That(Global(interpreter, 0), Is.EqualTo("|<1,1,0>|<0,0,0>|0|<1,1,1>|0.5|||"), "the tint has its default beside the alpha; the alpha mode, the cutoff and the double-sided flag are not overridden");
        }

        [Test]
        public void ARuleOnAFaceWithNoMaterialKeepsOnlyTheTextureTransformsAndIsNoError()
        {
            // Second Life (beta grid, cases n-no-material, e-no-material, m-no-material, b-no-material, o-no-material): the repeats, offsets and rotation of a rule on a face with no material are kept; the texture
            // and the factors are not (nothing reads back), and no error is in the results.
            SceneObjectPart root = Rez(out _);
            Interpreter interpreter = Run(root, @"
list gNormal; list gMetallic;
default { state_entry() {
    llSetPrimitiveParams([PRIM_GLTF_METALLIC_ROUGHNESS, 2, ""pebble"", <2.0, 3.0, 0.0>, <0.5, 0.0, 0.0>, 0.5, 0.5, 0.5]);
    gMetallic = llGetPrimitiveParams([PRIM_GLTF_METALLIC_ROUGHNESS, 2]);
    llSetLinkGLTFOverrides(LINK_THIS, 3, [OVERRIDE_GLTF_METALLIC_FACTOR, 0.25]);
    gNormal = llGetPrimitiveParams([PRIM_GLTF_NORMAL, 3]);
} }");
            GltfOverride kept = OverrideOf(root, 2);
            Assert.That(kept.MetallicRoughnessTransform.Scale, Is.EqualTo(new[] { 2f, 3f }));
            Assert.That(kept.MetallicRoughnessTransform.Offset, Is.EqualTo(new[] { 0.5f, 0f }));
            Assert.That(kept.MetallicRoughnessTransform.Rotation, Is.EqualTo(0.5f));
            Assert.That(kept.MetallicRoughnessTexture, Is.Null);
            Assert.That(kept.Metallic, Is.Null);
            Assert.That(kept.Roughness, Is.Null);
            Assert.That(Global(interpreter, 1), Is.EqualTo("|<2,3,0>|<0.5,0,0>|0.5||"));
            Assert.That(OverrideOf(root, 3), Is.Null, "a factor on a face with no material is dropped, and nothing else was given");
            Assert.That(Global(interpreter, 0), Is.EqualTo("|<1,1,0>|<0,0,0>|0"));
            Assert.That(root.Shape.GltfMaterials, Is.Empty);
            Assert.That(chat.Debug, Is.Empty);

            // ALL_SIDES reaches every face: the whole rule where there is a material, the transforms where there is not.
            world.GltfMaterials.SetMaterial(root, 1, bark, null);
            world.GltfMaterials.SetMaterial(root, 4, bark, null);
            Run(root, @"default { state_entry() {
    llSetPrimitiveParams([PRIM_GLTF_METALLIC_ROUGHNESS, ALL_SIDES, NULL_KEY, <1.0, 1.0, 0.0>, <0.0, 0.0, 0.0>, 0.0, 0.5, 0.5]);
} }");
            Assert.That(OverrideOf(root, 1).Metallic, Is.EqualTo(0.5f));
            Assert.That(OverrideOf(root, 4).Metallic, Is.EqualTo(0.5f));
            Assert.That(OverrideOf(root, 0)?.Metallic, Is.Null);
            Assert.That(OverrideOf(root, 0).MetallicRoughnessTransform, Is.Not.Null, "the transforms went to the faces with no material");
            Assert.That(chat.Debug, Is.Empty);
        }

        [Test]
        public void RemovingAMaterialKeepsTheTextureTransformsOfItsOverrideAndNothingElse()
        {
            // Second Life (beta grid, case clears-null): a null key removes the material and keeps the repeats, offsets and rotation of the face's overrides; a new material then finds them still there.
            SceneObjectPart root = Rez(out _);
            Interpreter interpreter = Run(root, @"
list gRemoved; list gAgain;
default { state_entry() {
    llSetRenderMaterial(""bark"", 0);
    llSetPrimitiveParams([PRIM_GLTF_NORMAL, 0, ""pebble"", <2.0, 3.0, 0.0>, <0.25, 0.5, 0.0>, 0.5,
                          PRIM_GLTF_METALLIC_ROUGHNESS, 0, ""pebble"", <6.0, 7.0, 0.0>, <0.375, 0.5, 0.0>, 1.5, 0.25, 0.75]);
    llSetRenderMaterial(NULL_KEY, 0);
    gRemoved = llGetPrimitiveParams([PRIM_GLTF_NORMAL, 0, PRIM_GLTF_METALLIC_ROUGHNESS, 0, PRIM_RENDER_MATERIAL, 0]);
    llSetRenderMaterial(""stone"", 0);
    gAgain = llGetPrimitiveParams([PRIM_GLTF_NORMAL, 0, PRIM_GLTF_METALLIC_ROUGHNESS, 0]);
} }");

            Assert.That(Global(interpreter, 0), Is.EqualTo("|<2,3,0>|<0.25,0.5,0>|0.5||<6,7,0>|<0.375,0.5,0>|1.5|||" + Id(UUID.Zero)), "no texture, no factors, no material: the transforms are what is left");
            Assert.That(Global(interpreter, 1), Is.EqualTo("|<2,3,0>|<0.25,0.5,0>|0.5||<6,7,0>|<0.375,0.5,0>|1.5||"), "the new material: the transforms, no texture, no factors");
            Assert.That(root.Shape.GltfMaterials.Select(m => m.Face), Is.EqualTo(new byte[] { 0 }));
            Assert.That(chat.Debug, Is.Empty);
        }

        [Test]
        public void AGetOnAllSidesAnswersEveryFaceAndAFaceThatDoesNotExistAnswersWhatAFaceWithNothingSetDoes()
        {
            SceneObjectPart root = Rez(out _);
            Interpreter interpreter = Run(root, @"
list gAll; list gNone; integer gLen;
default { state_entry() {
    llSetRenderMaterial(""bark"", 1);
    llSetPrimitiveParams([PRIM_GLTF_METALLIC_ROUGHNESS, 1, NULL_KEY, <1.0, 1.0, 0.0>, <0.0, 0.0, 0.0>, 0.0, 0.5, 0.25]);
    gAll = llGetPrimitiveParams([PRIM_GLTF_METALLIC_ROUGHNESS, ALL_SIDES]);
    gLen = llGetListLength(gAll);
    gNone = llGetPrimitiveParams([PRIM_GLTF_METALLIC_ROUGHNESS, 9]);
} }");

            Assert.That(Global(interpreter, 2), Is.EqualTo("36"), "six faces of six values");
            Assert.That(Global(interpreter, 1), Is.EqualTo("|<1,1,0>|<0,0,0>|0||"), "a face that does not exist answers a face's worth of nothing set (Second Life, beta grid)");
            Assert.That(((LSLList)interpreter.ScriptState.Globals[0]).Data.Skip(6).Take(6).Select(Show), Is.EqualTo(new[] { Id(UUID.Zero), "<1,1,0>", "<0,0,0>", "0", "0.5", "0.25" }));
        }

        [Test]
        public void ARuleTooShortOrOfTheWrongTypeIsAnErrorAndNothingChanges()
        {
            SceneObjectPart root = Rez(out _);
            Run(root, @"default { state_entry() {
    llSetRenderMaterial(""bark"", 0);
    llSetPrimitiveParams([PRIM_GLTF_NORMAL, 0, NULL_KEY, <1.0, 1.0, 0.0>]);
    llSetPrimitiveParams([PRIM_GLTF_NORMAL, 0, NULL_KEY, 7, <0.0, 0.0, 0.0>, 0.0]);
    llSetPrimitiveParams([PRIM_GLTF_METALLIC_ROUGHNESS, 0, 5, <1.0, 1.0, 0.0>, <0.0, 0.0, 0.0>, 0.0, 0.5, 0.5]);
} }");

            Assert.That(root.Shape.RenderMaterials?.GetOverrides() ?? new List<GltfOverride>(), Is.Empty);
            Assert.That(chat.Debug, Has.Count.EqualTo(3));
        }

        [Test]
        public void ATextureThatIsNeitherAnItemNorAKeyIsAnOverrideToNoImageAndTheDebugChannelHearsOfIt()
        {
            // Second Life (beta grid, cases n-tex-no-such and n-tex-material): the rule is applied and its texture reads back as the null key.
            SceneObjectPart root = Rez(out _);
            Interpreter interpreter = Run(root, @"
list gA; list gB;
default { state_entry() {
    llSetRenderMaterial(""bark"", 0);
    llSetPrimitiveParams([PRIM_GLTF_NORMAL, 0, ""no-such-texture"", <2.0, 1.0, 0.0>, <0.0, 0.0, 0.0>, 0.0]);
    gA = llGetPrimitiveParams([PRIM_GLTF_NORMAL, 0]);
    llSetPrimitiveParams([PRIM_GLTF_NORMAL, 1, ""bark"", <1.0, 1.0, 0.0>, <0.0, 0.0, 0.0>, 0.0]);
    gB = llGetPrimitiveParams([PRIM_GLTF_NORMAL, 1]);
} }");

            Assert.That(OverrideOf(root, 0).NormalTexture, Is.EqualTo(GltfOverride.OverrideToNoTexture));
            Assert.That(Global(interpreter, 0), Is.EqualTo(Id(UUID.Zero) + "|<2,1,0>|<0,0,0>|0"));
            Assert.That(chat.Debug, Has.Count.EqualTo(2), "a name that is no item of the prim, and the name of a material where a texture is wanted");
            Assert.That(chat.Debug.All(m => !m.Contains("no-such-texture")), Is.True);
        }

        // ---- llSetLinkGLTFOverrides

        [Test]
        public void EveryOverrideOfLlSetLinkGLTFOverridesSetsItsValueAndAnEmptyStringClearsIt()
        {
            SceneObjectPart root = Rez(out _);
            Run(root, @"default { state_entry() {
    llSetRenderMaterial(""bark"", ALL_SIDES);
    llSetLinkGLTFOverrides(LINK_THIS, 2, [
        OVERRIDE_GLTF_BASE_COLOR_FACTOR, <0.5, 0.25, 0.125>, OVERRIDE_GLTF_BASE_ALPHA, 0.75, OVERRIDE_GLTF_BASE_ALPHA_MODE, PRIM_GLTF_ALPHA_MODE_BLEND,
        OVERRIDE_GLTF_BASE_ALPHA_MASK, 0.3, OVERRIDE_GLTF_BASE_DOUBLE_SIDED, TRUE, OVERRIDE_GLTF_METALLIC_FACTOR, 0.2, OVERRIDE_GLTF_ROUGHNESS_FACTOR, 0.8,
        OVERRIDE_GLTF_EMISSIVE_FACTOR, <1.0, 0.0, 0.5>]);
} }");

            GltfOverride stored = OverrideOf(root, 2);
            Assert.That(stored.BaseColor, Is.EqualTo(new[] { 0.5f, 0.25f, 0.125f, 0.75f }));
            Assert.That(stored.AlphaMode, Is.EqualTo(1));
            Assert.That(stored.AlphaCutoff, Is.EqualTo(0.3f));
            Assert.That(stored.DoubleSided, Is.True);
            Assert.That(stored.Metallic, Is.EqualTo(0.2f));
            Assert.That(stored.Roughness, Is.EqualTo(0.8f));
            Assert.That(stored.Emissive, Is.EqualTo(new[] { 1f, 0f, 0.5f }));
            Assert.That(chat.Debug, Is.Empty);
            Assert.That(delays, Has.Count.EqualTo(1), "only llSetRenderMaterial slept: llSetLinkGLTFOverrides has no delay");

            Run(root, @"default { state_entry() {
    llSetLinkGLTFOverrides(LINK_THIS, 2, [OVERRIDE_GLTF_METALLIC_FACTOR, """", OVERRIDE_GLTF_EMISSIVE_FACTOR, """", OVERRIDE_GLTF_BASE_ALPHA_MODE, """"]);
} }");
            stored = OverrideOf(root, 2);
            Assert.That(stored.Metallic, Is.Null);
            Assert.That(stored.Emissive, Is.Null);
            Assert.That(stored.AlphaMode, Is.Null);
            Assert.That(stored.Roughness, Is.EqualTo(0.8f), "the rest is untouched");
            Assert.That(stored.BaseColor, Is.EqualTo(new[] { 0.5f, 0.25f, 0.125f, 0.75f }));
        }

        [Test]
        public void TheColourFactorAndTheAlphaAreOneOverrideSoSettingOneGivesTheOtherItsValueOrDefaultAndClearingOneAloneClearsBoth()
        {
            SceneObjectPart root = Rez(out _);
            Run(root, @"default { state_entry() {
    llSetRenderMaterial(""bark"", 0);
    llSetLinkGLTFOverrides(LINK_THIS, 0, [OVERRIDE_GLTF_BASE_ALPHA, 0.5]);
} }");
            Assert.That(OverrideOf(root, 0).BaseColor, Is.EqualTo(new[] { 1f, 1f, 1f, 0.5f }), "an alpha alone: the colour takes its default <1,1,1>");

            Run(root, "default { state_entry() { llSetLinkGLTFOverrides(LINK_THIS, 0, [OVERRIDE_GLTF_BASE_COLOR_FACTOR, <0.25, 0.25, 0.25>]); } }");
            Assert.That(OverrideOf(root, 0).BaseColor, Is.EqualTo(new[] { 0.25f, 0.25f, 0.25f, 0.5f }), "a colour alone: the alpha it had stays");

            Run(root, "default { state_entry() { llSetLinkGLTFOverrides(LINK_THIS, 0, [OVERRIDE_GLTF_BASE_COLOR_FACTOR, \"\"]); } }");
            Assert.That(OverrideOf(root, 0), Is.Null, "clearing the colour alone clears the pair: the face has no override left");

            Run(root, "default { state_entry() { llSetLinkGLTFOverrides(LINK_THIS, 0, [OVERRIDE_GLTF_BASE_ALPHA, 0.5]); llSetLinkGLTFOverrides(LINK_THIS, 0, [OVERRIDE_GLTF_BASE_ALPHA, \"\"]); } }");
            Assert.That(OverrideOf(root, 0), Is.Null, "and clearing the alpha alone");

            Run(root, "default { state_entry() { llSetLinkGLTFOverrides(LINK_THIS, 0, [OVERRIDE_GLTF_BASE_COLOR_FACTOR, \"\", OVERRIDE_GLTF_BASE_ALPHA, 0.7]); } }");
            Assert.That(OverrideOf(root, 0).BaseColor, Is.EqualTo(new[] { 1f, 1f, 1f, 0.7f }), "a call that clears one half and sets the other: the cleared half is its default");
        }

        [Test]
        public void LlSetLinkGLTFOverridesOnALinkAllSidesAndAFaceThatDoesNotExistFollowsTheRulesOfTheOtherFunctions()
        {
            SceneObjectPart root = Rez(out SceneObjectPart child);
            Run(root, @"default { state_entry() {
    llSetLinkRenderMaterial(LINK_SET, ""bark"", ALL_SIDES);
    llSetLinkGLTFOverrides(LINK_ALL_CHILDREN, ALL_SIDES, [OVERRIDE_GLTF_ROUGHNESS_FACTOR, 0.5]);
    llSetLinkGLTFOverrides(LINK_ROOT, 6, [OVERRIDE_GLTF_ROUGHNESS_FACTOR, 0.5]);
    llSetLinkGLTFOverrides(99, 0, [OVERRIDE_GLTF_ROUGHNESS_FACTOR, 0.5]);
} }");

            Assert.That(child.Shape.RenderMaterials.GetOverrides().Count, Is.EqualTo(6), "every face of the children");
            Assert.That(root.Shape.RenderMaterials?.GetOverrides() ?? new List<GltfOverride>(), Is.Empty, "the root was not a target, a face that does not exist and a link that does not exist fail silently");
            Assert.That(chat.Debug, Is.Empty);
        }

        [Test]
        public void LlSetLinkGLTFOverridesWithAnUnknownCodeAWrongTypeOrAMissingValueIsAnErrorAndChangesNothing()
        {
            SceneObjectPart root = Rez(out _);
            Run(root, @"default { state_entry() {
    llSetRenderMaterial(""bark"", 0);
    llSetLinkGLTFOverrides(LINK_THIS, 0, [OVERRIDE_GLTF_METALLIC_FACTOR, 0.5, 99, 1.0]);
    llSetLinkGLTFOverrides(LINK_THIS, 0, [OVERRIDE_GLTF_ROUGHNESS_FACTOR, 0.5, OVERRIDE_GLTF_EMISSIVE_FACTOR, 1.0]);
    llSetLinkGLTFOverrides(LINK_THIS, 0, [OVERRIDE_GLTF_METALLIC_FACTOR]);
} }");

            Assert.That(root.Shape.RenderMaterials?.GetOverrides() ?? new List<GltfOverride>(), Is.Empty, "the whole call is refused, not the part that was good");
            Assert.That(chat.Debug, Has.Count.EqualTo(3));
        }

        [Test]
        public void LlSetLinkGLTFOverridesOnAFaceWithNoMaterialKeepsNothingBecauseItHasNoTransforms()
        {
            // Second Life (beta grid, case o-no-material): nothing reads back. A face with no material can hold only texture transforms, and this call has none to give it.
            SceneObjectPart root = Rez(out _);
            Run(root, "default { state_entry() { llSetLinkGLTFOverrides(LINK_THIS, 0, [OVERRIDE_GLTF_METALLIC_FACTOR, 0.5]); } }");

            Assert.That(root.Shape.RenderMaterials?.GetOverrides() ?? new List<GltfOverride>(), Is.Empty);
            Assert.That(chat.Debug, Is.Empty);
        }

        [Test]
        public void ANumberThatIsNotFiniteIsAnErrorAndChangesNothing()
        {
            SceneObjectPart root = Rez(out _);
            world.GltfMaterials.SetMaterial(root, 0, bark, null);
            var api = new LSLSystemAPI(engine, root, root.LocalId, UUID.Zero);
            api.Script = new Interpreter(new MCompilerFrontend(new Errors()).Compile("default { state_entry() { } }"), new SyscallShim(call => { }));

            api.llSetLinkGLTFOverrides(ScriptBaseClass.LINK_THIS, 0, new LSLList(new List<object> { ScriptBaseClass.OVERRIDE_GLTF_METALLIC_FACTOR, float.NaN }));
            api.llSetLinkGLTFOverrides(ScriptBaseClass.LINK_THIS, 0, new LSLList(new List<object> { ScriptBaseClass.OVERRIDE_GLTF_BASE_COLOR_FACTOR, new Vector3(float.PositiveInfinity, 0, 0) }));
            api.llSetLinkPrimitiveParamsFast(ScriptBaseClass.LINK_THIS, new LSLList(new List<object> { ScriptBaseClass.PRIM_GLTF_NORMAL, 0, ScriptBaseClass.NULL_KEY, new Vector3(float.NaN, 1, 0), Vector3.Zero, 0f }));

            Assert.That(root.Shape.RenderMaterials?.GetOverrides() ?? new List<GltfOverride>(), Is.Empty);
            Assert.That(chat.Debug, Has.Count.EqualTo(3));
        }

        // ---- llIsLinkGLTFMaterial

        [Test]
        public void IsLinkGLTFMaterialSaysWhetherAFaceHasAMaterialAndForAllSidesWhetherEveryFaceDoes()
        {
            SceneObjectPart root = Rez(out SceneObjectPart child);
            world.GltfMaterials.SetMaterial(root, 1, bark, null);
            world.GltfMaterials.SetMaterial(child, -1, bark, null);
            Interpreter interpreter = Run(root, @"
list g;
default { state_entry() {
    g = [llIsLinkGLTFMaterial(LINK_THIS, 0), llIsLinkGLTFMaterial(LINK_THIS, 1), llIsLinkGLTFMaterial(LINK_THIS, ALL_SIDES), llIsLinkGLTFMaterial(2, ALL_SIDES), llIsLinkGLTFMaterial(2, 3),
         llIsLinkGLTFMaterial(2, 6), llIsLinkGLTFMaterial(LINK_ROOT, 1), llIsLinkGLTFMaterial(LINK_SET, 1), llIsLinkGLTFMaterial(LINK_ALL_CHILDREN, 1), llIsLinkGLTFMaterial(9, 0),
         llIsLinkGLTFMaterial(LINK_ALL_OTHERS, 0)];
} }");

            Assert.That(Global(interpreter, 0), Is.EqualTo("0|1|0|1|1|0|1|0|0|0|0"),
                "face 0 has none; face 1 has; not every face of the root; every face of the child; one face; a face that does not exist; the root by flag; a multi-link target is FALSE; so is a link that does not exist");
            Assert.That(delays, Is.Empty);
        }

        // ---- the apply path's invariants hold for a script

        [Test]
        public void AScriptThatWouldPushThePrimsOverridesOverTheMessageLimitGetsAnErrorAndNoFaceIsChanged()
        {
            world.GltfMaterials.FaceCountOf = part => 14;
            SceneObjectPart root = Rez(out _);
            for (int face = 0; face < 14; face++)
                world.GltfMaterials.SetMaterial(root, face, bark, null);

            Run(root, @"default { state_entry() {
    llSetPrimitiveParams([PRIM_GLTF_NORMAL, ALL_SIDES, """ + Id(moss) + @""", <1.23456789, 2.3456789, 0.0>, <0.123456789, -0.234567891, 0.0>, 0.345678912]);
    llSetPrimitiveParams([PRIM_GLTF_EMISSIVE, ALL_SIDES, """ + Id(grass) + @""", <1.23456789, 2.3456789, 0.0>, <0.123456789, -0.234567891, 0.0>, 0.345678912, <0.567891234, 0.678912345, 0.789123456>]);
    llSetPrimitiveParams([PRIM_GLTF_METALLIC_ROUGHNESS, ALL_SIDES, """ + Id(moss) + @""", <1.23456789, 2.3456789, 0.0>, <0.123456789, -0.234567891, 0.0>, 0.345678912, 0.891234567, 0.912345678]);
    llSetPrimitiveParams([PRIM_GLTF_BASE_COLOR, ALL_SIDES, """ + Id(grass) + @""", <1.23456789, 2.3456789, 0.0>, <0.123456789, -0.234567891, 0.0>, 0.345678912, <0.123456789, 0.234567891, 0.345678912>, 0.456789123, 2, 0.123456789, TRUE]);
} }");

            List<GltfOverride> stored = root.Shape.RenderMaterials.GetOverrides();
            Assert.That(GltfOverrideMessage.Fits(stored, 14), Is.True, "what is stored always fits one message");
            Assert.That(chat.Debug, Is.Not.Empty, "a script that is refused is told, on the debug channel");
            Assert.That(chat.Debug.All(m => !m.Contains(Id(moss))), Is.True);
            Assert.That(stored.Count, Is.EqualTo(14).Or.EqualTo(0), "the refused rule changed no face: all 14 or none have an override");
            if (stored.Count == 14)
                Assert.That(stored.All(o => o.Equals(WithFace(stored[0], o.Face))), Is.True, "every face holds the same override: the refused rule was applied to none of them");
        }

        private static GltfOverride WithFace(GltfOverride model, uint face)
        {
            GltfOverride copy = model.Copy();
            copy.Face = face;
            return copy;
        }

        [Test]
        public void AScriptCannotPutMoreMaterialsOnAPrimThanTheViewersCanHoldAndTheChangeIsAllFacesOrNone()
        {
            world.GltfMaterials.FaceCountOf = part => 20;
            SceneObjectPart root = Rez(out _);

            Run(root, "default { state_entry() { llSetRenderMaterial(\"bark\", ALL_SIDES); } }");

            Assert.That(root.Shape.GltfMaterials, Is.Empty, "twenty faces would be twenty materials, and a prim holds at most fourteen");
            Assert.That(chat.Debug, Has.Count.EqualTo(1));
        }

        // ---- the viewers are told, and a loop is coalesced (stage 17e)

        private MockClientAPI Observer(params SceneObjectPart[] seen)
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), Scene = world };
            ScenePresence presence = new ScenePresence(world, 256f, client) { UUID = client.AgentId, LocalId = (uint)nextLocalId++, IsChildAgent = false };
            typeof(ScenePresence).GetField("m_sceneView", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(presence, new SceneView(presence, false));
            world.SceneContents.AddScenePresence(presence);
            foreach (SceneObjectPart part in seen)
                presence.SceneView.SendPartUpdate(part, PrimUpdateFlags.FullUpdate);
            world.GltfMaterials.Flush();   // what changed before the viewer came is not what is counted
            client.GenericStreamingMessagesSent.Clear();
            return client;
        }

        [Test]
        public void AScriptsOverrideReachesAViewerThatHasThePrimAsOneMessage()
        {
            SceneObjectPart root = Rez(out _);
            world.GltfMaterials.SetMaterial(root, 0, bark, null);
            MockClientAPI viewer = Observer(root);

            Run(root, "default { state_entry() { llSetLinkGLTFOverrides(LINK_THIS, 0, [OVERRIDE_GLTF_METALLIC_FACTOR, 0.5]); } }");
            world.GltfMaterials.Flush();

            Assert.That(viewer.GenericStreamingMessagesSent.Count, Is.EqualTo(1));
            Assert.That(viewer.GenericStreamingMessagesSent[0].Method, Is.EqualTo(GltfMaterialService.OverrideMethod));
        }

        [Test]
        public void ALoopOfTwoHundredChangesFromAScriptIsOneMessageToAnObserverWithTheLastState()
        {
            SceneObjectPart root = Rez(out _);
            world.GltfMaterials.SetMaterial(root, 0, bark, null);
            MockClientAPI viewer = Observer(root);

            Run(root, @"integer i;
default { state_entry() {
    for (i = 0; i < 200; ++i)
        llSetLinkGLTFOverrides(LINK_THIS, 0, [OVERRIDE_GLTF_METALLIC_FACTOR, (float)(i % 100) / 100.0]);
} }");
            world.GltfMaterials.Flush();

            Assert.That(viewer.GenericStreamingMessagesSent.Count, Is.EqualTo(1), "one message for the prim in the interval, not one for each of 200 changes");
            Assert.That(OverrideOf(root, 0).Metallic, Is.EqualTo(0.99f).Within(0.0001f));
        }

        [Test]
        public void ASetThatChangesNothingTellsNoOneAndMarksNothing()
        {
            SceneObjectPart root = Rez(out _);
            world.GltfMaterials.SetMaterial(root, 0, bark, new GltfOverride { Metallic = 0.5f });
            MockClientAPI viewer = Observer(root);
            root.ParentGroup.HasGroupChanged = false;

            Run(root, "default { state_entry() { llSetLinkGLTFOverrides(LINK_THIS, 0, [OVERRIDE_GLTF_METALLIC_FACTOR, 0.5]); } }");
            world.GltfMaterials.Flush();

            Assert.That(viewer.GenericStreamingMessagesSent, Is.Empty);
            Assert.That(root.ParentGroup.HasGroupChanged, Is.False);
        }

        [Test]
        public void ASetMaterialFromAScriptIsSentToTheViewersWithItsExtraDataAndMarksTheObjectChanged()
        {
            SceneObjectPart root = Rez(out _);
            MockClientAPI viewer = Observer(root);
            root.ParentGroup.HasGroupChanged = false;
            int updates = root.FullUpdateCounter;

            Run(root, "default { state_entry() { llSetRenderMaterial(\"bark\", 2); } }");

            Assert.That(root.ParentGroup.HasGroupChanged, Is.True, "it is stored at the next backup");
            Assert.That(root.FullUpdateCounter, Is.GreaterThan(updates), "a full update with the extra data goes to the viewers that have the prim");
        }

        // ---- the cost of a call (brief 17 review, finding 7): one read of the store for each distinct key a call names, not one for each rule

        [Test]
        public void OneCallWithTenRenderMaterialRulesNamingOneHeldItemReadsTheStoreOnceAndTwoCallsReadItTwice()
        {
            SceneObjectPart root = Rez(out _);   // its contents hold the material item "bark"
            string rules = string.Join(", ", Enumerable.Range(0, 10).Select(i => "PRIM_RENDER_MATERIAL, " + (i % 6) + ", \"bark\""));
            long before = world.StoredMaterialReads;

            Run(root, "default { state_entry() { llSetLinkPrimitiveParamsFast(LINK_THIS, [" + rules + "]); } }");

            Assert.That(Faces(root), Is.EqualTo(string.Join(",", Enumerable.Range(0, 6).Select(f => f + ":" + bark))), "every rule was applied");
            Assert.That(world.StoredMaterialReads - before, Is.EqualTo(1), "ten rules, one item: one read of the store for the call");

            before = world.StoredMaterialReads;
            Run(root, "default { state_entry() { llSetLinkPrimitiveParamsFast(LINK_THIS, [" + rules + "]); llSetLinkPrimitiveParamsFast(LINK_THIS, [" + rules + "]); } }");

            Assert.That(world.StoredMaterialReads - before, Is.EqualTo(2), "nothing is kept across calls (rule 7): a second call reads again");
        }

        [Test]
        public void EachDistinctItemOfACallIsReadOnceAndTheLoopOfSingleCallsReadsOnceForEach()
        {
            SceneObjectPart root = Rez(out _);
            long before = world.StoredMaterialReads;

            Run(root, "default { state_entry() { llSetLinkPrimitiveParamsFast(LINK_THIS, [PRIM_RENDER_MATERIAL, 0, \"bark\", PRIM_RENDER_MATERIAL, 1, \"stone\", PRIM_RENDER_MATERIAL, 2, \"bark\", PRIM_RENDER_MATERIAL, 3, \"stone\"]); } }");

            Assert.That(world.StoredMaterialReads - before, Is.EqualTo(2), "two distinct materials in one call: two reads");
            Assert.That(Faces(root), Is.EqualTo("0:" + bark + ",1:" + stone + ",2:" + bark + ",3:" + stone));

            before = world.StoredMaterialReads;
            Run(root, "default { state_entry() { llSetRenderMaterial(\"bark\", 0); llSetRenderMaterial(\"bark\", 1); llSetLinkRenderMaterial(LINK_THIS, \"bark\", 2); } }");

            Assert.That(world.StoredMaterialReads - before, Is.EqualTo(3), "three calls, three reads");
        }
    }
}
