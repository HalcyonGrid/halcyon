using System.Collections.Generic;
using System.Linq;
using System.Text;
using Halcyon.Configuration;
using InWorldz.Testing;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.Agent.BotManager;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.Framework.Scenes.Serialization;
using OpenSim.Region.FrameworkTests;
using OpenSim.Region.ScriptEngine.Shared.ScriptBase;

using MCompilerFrontend = Halcyon.Phlox.Glue.CompilerFrontend;

namespace InWorldz.Phlox.Engine.Tests
{
    /// <summary>
    /// botOutfitAdd, botOutfitRemove and botOutfitSaveAs (HalcyonGrid/phlox#9, brief 23 item 6): the checks that need the
    /// script's own prim (the item is in it, is the prim owner's, is clothing, a body part or an object, may be copied) and
    /// what the functions return. What is stored, and the limit, are tested with the bot manager in Halcyon.Region.Tests.
    /// </summary>
    [TestFixture]
    public class BotOutfitFunctionsTests
    {
        private Scene world;
        private TestCommunicationsManager comms;
        private MockScriptEngine engine;
        private BotManager manager;
        private SceneObjectPart sop;
        private LSLSystemAPI api;

        [SetUp]
        public void Setup()
        {
            var configSource = new ConfigSource();
            configSource.AddConfig("InWorldz.Phlox");
            world = SceneHelper.CreateFullScene(9204, 1000, 1000);
            comms = (TestCommunicationsManager)world.CommsManager;
            engine = new MockScriptEngine(world, configSource);
            manager = new BotManager();
            manager.Initialize(world, new ConfigSource());

            sop = SceneUtil.RandomSOP("Root", 1);
            world.AddNewSceneObject(new SceneObjectGroup(sop), false);
            api = new LSLSystemAPI(engine, sop, 0, UUID.Random());
            var compiled = new MCompilerFrontend(new Collect(new List<string>())).Compile("default { state_entry() { } }");
            api.Script = new Halcyon.Phlox.VM.Interpreter(compiled, null);

            SaveOutfit(sop.OwnerID, "Guard");
        }

        [TearDown]
        public void Teardown()
        {
            SceneHelper.TearDownScene(world);
        }

        private void SaveOutfit(UUID owner, string name)
        {
            comms.Outfits.AddOrUpdateBotOutfit(owner, name, new AvatarAppearance(owner));
        }

        private AssetBase StoreObject(string name = "Wings")
        {
            SceneObjectPart part = SceneUtil.RandomSOP(name, 1);
            part.BaseMask = part.OwnerMask = part.NextOwnerMask = (uint)PermissionMask.All;
            var asset = new AssetBase(UUID.Random(), name)
            {
                Type = (sbyte)AssetType.Object,
                Data = Utils.StringToBytes(SceneObjectSerializer.ToOriginalXmlFormat(new SceneObjectGroup(part), StopScriptReason.None)),
            };
            world.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.InternalRequest());
            return asset;
        }

        private TaskInventoryItem AddItem(SceneObjectPart prim, string name, AssetType type, UUID asset, UUID? owner = null, uint? permissions = null)
        {
            var item = new TaskInventoryItem
            {
                ItemID = UUID.Random(),
                Name = name,
                AssetID = asset,
                OwnerID = owner ?? prim.OwnerID,
                Type = (int)type,
                InvType = (int)(type == AssetType.Object ? InventoryType.Object : type == AssetType.Notecard ? InventoryType.Notecard : InventoryType.Wearable),
                BasePermissions = 0x7FFFFFFF,
                CurrentPermissions = permissions ?? 0x7FFFFFFF,
                NextPermissions = 0x7FFFFFFF,
            };
            prim.Inventory.AddInventoryItem(item, false, false);
            return item;
        }

        private TaskInventoryItem AddObject(string name = "Wings", UUID? owner = null, uint? permissions = null)
        {
            return AddItem(sop, name, AssetType.Object, StoreObject(name).FullID, owner, permissions);
        }

        private List<AvatarAttachment> Attachments(UUID owner, string outfit = "Guard")
        {
            return comms.Outfits.GetBotOutfit(owner, outfit).GetAttachments();
        }

