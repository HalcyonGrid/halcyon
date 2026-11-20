using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halcyon.Configuration;
using Halcyon.Data;
using Halcyon.Framework.Communications.Cache;
using Halcyon.InventoryServer.Tests;
using LibreMetaverse;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The outfit a new account is dressed in (handoff brief 49): <see cref="DefaultOutfit"/> over an in-memory inventory store and a library read from files,
    /// the shipped library and library folders written for the test. The same class runs for every way an account is made (the integration tests make accounts through
    /// the real user data layer and the real store).
    /// </summary>
    [TestFixture]
    public class DefaultOutfitTests
    {
        private string m_dir;
        private MemoryInventoryStorage m_store;
        private UUID m_owner;
        private Dictionary<UUID, AvatarAppearance> m_appearances;
        private LogWatch m_log;

        [SetUp]
        public void Set()
        {
            m_dir = Path.Combine(Path.GetTempPath(), "b49-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_dir);
            m_store = new MemoryInventoryStorage();
            m_owner = UUID.Random();
            m_appearances = new Dictionary<UUID, AvatarAppearance>();
            foreach (InventoryFolderBase folder in InventorySkeleton.Create(m_owner))
                m_store.CreateFolder(folder);
            m_log = new LogWatch();
        }

        [TearDown]
        public void Clean()
        {
            m_log.Dispose();
            try { Directory.Delete(m_dir, true); } catch (IOException) { }
        }

        // ---- the library of a test ----

        private sealed class Spec
        {
            public string Name = "Plain";
            public int Type;
            public int AssetType = 13;
            public int InvType = 18;
            public string Asset;
            public string Folder = "Mine";
            public string Extra = "";
        }

        private static readonly UUID OutfitsFolder = UUID.Parse("49b00000-0000-0000-0000-000000000001");
        private static readonly UUID MineFolder = UUID.Parse("49b00000-0000-0000-0000-000000000002");
        private static readonly UUID SubFolder = UUID.Parse("49b00000-0000-0000-0000-000000000003");
        private static readonly UUID DeepFolder = UUID.Parse("49b00000-0000-0000-0000-000000000004");

        private static UUID FolderId(string name)
        {
            switch (name)
            {
                case "Outfits": return OutfitsFolder;
                case "Mine": return MineFolder;
                case "Sub": return SubFolder;
                case "Deep": return DeepFolder;
                default: throw new ArgumentException(name);
            }
        }

        private static Spec Body(int type, string name) => new Spec { Name = name, Type = type, AssetType = 13, Asset = AssetFor(type) };

        private static Spec Clothes(int type, string name) => new Spec { Name = name, Type = type, AssetType = 5, Asset = AssetFor(type) };

        private static string AssetFor(int type) => "49c00000-0000-0000-0000-00000000000" + type.ToString("x");

        private static List<Spec> Complete()
        {
            return new List<Spec> { Body(0, "Shape"), Body(1, "Skin"), Body(2, "Hair"), Body(3, "Eyes"), Clothes(4, "Shirt"), Clothes(5, "Pants") };
        }

        private DefaultOutfit WriteLibrary(IEnumerable<Spec> specs, string folderPath = "Outfits/Mine", bool sub = false, bool deep = false)
        {
            string folders = "<Nini>\n"
                + Section("Outfits", OutfitsFolder, "00000112-000f-0000-0000-000100bba000", "Outfits")
                + Section("Mine", MineFolder, OutfitsFolder.ToString(), "Mine")
                + (sub ? Section("Sub", SubFolder, MineFolder.ToString(), "Sub") : "")
                + (deep ? Section("Deep", DeepFolder, SubFolder.ToString(), "Deep") : "")
                + "</Nini>";
            string items = "<Nini>\n";
            int n = 0;
            foreach (Spec s in specs)
            {
                items += "<Section Name=\"i" + (n++) + "\">"
                    + "<Key Name=\"inventoryID\" Value=\"49d00000-0000-0000-0000-" + n.ToString("x12") + "\"/>"
                    + (s.Asset == null ? "" : "<Key Name=\"assetID\" Value=\"" + s.Asset + "\"/>")
                    + "<Key Name=\"folderID\" Value=\"" + FolderId(s.Folder) + "\"/>"
                    + "<Key Name=\"name\" Value=\"" + s.Name + "\"/><Key Name=\"description\" Value=\"d " + s.Name + "\"/>"
                    + "<Key Name=\"assetType\" Value=\"" + s.AssetType + "\"/><Key Name=\"inventoryType\" Value=\"" + s.InvType + "\"/>"
                    + "<Key Name=\"flags\" Value=\"" + s.Type + "\"/>" + s.Extra + "</Section>\n";
            }
            items += "</Nini>";
            File.WriteAllText(Path.Combine(m_dir, "folders.xml"), folders);
            File.WriteAllText(Path.Combine(m_dir, "items.xml"), items);
            File.WriteAllText(Path.Combine(m_dir, "Libraries.xml"),
                "<Nini><Section Name=\"t\"><Key Name=\"foldersFile\" Value=\"folders.xml\"/><Key Name=\"itemsFile\" Value=\"items.xml\"/></Section></Nini>");
            return DefaultOutfit.FromLibraryFiles(Path.Combine(m_dir, "Libraries.xml"), "Library", folderPath);
        }

        private static string Section(string name, UUID id, string parent, string folderName)
        {
            return "<Section Name=\"" + name + "\"><Key Name=\"folderID\" Value=\"" + id + "\"/><Key Name=\"parentFolderID\" Value=\"" + parent
                + "\"/><Key Name=\"name\" Value=\"" + folderName + "\"/><Key Name=\"type\" Value=\"-1\"/></Section>\n";
        }

        private DefaultOutfitResult Apply(DefaultOutfit outfit)
        {
            return outfit.Apply(m_owner, m_store,
                id => m_appearances.TryGetValue(id, out AvatarAppearance a) ? a : null,
                (id, a) => m_appearances[id] = a);
        }

        // ---- the store ----

        private InventoryFolderBase Skel(FolderType type)
        {
            return m_store.GetTopLevelFolders(m_owner).Single(f => f.Type == (short)type);
        }

        private List<InventoryItemBase> In(FolderType type) => m_store.ItemsIn(Skel(type).ID);

        private int AllItems() => m_store.GetAllFolders(m_owner).Sum(f => m_store.ItemsIn(f.ID).Count);

        // ---- what a dressed account is ----

        [Test]
        public void TheShippedLibrarysDefaultOutfitDressesAFreshAccountInTheRightFoldersWithLinksAndAnAppearance()
        {
            string bin = Bin();
            DefaultOutfit outfit = DefaultOutfit.FromLibraryFiles(Path.Combine(bin, "inventory", "Libraries.xml"), "Library", DefaultOutfit.ShippedFolder);

            DefaultOutfitResult result = Apply(outfit);

            Assert.That(result.Outcome, Is.EqualTo(DefaultOutfitOutcome.Applied), result.Message);
            Assert.That(result.ItemsCopied, Is.EqualTo(6));

            List<InventoryItemBase> body = In(FolderType.BodyPart);
            List<InventoryItemBase> clothing = In(FolderType.Clothing);
            Assert.That(body.Select(i => (int)i.Flags), Is.EquivalentTo(new[] { 0, 1, 2, 3 }));
            Assert.That(clothing.Select(i => (int)i.Flags), Is.EquivalentTo(new[] { 4, 5 }));

            LibraryRootFolder library = new LibraryRootFolder(Path.Combine(bin, "inventory", "Libraries.xml"), "Library");
            HashSet<UUID> libraryIds = new HashSet<UUID>(library.RequestSelfAndDescendentFolders().Values.SelectMany(f => f.Items).Select(i => i.ID));
            foreach (InventoryItemBase item in body.Concat(clothing))
            {
                Assert.That(item.Owner, Is.EqualTo(m_owner));
                Assert.That(libraryIds, Does.Not.Contain(item.ID), "a new item id, not the library's");
                Assert.That(item.CreatorId, Is.EqualTo(LibraryRootFolder.OwnerId.ToString()), "the library's creator is kept");
                Assert.That(item.AssetID, Is.Not.EqualTo(UUID.Zero));
                Assert.That(item.InvType, Is.EqualTo((int)InventoryType.Wearable));
                uint wanted = (uint)(PermissionMask.Copy | PermissionMask.Modify | PermissionMask.Transfer);
                Assert.That(item.CurrentPermissions & wanted, Is.EqualTo(wanted));
                Assert.That(item.BasePermissions & wanted, Is.EqualTo(wanted));
                Assert.That(item.EveryOnePermissions, Is.EqualTo(0u));
            }

            // The Current Outfit folder links to each worn item (a link's AssetID is the item's id), and so does one folder of My Outfits.
            List<InventoryItemBase> cof = In(FolderType.CurrentOutfit);
            Assert.That(cof, Has.Count.EqualTo(6));
            Assert.That(cof.All(l => l.AssetType == (int)AssetType.Link && l.InvType == (int)InventoryType.Wearable && l.Owner == m_owner), Is.True);
            Assert.That(cof.Select(l => l.AssetID), Is.EquivalentTo(body.Concat(clothing).Select(i => i.ID)));
            InventoryFolderBase outfitFolder = m_store.FoldersIn(Skel(FolderType.MyOutfits).ID).Single();
            Assert.That(outfitFolder.Name, Is.EqualTo("Default"));
            Assert.That(outfitFolder.Type, Is.EqualTo((short)FolderType.Outfit));
            List<InventoryItemBase> outfitLinks = m_store.ItemsIn(outfitFolder.ID);
            Assert.That(outfitLinks.Select(l => l.AssetID), Is.EquivalentTo(cof.Select(l => l.AssetID)));
            Assert.That(outfitLinks.Select(l => l.ID).Intersect(cof.Select(l => l.ID)), Is.Empty, "links of their own");
            Assert.That(cof.Select(l => (int)l.Flags), Is.EquivalentTo(new[] { 0, 1, 2, 3, 4, 5 }), "a link carries the wearable type of what it links");

            // The appearance: serial 1, the wearables are the new items with the library's assets.
            AvatarAppearance appearance = m_appearances[m_owner];
            Assert.That(appearance.Owner, Is.EqualTo(m_owner));
            Assert.That(appearance.Serial, Is.EqualTo(1));
            foreach (InventoryItemBase item in body.Concat(clothing))
            {
                AvatarWearable wearable = appearance.GetWearableOfType((int)item.Flags);
                Assert.That(wearable.ItemID, Is.EqualTo(item.ID));
                Assert.That(wearable.AssetID, Is.EqualTo(item.AssetID));
            }
            Assert.That(appearance.GetWearableOfType(AvatarWearable.SHOES).ItemID, Is.EqualTo(UUID.Zero));
            Assert.That(appearance.GetWearables().Select(w => w.ItemID), Does.Not.Contain(AvatarWearable.DEFAULT_BODY_ITEM));
        }

        [Test]
        public void AnItemThePermissionsOfWhichTheLibraryRestrictsIsCopiedWithNoMoreThanTheLibrarySays()
        {
            List<Spec> specs = Complete();
            // copy and move only (no modify, no transfer): 0x8000 copy? the masks are the protocol's: copy 0x8000, modify 0x4000, transfer 0x2000, move 0x80000
            uint copyMove = (uint)(PermissionMask.Copy | PermissionMask.Move);
            specs[4].Extra = "<Key Name=\"currentPermissions\" Value=\"" + copyMove + "\"/><Key Name=\"basePermissions\" Value=\"" + copyMove + "\"/>";

            Assert.That(Apply(WriteLibrary(specs)).Outcome, Is.EqualTo(DefaultOutfitOutcome.Applied));

            InventoryItemBase shirt = In(FolderType.Clothing).Single(i => i.Flags == 4);
            Assert.That(shirt.CurrentPermissions, Is.EqualTo(copyMove));
            Assert.That(shirt.BasePermissions, Is.EqualTo(copyMove));
        }

        private static string Perms(uint b, uint c, uint n, uint g, uint e)
        {
            return "<Key Name=\"basePermissions\" Value=\"" + b + "\"/><Key Name=\"currentPermissions\" Value=\"" + c + "\"/><Key Name=\"nextPermissions\" Value=\"" + n
                + "\"/><Key Name=\"groupPermissions\" Value=\"" + g + "\"/><Key Name=\"everyonePermissions\" Value=\"" + e + "\"/>";
        }

        [Test]
        public void TheOwnersCurrentRightsAreNeverBeyondTheBaseRightsOfTheLibraryItem()
        {
            List<Spec> specs = Complete();
            uint copy = (uint)PermissionMask.Copy;
            specs[4].Extra = Perms(copy, (uint)PermissionMask.All, (uint)PermissionMask.All, 0, 0);

            Assert.That(Apply(WriteLibrary(specs)).Outcome, Is.EqualTo(DefaultOutfitOutcome.Applied));

            InventoryItemBase shirt = In(FolderType.Clothing).Single(i => i.Flags == 4);
            Assert.That(shirt.BasePermissions, Is.EqualTo(copy));
            Assert.That(shirt.CurrentPermissions, Is.EqualTo(copy), "current is clipped to base");
        }

        [Test]
        public void NoPermissionBitOutsideCopyModifyTransferAndMoveSurvivesInTheCopyAndGroupAndEveryoneGetNothing()
        {
            List<Spec> specs = Complete();
            foreach (Spec s in specs)
                s.Extra = Perms(0xFFFFFFFF, 0xFFFFFFFF, 0xFFFFFFFF, 0xFFFFFFFF, 0xFFFFFFFF);
            uint allowed = (uint)(PermissionMask.Copy | PermissionMask.Modify | PermissionMask.Transfer | PermissionMask.Move);

            Assert.That(Apply(WriteLibrary(specs)).Outcome, Is.EqualTo(DefaultOutfitOutcome.Applied));

            List<InventoryItemBase> copies = In(FolderType.BodyPart).Concat(In(FolderType.Clothing)).ToList();
            Assert.That(copies, Has.Count.EqualTo(6));
            foreach (InventoryItemBase item in copies)
            {
                Assert.That(item.BasePermissions, Is.EqualTo(allowed), item.Name + " base");
                Assert.That(item.CurrentPermissions, Is.EqualTo(allowed), item.Name + " current");
                Assert.That(item.NextPermissions, Is.EqualTo(allowed), item.Name + " next");
                Assert.That(item.GroupPermissions, Is.EqualTo(0u), item.Name + " group");
                Assert.That(item.EveryOnePermissions, Is.EqualTo(0u), item.Name + " everyone");
                Assert.That(item.BasePermissions & (uint)PermissionMask.Export, Is.EqualTo(0u), "no export right");
            }
        }

        [Test]
        public void TheNextOwnersRightsOfTheCopyAreWhatTheLibrarySaysAndNoMore()
        {
            List<Spec> specs = Complete();
            uint copyTransfer = (uint)(PermissionMask.Copy | PermissionMask.Transfer);
            specs[4].Extra = Perms((uint)(PermissionMask.All | PermissionMask.Export), (uint)(PermissionMask.All | PermissionMask.Export), copyTransfer | (uint)PermissionMask.Export, 0, 0);

            Assert.That(Apply(WriteLibrary(specs)).Outcome, Is.EqualTo(DefaultOutfitOutcome.Applied));

            Assert.That(In(FolderType.Clothing).Single(i => i.Flags == 4).NextPermissions, Is.EqualTo(copyTransfer));
        }

        [Test]
        public void TheNextOwnersRightsOfTheCopyAreNeverBeyondTheBaseRightsOfTheLibraryItem()
        {
            // A library file that lists a next-owner mask the item's base does not hold (ADR inventory/0005 point 7).
            List<Spec> specs = Complete();
            uint copyTransfer = (uint)(PermissionMask.Copy | PermissionMask.Transfer);
            specs[4].Extra = Perms(copyTransfer, copyTransfer, (uint)PermissionMask.All, 0, 0);

            Assert.That(Apply(WriteLibrary(specs)).Outcome, Is.EqualTo(DefaultOutfitOutcome.Applied));

            InventoryItemBase shirt = In(FolderType.Clothing).Single(i => i.Flags == 4);
            Assert.That(shirt.BasePermissions, Is.EqualTo(copyTransfer));
            Assert.That(shirt.NextPermissions, Is.EqualTo(copyTransfer), "next is clipped to the library item's base");
        }

        [Test]
        public void ASecondApplyToTheSameAccountAddsNothing()
        {
            DefaultOutfit outfit = WriteLibrary(Complete());
            Assert.That(Apply(outfit).Outcome, Is.EqualTo(DefaultOutfitOutcome.Applied));
            int items = AllItems();
            int folders = m_store.GetAllFolders(m_owner).Count;

            DefaultOutfitResult second = Apply(outfit);

            Assert.That(second.Outcome, Is.EqualTo(DefaultOutfitOutcome.AlreadyDressed));
            Assert.That(AllItems(), Is.EqualTo(items));
            Assert.That(m_store.GetAllFolders(m_owner), Has.Count.EqualTo(folders));
            Assert.That(m_log.Text(), Does.Not.Contain("WARN"));
        }

        [Test]
        public void AnAccountThatHasAnAppearanceIsLeftAsItIs()
        {
            AvatarAppearance own = new AvatarAppearance(m_owner) { Serial = 9 };
            m_appearances[m_owner] = own;

            DefaultOutfitResult result = Apply(WriteLibrary(Complete()));

            Assert.That(result.Outcome, Is.EqualTo(DefaultOutfitOutcome.AlreadyDressed));
            Assert.That(AllItems(), Is.EqualTo(0));
            Assert.That(m_appearances[m_owner], Is.SameAs(own));
            Assert.That(m_appearances[m_owner].Serial, Is.EqualTo(9));
        }

        [Test]
        public void AnAccountThatAlreadyWearsAnItemIsLeftAsItIs()
        {
            InventoryItemBase worn = new InventoryItemBase { ID = UUID.Random(), Owner = m_owner, Folder = Skel(FolderType.CurrentOutfit).ID, Name = "worn", AssetType = (int)AssetType.Link, InvType = 18 };
            m_store.CreateItem(worn);

            DefaultOutfitResult result = Apply(WriteLibrary(Complete()));

            Assert.That(result.Outcome, Is.EqualTo(DefaultOutfitOutcome.AlreadyDressed));
            Assert.That(AllItems(), Is.EqualTo(1));
            Assert.That(m_appearances, Is.Empty);
        }

        // ---- the setting ----

        [Test]
        public void TheSettingUnsetIsTheShippedFolderEmptyIsNoneAndAPathIsKept()
        {
            Assert.That(DefaultOutfit.ParseSetting(null), Is.EqualTo("Initial Outfits/Default"));
            Assert.That(DefaultOutfit.ParseSetting(Section("a=b")), Is.EqualTo("Initial Outfits/Default"), "another key says nothing about this one");
            Assert.That(DefaultOutfit.ParseSetting(Section("default_outfit=")), Is.Null);
            Assert.That(DefaultOutfit.ParseSetting(Section("default_outfit=  ")), Is.Null);
            Assert.That(DefaultOutfit.ParseSetting(Section("default_outfit=Initial Outfits/Mine")), Is.EqualTo("Initial Outfits/Mine"));
        }

        [TestCase("a//b")]
        [TestCase("/a")]
        [TestCase("a/")]
        [TestCase("a/../b")]
        [TestCase("a/./b")]
        [TestCase("a/ b")]
        [TestCase("a/b/c/d/e")]
        [TestCase("a\tb/c")]
        public void ABadPathStopsTheStartNamingTheSetting(string value)
        {
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => DefaultOutfit.ParseValue(value));
            Assert.That(e.Message, Does.Contain("[Library] default_outfit"));
        }

        private static IConfig Section(string keyValue)
        {
            ConfigSource source = new ConfigSource();
            IConfig config = source.AddConfig("Library");
            string[] parts = keyValue.Split('=');
            config.Set(parts[0], parts[1]);
            return config;
        }

        // ---- every way it cannot be applied is soft ----

        private void AssertUndressed(DefaultOutfitResult result, DefaultOutfitOutcome outcome, string mentions)
        {
            Assert.That(result.Outcome, Is.EqualTo(outcome), result.Message);
            Assert.That(result.Message, Does.Contain("[Library] default_outfit"));
            Assert.That(result.Message, Does.Contain(mentions));
            Assert.That(m_appearances, Is.Empty, "no appearance is written for an undressed account");
            Assert.That(m_log.Warnings(), Has.Count.EqualTo(1), "one warning");
            Assert.That(m_log.Warnings()[0], Does.Contain("[Library] default_outfit"));
        }

        [Test]
        public void AMissingLibraryFolderIsOneWarningAndAnUndressedAccount()
        {
            DefaultOutfitResult result = Apply(WriteLibrary(Complete(), "Outfits/Nope"));

            AssertUndressed(result, DefaultOutfitOutcome.Refused, "Outfits/Nope");
            Assert.That(AllItems(), Is.EqualTo(0));
        }

        [Test]
        public void ALibraryWhoseFilesAreNotThereIsTheSameWarning()
        {
            DefaultOutfit outfit = DefaultOutfit.FromLibraryFiles(Path.Combine(m_dir, "nothing", "Libraries.xml"), "Library", "Initial Outfits/Default");

            AssertUndressed(Apply(outfit), DefaultOutfitOutcome.Refused, "Initial Outfits/Default");
            Assert.That(AllItems(), Is.EqualTo(0));
        }

        [Test]
        public void AnItemThatNamesNoAssetRefusesTheWholeOutfitAndWritesNothing()
        {
            List<Spec> specs = Complete();
            specs[5].Asset = UUID.Zero.ToString();

            AssertUndressed(Apply(WriteLibrary(specs)), DefaultOutfitOutcome.Refused, "no asset");
            Assert.That(AllItems(), Is.EqualTo(0));
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void AnOutfitWithoutAShapeSkinHairOrEyesIsRefused(int missing)
        {
            AssertUndressed(Apply(WriteLibrary(Complete().Where(s => s.Type != missing).ToList())), DefaultOutfitOutcome.Refused, "required type " + missing);
            Assert.That(AllItems(), Is.EqualTo(0));
        }

        [Test]
        public void TwoWearablesOfOneTypeAreRefused()
        {
            List<Spec> specs = Complete();
            specs.Add(Clothes(4, "Another shirt"));

            AssertUndressed(Apply(WriteLibrary(specs)), DefaultOutfitOutcome.Refused, "two wearables of type 4");
        }

        [Test]
        public void AnItemThatIsNotAWearableIsRefused()
        {
            List<Spec> specs = Complete();
            specs.Add(new Spec { Name = "A notecard", Type = 0, AssetType = 7, InvType = 7, Asset = AssetFor(9) });

            AssertUndressed(Apply(WriteLibrary(specs)), DefaultOutfitOutcome.Refused, "not a wearable");
        }

        [TestCase(0x104)]
        [TestCase(0x10)]
        [TestCase(0x40000004)]
        public void AWearableWhoseFlagsCarryMoreThanItsWearableTypeIsRefused(int flags)
        {
            List<Spec> specs = Complete();
            specs[4].Type = flags;

            AssertUndressed(Apply(WriteLibrary(specs)), DefaultOutfitOutcome.Refused, "wearable type");
            Assert.That(AllItems(), Is.EqualTo(0));
        }

        [Test]
        public void ABodyPartWearableTypeOnAClothingAssetIsRefused()
        {
            List<Spec> specs = Complete();
            specs[3].AssetType = 5;

            AssertUndressed(Apply(WriteLibrary(specs)), DefaultOutfitOutcome.Refused, "asset type");
            Assert.That(AllItems(), Is.EqualTo(0));
        }

        [Test]
        public void AClothingWearableTypeOnABodyPartAssetIsRefused()
        {
            List<Spec> specs = Complete();
            specs[4].AssetType = 13;

            AssertUndressed(Apply(WriteLibrary(specs)), DefaultOutfitOutcome.Refused, "asset type");
            Assert.That(AllItems(), Is.EqualTo(0));
        }

        [Test]
        public void TheFlagsOfACopyAndOfItsLinksAreItsWearableTypeAlone()
        {
            Assert.That(Apply(WriteLibrary(Complete())).Outcome, Is.EqualTo(DefaultOutfitOutcome.Applied));

            foreach (InventoryItemBase item in In(FolderType.BodyPart).Concat(In(FolderType.Clothing)).Concat(In(FolderType.CurrentOutfit)))
                Assert.That(item.Flags, Is.LessThan(16u), item.Name);
        }

        [Test]
        public void AnEmptyFolderIsRefused()
        {
            AssertUndressed(Apply(WriteLibrary(new List<Spec>())), DefaultOutfitOutcome.Refused, "no items");
        }

        [Test]
        public void AFolderWithMoreThanTheCapIsRefusedWithAMessage()
        {
            List<Spec> tooMany = Complete();
            for (int i = 0; i < 1000; i++)
                tooMany.Add(Clothes(6, "n" + i));

            AssertUndressed(Apply(WriteLibrary(tooMany)), DefaultOutfitOutcome.Refused, "holds 1006 items; an outfit may hold at most 32");
            Assert.That(AllItems(), Is.EqualTo(0));
        }

        [Test]
        public void TheCapCountsTheSubfoldersToo()
        {
            List<Spec> specs = Complete();
            for (int i = 0; i < DefaultOutfit.MaxItems; i++)
                specs.Add(new Spec { Name = "s" + i, Type = 6, AssetType = 5, Asset = AssetFor(6), Folder = "Sub" });

            AssertUndressed(Apply(WriteLibrary(specs, sub: true)), DefaultOutfitOutcome.Refused, "at most 32");
        }

        [Test]
        public void TheFolderAndItsDirectSubfoldersAreReadAndNothingDeeper()
        {
            List<Spec> specs = new List<Spec> { Body(0, "Shape"), Body(1, "Skin"), Body(2, "Hair") };
            specs.Add(new Spec { Name = "Eyes", Type = 3, AssetType = 13, Asset = AssetFor(3), Folder = "Sub" });
            specs.Add(new Spec { Name = "Too deep", Type = 4, AssetType = 5, Asset = AssetFor(4), Folder = "Deep" });

            DefaultOutfitResult result = Apply(WriteLibrary(specs, sub: true, deep: true));

            Assert.That(result.Outcome, Is.EqualTo(DefaultOutfitOutcome.Applied), result.Message);
            Assert.That(result.ItemsCopied, Is.EqualTo(4), "the folder's three and the subfolder's one");
            Assert.That(m_appearances[m_owner].GetWearableOfType(AvatarWearable.SHIRT).ItemID, Is.EqualTo(UUID.Zero).Or.Not.EqualTo(AvatarWearable.DEFAULT_SHIRT_ITEM));
            Assert.That(In(FolderType.Clothing), Is.Empty);
        }

        [Test]
        public void AnAccountWhoseInventoryLacksTheSystemFoldersIsAWarningToo()
        {
            m_store = new MemoryInventoryStorage();
            InventoryFolderBase root = InventorySkeleton.NewFolder(m_owner, UUID.Zero, "My Inventory", InventorySkeleton.RootType);
            m_store.CreateFolder(root);

            AssertUndressed(Apply(WriteLibrary(Complete())), DefaultOutfitOutcome.Failed, "lacks");
        }

        [Test]
        public void AFailedWriteIsAWarningLeavesWhatWasWrittenDeletesNothingAndWritesNoAppearance()
        {
            DefaultOutfit outfit = WriteLibrary(Complete());
            m_store.FailWritesAfter(3);

            DefaultOutfitResult result = Apply(outfit);

            Assert.That(result.Outcome, Is.EqualTo(DefaultOutfitOutcome.Failed));
            Assert.That(m_appearances, Is.Empty);
            Assert.That(AllItems(), Is.EqualTo(3), "the three that were written stay");
            Assert.That(m_log.Warnings(), Has.Count.EqualTo(1));
            Assert.That(m_log.Warnings()[0], Does.Contain("[Library] default_outfit"));
        }

        [TestCase(3, "3 of 6 items copied, 0 COF links written")]
        [TestCase(6, "6 of 6 items copied, 0 COF links written")]
        [TestCase(8, "6 of 6 items copied, 2 COF links written")]
        public void AFailedWriteSaysExactlyWhatStateWasLeftWithoutNamesOrSecrets(int writesThatWork, string state)
        {
            DefaultOutfit outfit = WriteLibrary(Complete());
            m_store.FailWritesAfter(writesThatWork);

            DefaultOutfitResult result = Apply(outfit);

            Assert.That(result.Outcome, Is.EqualTo(DefaultOutfitOutcome.Failed));
            Assert.That(result.Message, Does.Contain("the account was created; " + state + ", no appearance row"));
            Assert.That(result.Message, Does.Not.Contain("Shape").And.Not.Contain("Shirt"), "no item names");
            Assert.That(m_log.Warnings(), Has.Count.EqualTo(1));
            Assert.That(m_log.Warnings()[0], Does.Contain(state));
        }

        [Test]
        public void AnAppearanceThatCouldNotBeStoredSaysWhatWasWritten()
        {
            DefaultOutfitResult result = WriteLibrary(Complete()).Apply(m_owner, m_store, id => null, (id, a) => { });

            Assert.That(result.Message, Does.Contain("the account was created; 6 of 6 items copied, 6 COF links written, no appearance row"));
        }

        [Test]
        public void AnAppearanceThatCouldNotBeStoredIsAWarning()
        {
            DefaultOutfitResult result = WriteLibrary(Complete()).Apply(m_owner, m_store, id => null, (id, a) => { });

            Assert.That(result.Outcome, Is.EqualTo(DefaultOutfitOutcome.Failed));
            Assert.That(result.Message, Does.Contain("appearance"));
            Assert.That(m_log.Warnings(), Has.Count.EqualTo(1));
        }

        [Test]
        public void TheLibraryIsReadOnceAndNotForAnAccountThatNeedsNoOutfit()
        {
            int loads = 0;
            DefaultOutfit outfit = new DefaultOutfit(() => { loads++; return new LibraryRootFolder(Path.Combine(m_dir, "none.xml"), "Library"); }, "A/B");
            m_appearances[m_owner] = new AvatarAppearance(m_owner);

            Apply(outfit);
            Assert.That(loads, Is.EqualTo(0));

            m_appearances.Clear();
            Apply(outfit);
            Apply(outfit);
            Assert.That(loads, Is.EqualTo(1));
        }

        // ---- the shipped library ----

        private static string Bin()
        {
            string bin = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "..", "bin"));
            if (!File.Exists(Path.Combine(bin, "inventory", "Libraries.xml")))
            {
                if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")))
                    Assert.Fail("bin/ not found from the test directory (" + bin + ")");
                Assert.Ignore("bin/ not found from the test directory");
            }
            return bin;
        }

        [Test]
        public void EveryAssetTheShippedDefaultOutfitNamesIsInAnAssetSet()
        {
            string bin = Bin();
            LibraryRootFolder library = new LibraryRootFolder(Path.Combine(bin, "inventory", "Libraries.xml"), "Library");
            InventoryFolderImpl folder = library.FindFolderByPath(DefaultOutfit.ShippedFolder);
            Assert.That(folder, Is.Not.Null);

            HashSet<UUID> assets = new HashSet<UUID>();
            foreach (string file in Directory.GetFiles(Path.Combine(bin, "assets"), "*.xml", SearchOption.AllDirectories))
                foreach (IConfig section in SectionXmlFile.Read(file).Configs)
                {
                    string id = section.GetString("assetID", null);
                    if (id != null)
                        assets.Add(UUID.Parse(id));
                }

            Assert.That(folder.Items, Has.Count.EqualTo(6));
            foreach (InventoryItemBase item in folder.Items)
                Assert.That(assets, Does.Contain(item.AssetID), item.Name + " names an asset no asset set lists");
        }

        // ---- the log ----

        private sealed class LogWatch : IDisposable
        {
            private readonly MemoryAppender m_appender = new MemoryAppender();
            private readonly Hierarchy m_repository = (Hierarchy)log4net.LogManager.GetRepository(typeof(DefaultOutfit).Assembly);
            private readonly Level m_level;

            public LogWatch()
            {
                m_level = m_repository.Root.Level;
                m_repository.Root.AddAppender(m_appender);
                m_repository.Root.Level = Level.All;
                m_repository.Configured = true;
            }

            public string Text() => String.Join("\n", m_appender.GetEvents().Select(e => e.Level.Name + " " + e.RenderedMessage));

            public List<string> Warnings() => m_appender.GetEvents().Where(e => e.Level >= Level.Warn && e.LoggerName.EndsWith("DefaultOutfit")).Select(e => e.RenderedMessage).ToList();

            public void Dispose()
            {
                m_repository.Root.RemoveAppender(m_appender);
                m_repository.Root.Level = m_level;
            }
        }
    }
}
