using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using Halcyon.Framework;
using Halcyon.Region.Data.Thoosa.Engines;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Brief 46 stage C4 (ADR 0039): nothing a grid stores or two processes exchange names a CLR namespace, so renaming the
    /// namespaces orphans no data. The fixtures in <c>Fixtures/StoredForms</c> were written by the code <b>before</b> the rename
    /// (the commit before stage C, <c>aaed83f9</c>): the object serialization engine's group, part and coalesced-object bytes
    /// (stored in the region database and in inventory), the group powers inside an agent's circuit data (sent between
    /// regions), and a parcel's XML (the region archive and the region-to-grid exchange). The code after the rename must read each
    /// and, written again, produce the same bytes. The asset type of Chattel is pinned the same way by
    /// <c>ChattelTests.TestLegacyFormats</c> (golden bytes from the legacy implementation), and the script state types live in
    /// the Phlox project, whose namespaces did not change.
    /// </summary>
    [TestFixture]
    public class StoredFormsAreNamespaceFreeTests
    {
        private static byte[] Bytes(string name)
        {
            using (Stream stream = typeof(StoredFormsAreNamespaceFreeTests).Assembly.GetManifestResourceStream("Halcyon.Region.Tests.Fixtures.StoredForms." + name))
            {
                Assert.That(stream, Is.Not.Null, name);
                using (var reader = new StreamReader(stream))
                {
                    string text = reader.ReadToEnd();
                    if (name.EndsWith(".xml", StringComparison.Ordinal))
                        return Encoding.UTF8.GetBytes(text);

                    string hex = new string(text.Where(c => !char.IsWhiteSpace(c)).ToArray());
                    return Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray();
                }
            }
        }

        [TestCase("thoosa-group.hex")]
        [TestCase("thoosa-part.hex")]
        [TestCase("thoosa-coalesced.hex")]
        [TestCase("agent-group-powers.hex")]
        public void NoStoredBinaryFormCarriesANamespaceOrAProductName(string fixture)
        {
            string text = Encoding.Latin1.GetString(Bytes(fixture));

            foreach (string name in new[] { "Halcyon", "OpenSim", "InWorldz", "Chattel", "Thoosa", "Assembly", "Version=" })
                Assert.That(text, Does.Not.Contain(name), fixture + " carries '" + name + "': a type or assembly name is stored");
        }

        [Test]
        public void ASerializedGroupFromBeforeTheRenameIsReadAndWrittenBackIdentically()
        {
            var engine = new SerializationEngine();
            byte[] stored = Bytes("thoosa-group.hex");

            SceneObjectGroup group = engine.SceneObjectSerializer.DeserializeGroupFromBytes(stored);

            Assert.That(group.GetParts().Select(p => p.Name).OrderBy(n => n), Is.EqualTo(new[] { "Child1", "Root" }));
            Assert.That(group.RootPart.Name, Is.EqualTo("Root"));
            Assert.That(group.RootPart.Shape.FlexiTension, Is.EqualTo(999.4f));
            Assert.That(group.RootPart.Shape.Media[0].CurrentURL, Is.EqualTo("bam.com"));
            Assert.That(group.RootPart.Shape.Media[1].CurrentURL, Is.EqualTo("kabam.com"));

            byte[] again = engine.SceneObjectSerializer.SerializeGroupToBytes(group, SerializationFlags.SerializeScriptBytecode);
            // (A group read from storage is not written back byte for byte: the engine fills in a few fields on load. Before the rename it
            // gave exactly these bytes, which the fixture holds.)
            Assert.That(again, Is.EqualTo(Bytes("thoosa-group-rewritten.hex")), "the group is written differently after the rename");
        }

        [Test]
        public void ASerializedPartFromBeforeTheRenameIsReadAndWrittenBackIdentically()
        {
            var engine = new SerializationEngine();
            byte[] stored = Bytes("thoosa-part.hex");

            SceneObjectPart part = engine.SceneObjectSerializer.DeserializePartFromBytes(stored);

            Assert.That(part.Name, Is.EqualTo("Child1"));
            Assert.That(part.Shape.FlexiTension, Is.EqualTo(999.4f));
            var holder = new SceneObjectGroup(new SceneObjectPart(UUID.Zero, new PrimitiveBaseShape(), new Vector3(1, 2, 3), Quaternion.Identity, Vector3.Zero, false));
            holder.AddPart(part);
            Assert.That(engine.SceneObjectSerializer.SerializePartToBytes(part, SerializationFlags.None), Is.EqualTo(Bytes("thoosa-part-rewritten.hex")));
        }

        [Test]
        public void ACoalescedObjectFromBeforeTheRenameIsReadAndWrittenBackIdentically()
        {
            var engine = new SerializationEngine();
            byte[] stored = Bytes("thoosa-coalesced.hex");

            CoalescedObject coalesced = engine.InventoryObjectSerializer.DeserializeCoalescedObjFromInventoryBytes(stored);

            SceneObjectGroup group = coalesced.Groups.Single();
            Assert.That(group.GetParts().Select(p => p.Name).OrderBy(n => n), Is.EqualTo(new[] { "CChild", "CRoot" }));
            Assert.That(engine.InventoryObjectSerializer.SerializeCoalescedObjToInventoryBytes(coalesced, SerializationFlags.None), Is.EqualTo(Bytes("thoosa-coalesced-rewritten.hex")));
        }

        [Test]
        public void TheGroupPowersOfAnAgentCircuitFromBeforeTheRenameAreReadAndWrittenBackIdentically()
        {
            byte[] stored = Bytes("agent-group-powers.hex");

            AgentGroupDataList list;
            using (var stream = new MemoryStream(stored))
                list = ProtoBuf.Serializer.Deserialize<AgentGroupDataList>(stream);

            Assert.That(list.GroupList, Has.Count.EqualTo(1));
            Assert.That(list.GroupList[0].GroupID, Is.EqualTo(new UUID("11111111-2222-3333-4444-555555555555")));
            Assert.That(list.GroupList[0].GroupPowers, Is.EqualTo(0xFFFF0000AAAA5555UL));
            Assert.That(list.GroupList[0].AcceptNotices, Is.True);
            Assert.That(list.ActiveGroup.GroupID, Is.EqualTo(new UUID("66666666-7777-8888-9999-000000000000")));

            using (var stream = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(stream, list);
                Assert.That(stream.ToArray(), Is.EqualTo(stored));
            }
        }

        [Test]
        public void AParcelsXmlFromBeforeTheRenameIsReadAndWrittenBackIdentically()
        {
            string stored = Encoding.UTF8.GetString(Bytes("landdata.xml"));
            Assert.That(stored, Does.Not.Contain("Halcyon").And.Not.Contain("OpenSim").And.Not.Contain("InWorldz"), "the XML names a CLR namespace");

            LandData land;
            using (XmlReader reader = XmlReader.Create(new StringReader(stored)))
                land = LandData.FromXml(reader);

            Assert.That(land.Name, Is.EqualTo("Parcel ☃"));
            Assert.That(land.LocalID, Is.EqualTo(17));
            Assert.That(land.Area, Is.EqualTo(4096));
            Assert.That(land.SalePrice, Is.EqualTo(99));
            Assert.That(land.OwnerID, Is.EqualTo(new UUID("12345678-1234-1234-1234-123456789012")));

            var written = new StringBuilder();
            using (XmlWriter writer = XmlWriter.Create(written, new XmlWriterSettings { OmitXmlDeclaration = true }))
                land.ToXml(writer);

            Assert.That(written.ToString(), Is.EqualTo(stored));
        }
    }
}