        [Test]
        public void AnObjectOfThePrimsInventoryIsAddedByItsAssetAndStaysWhereItIs()
        {
            TaskInventoryItem item = AddObject();
            int itemsBefore = sop.TaskInventory.Count;

            int result = api.BotOutfitAddCore("Guard", "Wings", 6, out string reason);

            Assert.That(result, Is.EqualTo(ScriptBaseClass.BOT_SUCCESS), reason);
            AvatarAttachment added = Attachments(sop.OwnerID).Single();
            Assert.That(added.Source, Is.EqualTo(AvatarAttachment.SourcePrimAsset));
            Assert.That(added.AssetID, Is.EqualTo(item.AssetID));
            Assert.That(added.Name, Is.EqualTo("Wings"));
            Assert.That(added.AttachPoint, Is.EqualTo(6));
            Assert.That(sop.TaskInventory.Count, Is.EqualTo(itemsBefore), "nothing is copied, moved or taken from the prim");
            Assert.That(sop.TaskInventory.ContainsKey(item.ItemID), Is.True);
        }

        [Test]
        public void AWriteTheStoreRefusesIsBotErrorNotSuccess()
        {
            AddObject();
            comms.Outfits.FailNextWrites = 1;

            int result = api.BotOutfitAddCore("Guard", "Wings", 6, out string reason);

            Assert.That(result, Is.EqualTo(ScriptBaseClass.BOT_ERROR), "nothing was stored: the script must not be told it was");
            Assert.That(reason, Does.Contain("could not be stored"));
            Assert.That(Attachments(sop.OwnerID), Is.Empty);
        }

        [Test]
        public void ANoCopyItemIsRefused()
        {
            AddObject("Sealed", permissions: 0x7FFFFFFF & ~(uint)PermissionMask.Copy);

            int result = api.BotOutfitAddCore("Guard", "Sealed", 6, out string reason);

            Assert.That(result, Is.EqualTo(ScriptBaseClass.BOT_ERROR));
            Assert.That(reason, Does.Contain("copied"));
            Assert.That(Attachments(sop.OwnerID), Is.Empty);
        }

        [Test]
        public void AnItemOfAnotherOwnerIsRefused()
        {
            AddObject("Borrowed", owner: UUID.Random());

            int result = api.BotOutfitAddCore("Guard", "Borrowed", 6, out string reason);

            Assert.That(result, Is.EqualTo(ScriptBaseClass.BOT_ERROR));
            Assert.That(reason, Does.Contain("not owned by the owner"));
            Assert.That(Attachments(sop.OwnerID), Is.Empty);
        }

        [Test]
        public void AnItemOfAnotherLinkOfTheObjectIsNotFound()
        {
            SceneObjectPart child = SceneUtil.RandomSOP("Child", 2);
            child.OwnerID = sop.OwnerID;
            sop.ParentGroup.AddPart(child);
            AddItem(child, "Wings", AssetType.Object, StoreObject().FullID);

            int result = api.BotOutfitAddCore("Guard", "Wings", 6, out string reason);

            Assert.That(result, Is.EqualTo(ScriptBaseClass.BOT_NOT_FOUND), "only the script's own prim");
            Assert.That(reason, Does.Contain("Wings"));
            Assert.That(Attachments(sop.OwnerID), Is.Empty);
        }

        [Test]
        public void AnItemThatIsNotThereIsNotFound()
        {
            int result = api.BotOutfitAddCore("Guard", "Nothing", 6, out string reason);

            Assert.That(result, Is.EqualTo(ScriptBaseClass.BOT_NOT_FOUND));
            Assert.That(reason, Does.Contain("Nothing"));
        }

        [TestCase(AssetType.Notecard)]
        [TestCase(AssetType.LSLText)]
        [TestCase(AssetType.Texture)]
        public void OnlyObjectsAreAccepted(AssetType type)
        {
            AddItem(sop, "Other", type, UUID.Random());

            int result = api.BotOutfitAddCore("Guard", "Other", 6, out string reason);

            Assert.That(result, Is.EqualTo(ScriptBaseClass.BOT_ERROR));
            Assert.That(reason, Does.Contain("not an object"));
        }

