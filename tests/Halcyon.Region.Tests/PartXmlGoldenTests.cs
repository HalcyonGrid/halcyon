using System;
using System.IO;
using System.Linq;
using System.Text;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The object XML of a prim with none of the 10.1 additions, recorded on the 10.0 line's code before damage and health were added to a prim (handoff brief 123 item B6 stage 1, ADR 0047 point 3): a later
    /// build writes these very bytes for such a prim, in both forms. To record again, on purpose only: <c>HALCYON_GOLDEN_RECORD=1</c>, then read <c>git diff</c> of the fixture.
    /// </summary>
    [TestFixture]
    public class PartXmlGoldenTests
    {
        private static readonly UUID RootId = new UUID("11111111-2222-3333-4444-555555555555");
        private static readonly UUID ChildId = new UUID("66666666-7777-8888-9999-aaaaaaaaaaaa");
        private static readonly UUID OwnerId = new UUID("0a0b0c0d-0e0f-1011-1213-141516171819");

        private static SceneObjectGroup Group()
        {
            SceneObjectPart root = new SceneObjectPart(OwnerId, PrimitiveBaseShape.CreateBox(), new Vector3(100f, 128f, 25f), Quaternion.Identity, Vector3.Zero, false)
            {
                Name = "Root", Description = "the root", UUID = RootId, OwnerID = OwnerId, CreatorID = OwnerId, CreationDate = 1700000000, LocalId = 1,
            };
            SceneObjectGroup group = new SceneObjectGroup(root);
            SceneObjectPart child = new SceneObjectPart(OwnerId, PrimitiveBaseShape.CreateBox(), new Vector3(101f, 128f, 25f), Quaternion.Identity, Vector3.Zero, false)
            {
                Name = "Child", UUID = ChildId, OwnerID = OwnerId, CreatorID = OwnerId, CreationDate = 1700000001, LocalId = 2,
            };
            group.AddPart(child);
            return group;
        }

        private static string FixturePath(string name)
        {
            DirectoryInfo dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Halcyon.slnx")))
                dir = dir.Parent;
            Assert.That(dir, Is.Not.Null, "Halcyon.slnx not found above the test directory");
            return Path.Combine(dir.FullName, "tests", "Halcyon.Region.Tests", "Fixtures", "StoredForms", name);
        }

        private static void Check(string name, string actual)
        {
            string path = FixturePath(name);
            if (Environment.GetEnvironmentVariable("HALCYON_GOLDEN_RECORD") == "1")
                File.WriteAllText(path, actual, new UTF8Encoding(false));

            Assert.That(File.Exists(path), Is.True, "the fixture " + name + " is recorded");
            Assert.That(actual, Is.EqualTo(File.ReadAllText(path, Encoding.UTF8)), name + ": a prim with none of the additions is written as it always was");
        }

        [Test]
        public void TheOriginalXmlOfAPrimWithNoDamageOrHealthIsWhatItAlwaysWas()
        {
            Check("object-original.xml", SceneObjectSerializer.ToOriginalXmlFormat(Group(), false));
        }

        [Test]
        public void TheXml2OfAPrimWithNoDamageOrHealthIsWhatItAlwaysWas()
        {
            Check("object-xml2.xml", SceneObjectSerializer.ToXml2Format(Group(), false));
        }
    }
}
