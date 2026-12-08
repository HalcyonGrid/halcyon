using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Serialization;
using Halcyon.Framework;
using Halcyon.Region.Data.Thoosa.Serialization;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using LibreMetaverse;
using NUnit.Framework;
using ProtoBuf;
using ProtoBuf.Meta;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The time an item came to a prim's inventory (handoff brief 123 item B1b, ADR scripting/0005): <see cref="TaskInventoryItem.AcquiredDate"/>, kept in the object XML as the element
    /// <c>AcquiredDate</c> of the item and in Thoosa as member 23 of <see cref="TaskInventoryItemSnapshot"/>. An item with no recorded time is written as it was before, byte for byte, and a reader
    /// of the previous minor (which has neither the element nor the member) reads the new form without harm and writes the old one.
    /// </summary>
    [TestFixture]
    public class InventoryAcquireTimeStoredFormTests
    {
        private const uint Acquired = 1_800_000_123;

        private static TaskInventoryItem Item(string name, uint acquired)
        {
            return new TaskInventoryItem
            {
                ItemID = UUID.Random(),
                AssetID = UUID.Random(),
                Name = name,
                Type = (int)AssetType.Notecard,
                InvType = (int)InventoryType.Notecard,
                CreationDate = 1_700_000_000,
                AcquiredDate = acquired,
            };
        }

        private static SceneObjectGroup GroupWith(params TaskInventoryItem[] items)
        {
            UUID owner = UUID.Random();
            SceneObjectPart root = new SceneObjectPart(owner, PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, 40f), Quaternion.Identity, Vector3.Zero, false) { Name = "holder", OwnerID = owner, CreatorID = owner };
            SceneObjectGroup group = new SceneObjectGroup(root);
            foreach (TaskInventoryItem item in items)
                root.Inventory.RestoreSingleInventoryItem(item);   // as a load does: the time is what the item carries, none is stamped
            return group;
        }

        private static IEnumerable<TaskInventoryItem> ItemsOf(SceneObjectGroup g)
        {
            return g.RootPart.TaskInventory.Values.OrderBy(i => i.Name).ToList();
        }

        // ---------------------------------------------------------------- the model

        [Test]
        public void AnItemHasNoRecordedTimeUntilOneIsGiven()
        {
            Assert.That(new TaskInventoryItem().AcquiredDate, Is.EqualTo(0u));
        }

        // ---------------------------------------------------------------- object XML

        [TestCase("xml2")]
        [TestCase("original")]
        public void TheTimeIsAnElementOfTheItemAndReadsBack(string format)
        {
            SceneObjectGroup g = GroupWith(Item("a", Acquired), Item("b", 0));

            string xml = Write(g, format);
            Assert.That(xml, Does.Contain("<AcquiredDate>" + Acquired + "</AcquiredDate>"));
            Assert.That(System.Text.RegularExpressions.Regex.Matches(xml, "<AcquiredDate>").Count, Is.EqualTo(1), "an item with no recorded time writes no element");

            SceneObjectGroup read = Read(xml, format);
            TaskInventoryItem[] items = ItemsOf(read).ToArray();
            Assert.That(items.Select(i => i.Name), Is.EqualTo(new[] { "a", "b" }));
            Assert.That(items[0].AcquiredDate, Is.EqualTo(Acquired));
            Assert.That(items[1].AcquiredDate, Is.EqualTo(0u));
            Assert.That(items[0].CreationDate, Is.EqualTo(1_700_000_000u), "the creation date is a different field and is untouched");
        }

        [TestCase("xml2")]
        [TestCase("original")]
        public void AnObjectWithNoRecordedTimeIsWrittenAsItWasBefore(string format)
        {
            SceneObjectGroup g = GroupWith(Item("a", 0));

            Assert.That(Write(g, format), Does.Not.Contain("AcquiredDate"));
        }

        [Test]
        public void TheXmlOfTheNewFormMinusTheElementIsTheOldForm()
        {
            TaskInventoryItem item = Item("a", Acquired);
            string with = ItemXml(new TaskInventoryItem[] { item }, null);
            item.AcquiredDate = 0;
            string without = ItemXml(new TaskInventoryItem[] { item }, null);

            Assert.That(with.Replace("<AcquiredDate>" + Acquired + "</AcquiredDate>", ""), Is.EqualTo(without), "the element is the only difference");
        }

        [Test]
        public void ARegionOfThePreviousMinorReadsTheNewXmlWithoutHarmAndWritesItWithoutTheTime()
        {
            // The previous minor's reader is today's with the member it has not got: the XmlSerializer of the item type with AcquiredDate ignored.
            XmlAttributeOverrides previous = new XmlAttributeOverrides();
            previous.Add(typeof(TaskInventoryItem), nameof(TaskInventoryItem.AcquiredDate), new XmlAttributes { XmlIgnore = true });
            TaskInventoryItem item = Item("a", Acquired);
            string xml = ItemXml(new TaskInventoryItem[] { item }, null);
            Assert.That(xml, Does.Contain("AcquiredDate"), "the setup");

            XmlSerializer old = new XmlSerializer(typeof(TaskInventoryItem), previous);
            TaskInventoryItem read;
            using (XmlReader reader = XmlReader.Create(new StringReader(xml)))
            {
                reader.MoveToContent();
                read = (TaskInventoryItem)old.Deserialize(reader);
            }

            Assert.That(read.ItemID, Is.EqualTo(item.ItemID));
            Assert.That(read.Name, Is.EqualTo("a"));
            Assert.That(read.AssetID, Is.EqualTo(item.AssetID));
            Assert.That(read.CreationDate, Is.EqualTo(item.CreationDate));
            Assert.That(read.AcquiredDate, Is.EqualTo(0u), "it has no such member and keeps no time");

            string saved = ItemXml(new TaskInventoryItem[] { read }, previous);
            Assert.That(saved, Does.Not.Contain("AcquiredDate"), "and saves the object without it");
            item.AcquiredDate = 0;
            Assert.That(saved, Is.EqualTo(ItemXml(new TaskInventoryItem[] { item }, null)), "exactly the form this minor writes for an item with no time");
        }

        private static string ItemXml(IEnumerable<TaskInventoryItem> items, XmlAttributeOverrides overrides)
        {
            XmlSerializer serializer = overrides == null ? new XmlSerializer(typeof(TaskInventoryItem)) : new XmlSerializer(typeof(TaskInventoryItem), overrides);
            XmlSerializerNamespaces ns = new XmlSerializerNamespaces();
            ns.Add("", "");
            StringWriter sw = new StringWriter();
            using (XmlWriter writer = XmlWriter.Create(sw, new XmlWriterSettings { OmitXmlDeclaration = true }))
            {
                foreach (TaskInventoryItem item in items)
                    serializer.Serialize(writer, item, ns);
            }
            return sw.ToString();
        }

        private static string Write(SceneObjectGroup g, string format)
        {
            return format == "original" ? SceneObjectSerializer.ToOriginalXmlFormat(g, false) : SceneObjectSerializer.ToXml2Format(g, false);
        }

        private static SceneObjectGroup Read(string xml, string format)
        {
            return format == "original" ? SceneObjectSerializer.FromOriginalXmlFormat(xml) : SceneObjectSerializer.FromXml2Format(xml);
        }

        // ---------------------------------------------------------------- Thoosa

        [Test]
        public void ThoosaMemberTwentyThreeCarriesTheTimeAndItIsTheLastMember()
        {
            SceneObjectGroup g = GroupWith(Item("a", Acquired));
            SceneObjectGroupSnapshot snapshot = SceneObjectGroupSnapshot.FromSceneObjectGroup(g, SerializationFlags.None);

            TaskInventoryItemSnapshot item = snapshot.RootPart.Inventory.Items.Single();
            Assert.That(item.AcquiredDate, Is.EqualTo(Acquired));

            MemoryStream ms = new MemoryStream();
            Serializer.Serialize(ms, item);
            byte[] member23 = new byte[] { 0xB8, 0x01 }.Concat(Varint(Acquired)).ToArray();   // field 23, varint
            Assert.That(ms.ToArray().Skip(ms.ToArray().Length - member23.Length), Is.EqualTo(member23), "member 23 is written last");

            SceneObjectGroup read = SceneObjectGroupSnapshot.FromBytes(Bytes(snapshot), 0).ToSceneObjectGroup();
            Assert.That(ItemsOf(read).Single().AcquiredDate, Is.EqualTo(Acquired));
        }

        [Test]
        public void ThoosaWithNoRecordedTimeIsTheBytesItWasBefore()
        {
            TaskInventoryItemSnapshot with = Snapshot(Acquired);
            TaskInventoryItemSnapshot none = Snapshot(0);
            none.ItemId = with.ItemId;
            none.AssetId = with.AssetId;
            MemoryStream a = new MemoryStream();
            MemoryStream b = new MemoryStream();
            Serializer.Serialize(a, with);
            Serializer.Serialize(b, none);

            Assert.That(a.ToArray().Take(b.ToArray().Length), Is.EqualTo(b.ToArray()), "every earlier byte is the same and the time is appended");
            Assert.That(a.ToArray().Length, Is.GreaterThan(b.ToArray().Length));
        }

        [Test]
        public void ARegionOfThePreviousMinorReadsTheNewThoosaWithoutHarmAndWritesItWithoutTheTime()
        {
            TaskInventoryItemSnapshot item = Snapshot(Acquired);
            MemoryStream ms = new MemoryStream();
            Serializer.Serialize(ms, item);

            // the previous minor's contract: members 1 to 22 only, in a model of its own
            RuntimeTypeModel model = RuntimeTypeModel.Create();
            PreviousMinorItem read = (PreviousMinorItem)model.Deserialize(new MemoryStream(ms.ToArray()), null, typeof(PreviousMinorItem));

            Assert.That(read.ItemId, Is.EqualTo(item.ItemId));
            Assert.That(read.Name, Is.EqualTo("a"));
            Assert.That(read.CreationDate, Is.EqualTo(item.CreationDate));
            Assert.That(read.Type, Is.EqualTo(item.Type));

            MemoryStream saved = new MemoryStream();
            model.Serialize(saved, read);
            item.AcquiredDate = 0;
            MemoryStream without = new MemoryStream();
            Serializer.Serialize(without, item);
            Assert.That(saved.ToArray(), Is.EqualTo(without.ToArray()), "it saves the item without the time, as this minor saves an item with none");
        }

        [Test]
        public void AnItemOfTheOldFormWithNoMemberOrElementIsReadAsHavingNoTime()
        {
            // an item stored before 10.1, or last saved by a region of 10.0.x: absence is "no time", and none is made up
            MemoryStream ms = new MemoryStream();
            Serializer.Serialize(ms, new PreviousMinorItem { ItemId = Guid.NewGuid(), Name = "old", CreationDate = 1_700_000_000, Type = (int)AssetType.Notecard });
            TaskInventoryItemSnapshot snapshot = Serializer.Deserialize<TaskInventoryItemSnapshot>(new MemoryStream(ms.ToArray()));
            Assert.That(snapshot.AcquiredDate, Is.EqualTo(0u));
            Assert.That(snapshot.ToTaskInventoryItem().AcquiredDate, Is.EqualTo(0u));

            string xml = ItemXml(new TaskInventoryItem[] { Item("old", 0) }, null);
            Assert.That(xml, Does.Not.Contain("AcquiredDate"), "the setup: the old form");
            using (XmlReader reader = XmlReader.Create(new StringReader(xml)))
            {
                reader.MoveToContent();
                Assert.That(((TaskInventoryItem)new XmlSerializer(typeof(TaskInventoryItem)).Deserialize(reader)).AcquiredDate, Is.EqualTo(0u));
            }
        }

        private static TaskInventoryItemSnapshot Snapshot(uint acquired)
        {
            return new TaskInventoryItemSnapshot
            {
                ItemId = Guid.NewGuid(),
                AssetId = Guid.NewGuid(),
                Name = "a",
                CreationDate = 1_700_000_000,
                Type = (int)AssetType.Notecard,
                InvType = (int)InventoryType.Notecard,
                AcquiredDate = acquired,
            };
        }

        private static byte[] Bytes(SceneObjectGroupSnapshot snapshot)
        {
            MemoryStream ms = new MemoryStream();
            snapshot.SerializeToStream(ms);
            return ms.ToArray();
        }

        private static byte[] Varint(uint v)
        {
            List<byte> b = new List<byte>();
            while (v >= 0x80) { b.Add((byte)(v | 0x80)); v >>= 7; }
            b.Add((byte)v);
            return b.ToArray();
        }

        /// <summary>The item snapshot as the previous minor declares it: members 1 to 22.</summary>
        [ProtoContract]
        public class PreviousMinorItem
        {
            [ProtoMember(1)] public Guid ItemId;
            [ProtoMember(2)] public Guid AssetId;
            [ProtoMember(3)] public string Name;
            [ProtoMember(4)] public uint BasePermissions;
            [ProtoMember(5)] public uint GroupPermissions;
            [ProtoMember(6)] public uint EveryonePermissions;
            [ProtoMember(7)] public uint NextOwnerPermissions;
            [ProtoMember(8)] public uint CurrentPermissions;
            [ProtoMember(9)] public uint CreationDate;
            [ProtoMember(10)] public Guid CreatorId;
            [ProtoMember(11)] public string Description;
            [ProtoMember(12)] public uint Flags;
            [ProtoMember(13)] public Guid GroupId;
            [ProtoMember(14)] public int InvType;
            [ProtoMember(15)] public Guid OldItemId;
            [ProtoMember(16)] public Guid LastOwnerId;
            [ProtoMember(17)] public Guid OwnerId;
            [ProtoMember(18)] public Guid ParentId;
            [ProtoMember(19)] public Guid ParentPartId;
            [ProtoMember(20)] public Guid PermsGranter;
            [ProtoMember(21)] public int PermsMask;
            [ProtoMember(22)] public int Type;
        }
    }
}