        [Test]
        public void AnOutfitTheOwnerDoesNotHaveIsNotFoundWhoeverElseHasItByThatName()
        {
            UUID stranger = UUID.Random();
            SaveOutfit(stranger, "Parade");
            AddObject();

            int result = api.BotOutfitAddCore("Parade", "Wings", 6, out string reason);

            Assert.That(result, Is.EqualTo(ScriptBaseClass.BOT_NOT_FOUND));
            Assert.That(reason, Does.Contain("outfit"));
            Assert.That(Attachments(stranger, "Parade"), Is.Empty, "another owner's outfit is not touched");
        }

        [TestCase(AssetType.Clothing)]
        [TestCase(AssetType.Bodypart)]
        public void ClothingAndBodyPartsAreRefusedBecauseNothingBakesThemForABot(AssetType type)
        {
            // a success that changes nothing a viewer shows would mislead the script's author (owner's decision, 2026-11-16)
            var wearable = new AssetBase(UUID.Random(), "shirt") { Type = (sbyte)type, Data = Encoding.UTF8.GetBytes("LLWearable version 22\nshirt\n\ntype 4\nparameters 0\n") };
            world.CommsManager.AssetCache.AddAsset(wearable, AssetRequestInfo.InternalRequest());
            AddItem(sop, "Shirt", type, wearable.FullID);
            int writes = comms.Outfits.Writes;

            int result = api.BotOutfitAddCore("Guard", "Shirt", 0, out string reason);

            Assert.That(result, Is.EqualTo(ScriptBaseClass.BOT_ERROR));
            Assert.That(reason, Does.Contain("baked textures").And.Contain("not supported"));
            Assert.That(comms.Outfits.Writes, Is.EqualTo(writes));
            Assert.That(comms.Outfits.GetBotOutfit(sop.OwnerID, "Guard").GetWearableOfType(AvatarWearable.SHIRT).AssetID, Is.Not.EqualTo(wearable.FullID), "the outfit's shirt is not the one refused");
        }

        [Test]
        public void TheOutfitKeepsWorkingWhenTheItemIsDeletedFromThePrim()
        {
            TaskInventoryItem item = AddObject();
            api.BotOutfitAddCore("Guard", "Wings", 6, out _);

            sop.Inventory.RemoveInventoryItem(item.ItemID);

            Assert.That(sop.TaskInventory.ContainsKey(item.ItemID), Is.False);
            Assert.That(Attachments(sop.OwnerID).Single().AssetID, Is.EqualTo(item.AssetID), "the outfit holds the asset, not the item");
        }

        [Test]
        public void TheOutfitIsAddedToByNameAgainAndReplacesTheEarlierOne()
        {
            AddObject();
            api.BotOutfitAddCore("Guard", "Wings", 6, out _);

            int again = api.BotOutfitAddCore("Guard", "Wings", 7, out string reason);

            Assert.That(again, Is.EqualTo(ScriptBaseClass.BOT_SUCCESS), reason);
            Assert.That(Attachments(sop.OwnerID).Single().AttachPoint, Is.EqualTo(7));
        }

        [Test]
        public void AnAttachmentIsRemovedByNameAndNeedsNoItemInThePrim()
        {
            TaskInventoryItem item = AddObject();
            api.BotOutfitAddCore("Guard", "Wings", 6, out _);
            sop.Inventory.RemoveInventoryItem(item.ItemID);

            int result = api.BotOutfitRemoveCore("Guard", "Wings", out string reason);

            Assert.That(result, Is.EqualTo(ScriptBaseClass.BOT_SUCCESS), reason);
            Assert.That(Attachments(sop.OwnerID), Is.Empty);
        }

        [Test]
        public void RemovingWhatIsNotInTheOutfitIsNotFound()
        {
            Assert.That(api.BotOutfitRemoveCore("Guard", "Wings", out string reason), Is.EqualTo(ScriptBaseClass.BOT_NOT_FOUND));
            Assert.That(api.BotOutfitRemoveCore("Nobody", "Wings", out _), Is.EqualTo(ScriptBaseClass.BOT_NOT_FOUND));
            Assert.That(reason, Does.Contain("Wings"));
        }

