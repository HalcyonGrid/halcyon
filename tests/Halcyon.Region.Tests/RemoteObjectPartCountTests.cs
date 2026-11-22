using System;
using System.IO;
using Halcyon.Framework;
using Serializer = Halcyon.Region.Data.Thoosa.Engines.SceneObjectSerializer;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Review of brief 64b, item 2: "the number of parts is read before any part is built" has to bound memory, not only the scene. A body of empty repeated child entries (2 bytes each) used
    /// to make the deserialiser create one DTO per entry before the count was taken (a 32 MiB body: some sixteen million). The count is now taken in a pass that materialises nothing.
    /// </summary>
    [TestFixture]
    public class RemoteObjectPartCountTests
    {
        private static byte[] OneObject()
        {
            SceneObjectPart root = new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), new Vector3(1, 1, 1), Quaternion.Identity, Vector3.Zero, false) { Name = "A thing", LocalId = 5 };
            root.OwnerID = root.CreatorID = UUID.Random();
            return new Serializer().SerializeGroupToBytes(new SceneObjectGroup(root), SerializationFlags.None);
        }

        /// <summary>The object, then <paramref name="extra"/> child entries that are empty (tag 0x12, length 0).</summary>
        private static byte[] WithEmptyChildren(int extra)
        {
            byte[] one = OneObject();
            byte[] body = new byte[one.Length + 2 * extra];
            Buffer.BlockCopy(one, 0, body, 0, one.Length);
            for (int i = 0; i < extra; i++)
            {
                body[one.Length + 2 * i] = 0x12;   // field 2 (ChildParts), length-delimited
                body[one.Length + 2 * i + 1] = 0;  // empty
            }
            return body;
        }

        [Test]
        public void AFloodOfEmptyChildEntriesIsRefusedWithoutBuildingThem()
        {
            byte[] body = WithEmptyChildren(300_000);   // 600 KB; the part bound is 256
            Serializer serializer = new Serializer();
            Assert.Throws<InvalidDataException>(() => serializer.DeserializeGroupFromBytes(body, 2));   // warm up (JIT, protobuf-net's model) before the allocation is measured

            long before = GC.GetAllocatedBytesForCurrentThread();
            Assert.Throws<InvalidDataException>(() => serializer.DeserializeGroupFromBytes(body, RemoteObjectRules.MaxParts));
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.That(allocated, Is.LessThan(2_000_000), "the bound is taken before the children are built: 300,000 of them would be tens of megabytes");
        }

        [Test]
        public void AnObjectAtTheBoundIsStillRead()
        {
            SceneObjectGroup group = new Serializer().DeserializeGroupFromBytes(OneObject(), RemoteObjectRules.MaxParts);

            Assert.That(group.GetParts().Count, Is.EqualTo(1));
        }

        [Test]
        public void OneChildOverTheBoundIsRefused()
        {
            Serializer serializer = new Serializer();
            SceneObjectGroup group = serializer.DeserializeGroupFromBytes(OneObject(), 1);   // exactly the bound: one part
            Assert.That(group, Is.Not.Null);

            Assert.Throws<InvalidDataException>(() => serializer.DeserializeGroupFromBytes(WithEmptyChildren(1), 1), "a root and one child is two parts");
        }

        [Test]
        public void ABodyThatIsNotAnObjectIsRefusedNotCrashed()
        {
            Serializer serializer = new Serializer();

            Assert.Throws<InvalidDataException>(() => serializer.DeserializeGroupFromBytes(Array.Empty<byte>(), RemoteObjectRules.MaxParts), "no parts at all");
            Assert.That(() => serializer.DeserializeGroupFromBytes(new byte[] { 0x12, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F }, RemoteObjectRules.MaxParts), Throws.Exception, "a length that runs past the end");
        }
    }
}
