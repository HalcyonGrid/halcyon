using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Configuration;
using Halcyon.Data;
using Halcyon.Data.MySQL;
using Halcyon.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The parse and the check of a notecard's embedded items (handoff brief 48 stage 2 item 3, ADR inventory/0004 decisions 1 and 7), over hand-written
    /// notecard text in the format a Linden viewer writes.
    /// </summary>
    [TestFixture]
    public class NotecardEmbeddedItemsTests
    {
        private const uint All3 = (uint)(PermissionMask.Modify | PermissionMask.Copy | PermissionMask.Transfer);

        private static readonly UUID Saver = UUID.Random();
        private static readonly NotecardLimits Limits = new NotecardLimits();

        private sealed class Block
        {
            public UUID ItemId = UUID.Random();
            public UUID AssetId = UUID.Random();
            public string Type = "texture";
            public string InvType = "texture";
            public bool Shadow;
            public string Name = "a name";
            public string Creator = "not the creator";
            public string BaseMask = "7fffffff";
        }

        private static string Magic = "3c115e51-04f4-523c-9fa6-98aff1034730";

        private static string Scramble(UUID asset)
        {
            byte[] a = Hex(asset.ToString());
            byte[] k = Hex(Magic);
            byte[] x = a.Select((b, i) => (byte)(b ^ k[i])).ToArray();
            string h = BitConverter.ToString(x).Replace("-", "").ToLowerInvariant();
            return h.Substring(0, 8) + "-" + h.Substring(8, 4) + "-" + h.Substring(12, 4) + "-" + h.Substring(16, 4) + "-" + h.Substring(20);
        }

        private static byte[] Hex(string uuid)
        {
            string h = uuid.Replace("-", "");
            return Enumerable.Range(0, 16).Select(i => Convert.ToByte(h.Substring(i * 2, 2), 16)).ToArray();
        }

        private static string Text(string version, params Block[] blocks)
        {
            StringBuilder s = new StringBuilder();
            s.Append("Linden text version ").Append(version).Append("\n{\nLLEmbeddedItems version 1\n{\ncount ").Append(blocks.Length).Append('\n');
            for (int i = 0; i < blocks.Length; i++)
            {
                Block b = blocks[i];
                s.Append("{\next char index ").Append(i).Append('\n');
                s.Append("\tinv_item\t0\n\t{\n\t\titem_id\t").Append(b.ItemId).Append("\n\t\tparent_id\t").Append(UUID.Random()).Append('\n');
                s.Append("\tpermissions 0\n\t{\n\t\tbase_mask\t").Append(b.BaseMask).Append("\n\t\towner_mask\t7fffffff\n\t\tgroup_mask\t00000000\n\t\teveryone_mask\t00000000\n\t\tnext_owner_mask\t7fffffff\n");
                s.Append("\t\tcreator_id\t").Append(b.Creator).Append("\n\t\towner_id\t").Append(Saver).Append("\n\t\tlast_owner_id\t").Append(Saver).Append("\n\t\tgroup_id\t").Append(UUID.Zero).Append("\n\t}\n");
                s.Append(b.Shadow ? "\t\tshadow_id\t" + Scramble(b.AssetId) : "\t\tasset_id\t" + b.AssetId).Append('\n');
                s.Append("\t\ttype\t").Append(b.Type).Append("\n\t\tinv_type\t").Append(b.InvType).Append("\n\t\tflags\t00000000\n");
                s.Append("\tsale_info\t0\n\t{\n\t\tsale_type\tnot\n\t\tsale_price\t10\n\t}\n\t\tname\t").Append(b.Name).Append("|\n\t\tdesc\t|\n\t\tcreation_date\t1\n\t}\n}\n");
            }
            s.Append("}\nText length 0\n}\n");
            return s.ToString();
        }

        private static byte[] Bytes(string text) { return Encoding.UTF8.GetBytes(text); }

        private static InventoryItemBase Held(Block b, UUID? owner = null, uint baseMask = All3, uint current = All3, uint next = All3, int assetType = (int)AssetType.Texture, int invType = (int)InventoryType.Texture)
        {
            return new InventoryItemBase(b.ItemId, owner ?? Saver)
            {
                AssetID = b.AssetId, AssetType = assetType, InvType = invType, BasePermissions = baseMask, CurrentPermissions = current, NextPermissions = next,
                Name = "the stored name", Description = "the stored description", CreatorId = "the stored creator", Flags = 3,
            };
        }

        private sealed class Inventory
        {
            public readonly List<InventoryItemBase> Items = new List<InventoryItemBase>();
            public readonly List<IReadOnlyCollection<UUID>> Queries = new List<IReadOnlyCollection<UUID>>();

            public IReadOnlyCollection<InventoryItemBase> Find(IReadOnlyCollection<UUID> ids)
            {
                Queries.Add(ids);
                return Items.Where(i => ids.Contains(i.ID)).ToList();
            }
        }

        private static NotecardCheck Check(string notecard, Inventory inventory, IReadOnlyCollection<NotecardEmbeddedRow> replaced = null, NotecardLimits limits = null, bool library = false)
        {
            return NotecardEmbeddedItems.Check(Saver, Bytes(notecard), limits ?? Limits, inventory.Find, replaced == null ? (Func<IReadOnlyCollection<NotecardEmbeddedRow>>)null : () => replaced, library);
        }

        [Test]
        public void TheEmptyNotecardANewNotecardGetsParsesWithNoItemsAndIsLongerThanOneByte()
        {
            byte[] empty = NotecardEmbeddedItems.EmptyNotecard();

            NotecardParse parse = NotecardEmbeddedItems.Parse(empty, Limits);

            Assert.That(empty.Length, Is.GreaterThan(1));
            Assert.That(parse.Status, Is.EqualTo(NotecardParseStatus.Ok), "a notecard the region's own reader parses (a one-byte asset is Unparseable)");
            Assert.That(parse.Items, Is.Empty);
            Assert.That(NotecardEmbeddedItems.Parse(new byte[1], Limits).Status, Is.EqualTo(NotecardParseStatus.Unparseable), "the old content, for contrast");
        }

        [Test]
        public void AnItemTheSaverHoldsIsAcceptedWithTheStoredItemsFieldsAndNeverTheBlocks()
        {
            Block b = new Block { Name = "the block's lie", Creator = UUID.Random().ToString() };
            Inventory inventory = new Inventory();
            inventory.Items.Add(Held(b));

            NotecardCheck check = Check(Text("2", b), inventory);

            Assert.That(check.Status, Is.EqualTo(NotecardCheckStatus.Checked));
            NotecardEmbeddedRow row = check.Accepted.Single();
            Assert.That(row.ItemId, Is.EqualTo(b.ItemId));
            Assert.That(row.AssetId, Is.EqualTo(b.AssetId));
            Assert.That((row.Name, row.Description, row.CreatorId, row.Flags), Is.EqualTo(("the stored name", "the stored description", "the stored creator", 3u)), "from the stored item, not from the block");
            Assert.That((row.BaseMask, row.CurrentMask, row.NextMask), Is.EqualTo((All3, All3, All3)));
            Assert.That(row.SaverId, Is.EqualTo(Saver));
            Assert.That(row.Source, Is.EqualTo(NotecardEmbeddedRow.SourceAcceptedAtSave));
            Assert.That(check.Embedded, Is.EqualTo(1));
        }

        [Test]
        public void AnItemTheSaverDoesNotHoldIsKeptInTheNotecardAndNotAcceptedAndTheSaveGoesOn()
        {
            Block b = new Block();

            NotecardCheck check = Check(Text("2", b), new Inventory());

            Assert.That(check.Status, Is.EqualTo(NotecardCheckStatus.Checked), "a save is never refused because of an embedded item");
            Assert.That(check.Accepted, Is.Empty);
            Assert.That(check.Embedded, Is.EqualTo(1));
        }

        [Test]
        public void AnItemSomeoneElseHoldsIsNotAccepted()
        {
            Block b = new Block();
            Inventory inventory = new Inventory();
            inventory.Items.Add(Held(b, owner: UUID.Random()));

            Assert.That(Check(Text("2", b), inventory).Accepted, Is.Empty);
        }

        [TestCase((int)AssetType.Link, TestName = "ALinkIsNotAccepted")]
        [TestCase((int)AssetType.LinkFolder, TestName = "AFolderLinkIsNotAccepted")]
        [TestCase((int)AssetType.Folder, TestName = "AFolderIsNotAccepted")]
        public void LinksAndFoldersAreNotAccepted(int assetType)
        {
            Block b = new Block();
            b.Type = assetType == (int)AssetType.Link ? "link" : assetType == (int)AssetType.LinkFolder ? "link_f" : "category";
            b.InvType = "category";
            Inventory inventory = new Inventory();
            inventory.Items.Add(Held(b, assetType: assetType, invType: (int)InventoryType.Folder));

            Assert.That(Check(Text("2", b), inventory).Accepted, Is.Empty);
        }

        [Test]
        public void AnItemWhoseTypeTheBlockMisstatesIsNotAccepted()
        {
            Block b = new Block { Type = "sound", InvType = "sound" };
            Inventory inventory = new Inventory();
            inventory.Items.Add(Held(b));   // a texture

            Assert.That(Check(Text("2", b), inventory).Accepted, Is.Empty, "the asset type and the inventory type are the stored item's");
        }

        [Test]
        public void AnItemWhoseInventoryTypeTheBlockMisstatesIsNotAccepted()
        {
            Block b = new Block { InvType = "snapshot" };
            Inventory inventory = new Inventory();
            inventory.Items.Add(Held(b));

            Assert.That(Check(Text("2", b), inventory).Accepted, Is.Empty);
        }

        [Test]
        public void AnItemWhoseAssetTheBlockNamesWrongIsNotAccepted()
        {
            Block b = new Block();
            Inventory inventory = new Inventory();
            InventoryItemBase held = Held(b);
            held.AssetID = UUID.Random();
            inventory.Items.Add(held);

            Assert.That(Check(Text("2", b), inventory).Accepted, Is.Empty, "a block cannot name an asset ID of its own choosing");
        }

        [TestCase(0u, All3, All3, TestName = "NoModifyInTheBaseMask")]
        [TestCase(All3 & ~(uint)PermissionMask.Copy, All3, All3, TestName = "NoCopyInTheBaseMask")]
        [TestCase(All3 & ~(uint)PermissionMask.Transfer, All3, All3, TestName = "NoTransferInTheBaseMask")]
        [TestCase(All3, All3 & ~(uint)PermissionMask.Copy, All3, TestName = "NoCopyForTheSaverIsNotAccepted")]
        [TestCase(All3, All3 & ~(uint)PermissionMask.Modify, All3, TestName = "NoModifyInTheCurrentMask")]
        [TestCase(All3, All3, All3 & ~(uint)PermissionMask.Modify, TestName = "ANextOwnerMaskWithoutModifyIsNotAccepted")]
        [TestCase(All3, All3, All3 & ~(uint)PermissionMask.Copy, TestName = "ANextOwnerMaskWithoutCopyIsNotAccepted")]
        [TestCase(All3, All3, All3 & ~(uint)PermissionMask.Transfer, TestName = "ANextOwnerMaskWithoutTransferIsNotAccepted")]
        public void AnItemMustCarryModifyCopyAndTransferInAllThreeMasks(uint baseMask, uint current, uint next)
        {
            Block b = new Block();
            Inventory inventory = new Inventory();
            inventory.Items.Add(Held(b, baseMask: baseMask, current: current, next: next));

            Assert.That(Check(Text("2", b), inventory).Accepted, Is.Empty);
        }

        [Test]
        public void AnItemInTheLibraryIsCheckedAgainstTheLibraryAndNotItsOwner()
        {
            Block b = new Block();
            Inventory library = new Inventory();
            library.Items.Add(Held(b, owner: UUID.Random()));

            Assert.That(Check(Text("2", b), library, library: false).Accepted, Is.Empty, "not the saver's");
            Assert.That(Check(Text("2", b), library, library: true).Accepted.Single().ItemId, Is.EqualTo(b.ItemId));
        }

        [Test]
        public void AnItemAcceptedInTheNotecardThisSaveReplacesKeepsItsRowWithItsSaverAndMasks()
        {
            Block b = new Block();
            UUID earlierSaver = UUID.Random();
            NotecardEmbeddedRow earlier = new NotecardEmbeddedRow
            {
                ItemId = b.ItemId, AssetId = b.AssetId, AssetType = 0, InvType = 0, Name = "earlier", SaverId = earlierSaver, BaseMask = All3, CurrentMask = All3, NextMask = All3,
            };
            Inventory inventory = new Inventory();   // the saver no longer holds it, or never did

            NotecardCheck check = Check(Text("2", b), inventory, new[] { earlier });

            Assert.That(check.Accepted.Single(), Is.SameAs(earlier), "the same row: its saver and masks unchanged");
            Assert.That(inventory.Queries, Is.Empty, "nothing left to look up");
        }

        [Test]
        public void ARowCarriedOverNeedsTheSameAssetAsTheBlockNamesNow()
        {
            Block b = new Block();
            NotecardEmbeddedRow earlier = new NotecardEmbeddedRow { ItemId = b.ItemId, AssetId = UUID.Random(), SaverId = UUID.Random(), BaseMask = All3, CurrentMask = All3, NextMask = All3 };

            Assert.That(Check(Text("2", b), new Inventory(), new[] { earlier }).Accepted, Is.Empty, "a row for another asset of that item ID does not carry over");
        }

        [Test]
        public void ARowOfAnItemTheNotecardNoLongerEmbedsIsNotCarried()
        {
            Block b = new Block();
            Block other = new Block();
            NotecardEmbeddedRow earlier = new NotecardEmbeddedRow { ItemId = other.ItemId, AssetId = other.AssetId, SaverId = UUID.Random() };

            Assert.That(Check(Text("2", b), new Inventory(), new[] { earlier }).Accepted, Is.Empty);
        }

        [Test]
        public void ThereIsOneQueryForAllTheItemsOfTheNotecard()
        {
            Block[] blocks = Enumerable.Range(0, 5).Select(_ => new Block()).ToArray();
            Inventory inventory = new Inventory();
            foreach (Block block in blocks)
                inventory.Items.Add(Held(block));

            NotecardCheck check = Check(Text("2", blocks), inventory);

            Assert.That(check.Accepted.Count, Is.EqualTo(5));
            Assert.That(inventory.Queries.Count, Is.EqualTo(1), "one inventory query");
            Assert.That(inventory.Queries[0], Is.EquivalentTo(blocks.Select(b => b.ItemId)));
        }

        [Test]
        public void TheReplacedNotecardsRowsAreReadOnlyWhenTheNotecardNamesAnItem()
        {
            int reads = 0;
            Func<IReadOnlyCollection<NotecardEmbeddedRow>> rows = () => { reads++; return Array.Empty<NotecardEmbeddedRow>(); };

            NotecardEmbeddedItems.Check(Saver, Bytes(Text("2")), Limits, new Inventory().Find, rows);
            Assert.That(reads, Is.EqualTo(0), "a notecard with no embedded item costs no read");

            NotecardEmbeddedItems.Check(Saver, Bytes(Text("2", new Block(), new Block())), Limits, new Inventory().Find, rows);
            Assert.That(reads, Is.EqualTo(1), "one read for all its items");
        }

        [Test]
        public void AnItemNamedTwiceIsAcceptedOnce()
        {
            Block b = new Block();
            Inventory inventory = new Inventory();
            inventory.Items.Add(Held(b));

            Assert.That(Check(Text("2", b, b), inventory).Accepted.Count, Is.EqualTo(1));
        }

        [Test]
        public void OnlyTheItemsUpToTheLimitAreChecked()
        {
            Block[] blocks = Enumerable.Range(0, 5).Select(_ => new Block()).ToArray();
            Inventory inventory = new Inventory();
            foreach (Block block in blocks)
                inventory.Items.Add(Held(block));

            NotecardCheck check = Check(Text("2", blocks), inventory, limits: new NotecardLimits(NotecardLimits.DefaultMaxBytes, 3));

            Assert.That(check.Accepted.Select(r => r.ItemId), Is.EquivalentTo(blocks.Take(3).Select(b => b.ItemId)), "the rest are not accepted");
            Assert.That(check.Embedded, Is.EqualTo(3));
            Assert.That(inventory.Queries.Single().Count, Is.EqualTo(3));
        }

        [Test]
        public void AGridThatSetsTheLimitToZeroAcceptsNoItem()
        {
            Block b = new Block();
            Inventory inventory = new Inventory();
            inventory.Items.Add(Held(b));

            Assert.That(Check(Text("2", b), inventory, limits: new NotecardLimits(NotecardLimits.DefaultMaxBytes, 0)).Accepted, Is.Empty);
        }

        [Test]
        public void ANotecardOverTheSizeLimitIsRefusedBeforeItIsRead()
        {
            Block b = new Block();
            Inventory inventory = new Inventory();
            inventory.Items.Add(Held(b));
            string big = Text("2", b) + new string('x', NotecardLimits.MinMaxBytes);

            NotecardCheck check = Check(big, inventory, limits: new NotecardLimits(NotecardLimits.MinMaxBytes, 256));

            Assert.That(check.Status, Is.EqualTo(NotecardCheckStatus.TooLarge));
            Assert.That(check.Accepted, Is.Empty);
            Assert.That(inventory.Queries, Is.Empty, "nothing of it was parsed or looked up");
            Assert.That(NotecardEmbeddedItems.Parse(Bytes(big), new NotecardLimits(NotecardLimits.MinMaxBytes, 256)).Status, Is.EqualTo(NotecardParseStatus.TooLarge));
        }

        [Test]
        public void ANotecardExactlyAtTheLimitIsStillRead()
        {
            Block b = new Block();
            byte[] data = Bytes(Text("2", b));
            Inventory inventory = new Inventory();
            inventory.Items.Add(Held(b));

            NotecardCheck check = NotecardEmbeddedItems.Check(Saver, data, new NotecardLimits(Math.Max(NotecardLimits.MinMaxBytes, data.Length), 256), inventory.Find, null);

            Assert.That(check.Status, Is.EqualTo(NotecardCheckStatus.Checked));
            Assert.That(check.Accepted.Count, Is.EqualTo(1));
        }

        [Test]
        public void AnItemWhoseAssetIdIsWrittenAsAShadowIdIsUnscrambledAndChecked()
        {
            Block b = new Block { Shadow = true };
            Inventory inventory = new Inventory();
            inventory.Items.Add(Held(b));

            NotecardCheck check = Check(Text("2", b), inventory);

            Assert.That(check.Accepted.Single().AssetId, Is.EqualTo(b.AssetId), "the viewer scrambles the asset id of an item that is not full permission");
        }

        [Test]
        public void AShadowIdThatIsTheRealAssetIdScrambledTheWrongWayIsNotAccepted()
        {
            Block b = new Block { Shadow = true };
            Inventory inventory = new Inventory();
            InventoryItemBase held = Held(b);
            held.AssetID = UUID.Random();   // not what the shadow unscrambles to
            inventory.Items.Add(held);

            Assert.That(Check(Text("2", b), inventory).Accepted, Is.Empty);
        }

        [Test]
        public void ANotecardOfVersionOneHasNoEmbeddedItems()
        {
            Block b = new Block();
            Inventory inventory = new Inventory();
            inventory.Items.Add(Held(b));

            NotecardCheck check = Check(Text("1", b), inventory);

            Assert.That(check.Status, Is.EqualTo(NotecardCheckStatus.Checked));
            Assert.That(check.Accepted, Is.Empty);
            Assert.That(check.Embedded, Is.EqualTo(0));
        }

        [TestCase("", TestName = "AnEmptyNotecardIsCheckedWithNothingAccepted")]
        [TestCase("just some text, not a notecard", TestName = "PlainTextIsCheckedWithNothingAccepted")]
        [TestCase("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 99999999\n{\next char index 0\n\tinv_item\t0\n\t{\n", TestName = "ATruncatedBlockIsCheckedWithNothingAccepted")]
        [TestCase("\0\0\0ÿþ garbage \u0001\u0002", TestName = "BinaryGarbageIsCheckedWithNothingAccepted")]
        public void ANotecardThatDoesNotParseIsCheckedWithNothingAccepted(string notecard)
        {
            Inventory inventory = new Inventory();

            NotecardCheck check = Check(notecard, inventory);

            Assert.That(check.Status, Is.EqualTo(NotecardCheckStatus.Checked), "a save is never refused because of what it embeds");
            Assert.That(check.Accepted, Is.Empty);
        }

        [Test]
        public void AnItemBlockWithNoItemIdOrAssetIsSkipped()
        {
            string notecard = "Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 2\n{\next char index 0\n\tinv_item\t0\n\t{\n\t\ttype\ttexture\n\t\tinv_type\ttexture\n\t}\n}\n"
                + "{\next char index 1\n\tinv_item\t0\n\t{\n\t\titem_id\t" + UUID.Random() + "\n\t\ttype\ttexture\n\t}\n}\n}\nText length 0\n}\n";
            Inventory inventory = new Inventory();

            NotecardCheck check = Check(notecard, inventory);

            Assert.That(check.Accepted, Is.Empty);
            Assert.That(inventory.Queries, Is.Empty);
        }

        [Test]
        public void ManyThousandsOfEntriesInASmallNotecardCostOnlyTheLimit()
        {
            StringBuilder s = new StringBuilder("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 100000\n");
            for (int i = 0; i < 5000; i++)
                s.Append("\tinv_item\t0\n\titem_id\t").Append(UUID.Random()).Append("\n\tasset_id\t").Append(UUID.Random()).Append("\n\ttype\ttexture\n\tinv_type\ttexture\n");
            s.Append("}\nText length 0\n}\n");
            Inventory inventory = new Inventory();

            NotecardCheck check = NotecardEmbeddedItems.Check(Saver, Bytes(s.ToString()), new NotecardLimits(NotecardLimits.MaxMaxBytes, 256), inventory.Find, null);

            Assert.That(check.Embedded, Is.EqualTo(256));
            Assert.That(inventory.Queries.Single().Count, Is.EqualTo(256));
        }

        [Test]
        public void TheBlocksOwnPermissionsAndCreatorAreNeverWhatDecidesAnything()
        {
            // The block claims full masks and a creator; the saver's item has none of the three permissions: not accepted whatever the block says.
            Block b = new Block { BaseMask = "7fffffff", Creator = UUID.Random().ToString() };
            Inventory inventory = new Inventory();
            inventory.Items.Add(Held(b, baseMask: 0, current: 0, next: 0));

            Assert.That(Check(Text("2", b), inventory).Accepted, Is.Empty);
        }

        [Test]
        public void TheLimitsAreSettingsWithDefaultsAndBounds()
        {
            ConfigSource source = new ConfigSource();
            Assert.That((NotecardLimits.Read(source).MaxBytes, NotecardLimits.Read(source).MaxEmbeddedItems), Is.EqualTo((262144, 256)), "256 KiB and 256 items");

            IConfig config = source.AddConfig("Inventory");
            config.Set("notecard_max_bytes", 1048576);
            config.Set("notecard_max_embedded_items", 1024);
            NotecardLimits set = NotecardLimits.Read(source);
            Assert.That((set.MaxBytes, set.MaxEmbeddedItems), Is.EqualTo((1048576, 1024)));
            Assert.That(set.Warnings, Is.Empty);

            config.Set("notecard_max_bytes", 5);
            config.Set("notecard_max_embedded_items", 100000);
            NotecardLimits bad = NotecardLimits.Read(source);
            Assert.That((bad.MaxBytes, bad.MaxEmbeddedItems), Is.EqualTo((262144, 256)), "out of bounds: the default is used");
            Assert.That(bad.Warnings.Count, Is.EqualTo(2));
            Assert.That(string.Join(" ", bad.Warnings), Does.Contain("notecard_max_bytes").And.Contain("notecard_max_embedded_items"));

            config.Set("notecard_max_bytes", "lots");
            Assert.That(NotecardLimits.Read(source).MaxBytes, Is.EqualTo(262144));
        }
    }
}