        [Test]
        public void AnotherOwnersOutfitCannotBeRemovedFrom()
        {
            UUID stranger = UUID.Random();
            comms.Outfits.AddOrUpdateBotOutfit(stranger, "Parade", AppearanceWithWings(stranger));

            int result = api.BotOutfitRemoveCore("Parade", "Wings", out _);

            Assert.That(result, Is.EqualTo(ScriptBaseClass.BOT_NOT_FOUND));
            Assert.That(Attachments(stranger, "Parade"), Has.Count.EqualTo(1));
        }

        private static AvatarAppearance AppearanceWithWings(UUID owner)
        {
            var appearance = new AvatarAppearance(owner);
            appearance.SetAttachments(new List<AvatarAttachment>
            {
                new AvatarAttachment(6, UUID.Random(), UUID.Random()) { Source = AvatarAttachment.SourcePrimAsset, Name = "Wings" },
            });
            return appearance;
        }

        [Test]
        public void SavingAsNeedsABotIdThatIsAKeyAndABotThatIsThere()
        {
            Assert.That(api.BotOutfitSaveAsCore("not a key", "Copy", out string reason), Is.EqualTo(ScriptBaseClass.BOT_ERROR));
            Assert.That(reason, Is.Null);
            Assert.That(api.BotOutfitSaveAsCore(UUID.Zero.ToString(), "Copy", out _), Is.EqualTo(ScriptBaseClass.BOT_ERROR));

            int unknown = api.BotOutfitSaveAsCore(UUID.Random().ToString(), "Copy", out string unknownReason);

            Assert.That(unknown, Is.EqualTo(ScriptBaseClass.BOT_NOT_FOUND));
            Assert.That(unknownReason, Does.Contain("bot"));
            Assert.That(comms.Outfits.GetBotOutfitsByOwner(sop.OwnerID), Is.EqualTo(new[] { "Guard" }));
        }

        [Test]
        public void TheFunctionsHandBackTheirResultToTheScript()
        {
            AddObject();

            api.botOutfitAdd("Guard", "Wings", 6);
            api.botOutfitRemove("Guard", "Wings");
            api.botOutfitSaveAs("not a key", "Copy");

            Assert.That(engine.SysReturns.Select(r => r.Value), Is.EqualTo(new object[] { ScriptBaseClass.BOT_SUCCESS, ScriptBaseClass.BOT_SUCCESS, ScriptBaseClass.BOT_ERROR }),
                "an int every time, so the script always gets a value");
        }

        [Test]
        public void TheFunctionsCompileAsIntegers()
        {
            string source = "default { state_entry() { integer a = botOutfitAdd(\"Guard\", \"Wings\", ATTACH_BACK); integer b = botOutfitRemove(\"Guard\", \"Wings\"); " +
                "integer c = botOutfitSaveAs((key)\"00000000-0000-0000-0000-000000000001\", \"Copy\"); if (a == BOT_SUCCESS || b == BOT_NOT_FOUND || c == BOT_ERROR) { } } }";
            var errors = new List<string>();

            Assert.That(new MCompilerFrontend(new Collect(errors)).Compile(source), Is.Not.Null, string.Join("; ", errors));
        }

        [Test]
        public void ABadSignatureDoesNotCompile()
        {
            var errors = new List<string>();

            Assert.That(new MCompilerFrontend(new Collect(errors)).Compile("default { state_entry() { botOutfitAdd(\"Guard\", \"Wings\"); } }"), Is.Null);
            Assert.That(errors, Is.Not.Empty);
        }

        private sealed class Collect : Halcyon.Phlox.Types.ILSLListener
        {
            private readonly List<string> errors;
            public Collect(List<string> errors) { this.errors = errors; }
            public void Info(string message) { }
            public void Error(string message) { errors.Add(message); }
            public bool HasErrors() { return errors.Count > 0; }
            public void CompilationFinished() { }
        }
    }
}
