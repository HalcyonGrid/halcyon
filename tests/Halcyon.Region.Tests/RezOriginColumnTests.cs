using System;
using System.Linq;
using System.Text;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The mapping between a group's rez origin (the rezzer's key and the start string, handoff brief 105 batch S1-4) and the <c>prims.RezzerKey</c> and <c>prims.StartString</c> columns, as far as
    /// it can be tested without MySQL: both columns are in the insert's column list, its values block and its update list, after <c>LinksetData</c>; the root's row carries the values and every other
    /// row is NULL; a stale value on a child's row is ignored; a NULL or a value that fails a check is no origin. The real store and load and the upgrade are the controller's (the integration tests).
    /// </summary>
    [TestFixture]
    public class RezOriginColumnTests
    {
        private static SceneObjectGroup Group(int parts)
        {
            SceneObjectPart root = new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), new Vector3(10, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = "root" };
            SceneObjectGroup group = new SceneObjectGroup(root);
            for (int i = 1; i < parts; i++)
                group.AddPart(new SceneObjectPart(root.OwnerID, PrimitiveBaseShape.CreateBox(), new Vector3(11, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = "child" + i });
            return group;
        }

        [Test]
        public void TheColumnsAreLastInTheInsertTheValuesBlockAndTheUpdateListAfterLinksetData()
        {
            string columns = MySQLDataStore.PrimInsertPrefix.Substring(MySQLDataStore.PrimInsertPrefix.IndexOf('(') + 1);
            columns = columns.Substring(0, columns.IndexOf(')'));
            string[] names = columns.Split(',').Select(c => c.Trim()).ToArray();
            string block = MySQLDataStore.PrimValuesBlock(3).ToString();
            int placeholders = block.Count(c => c == '?');

            Assert.That(names.TakeLast(6).Take(3), Is.EqualTo(new[] { "LinksetData", "RezzerKey", "StartString" }), "followed by the three columns of damage and health (PrimDamageColumnTests)");
            Assert.That(placeholders, Is.EqualTo(names.Length), "one placeholder for each column");
            Assert.That(block.TrimEnd(), Does.Contain("?LinksetData3, ?RezzerKey3, ?StartString3, "), "numbered like the others");
            Assert.That(MySQLDataStore.PrimUpsertSuffix, Does.Contain("RezzerKey=VALUES(RezzerKey), StartString=VALUES(StartString)"));
            Assert.That(names.Distinct().Count(), Is.EqualTo(names.Length));
        }

        [Test]
        public void OnlyTheRootsRowCarriesTheOrigin()
        {
            SceneObjectGroup group = Group(3);
            UUID rezzer = UUID.Random();
            group.SetRezOrigin(rezzer, "start \U0001F600");

            Assert.That(RezOriginColumns.RezzerValueFor(group, group.RootPart), Is.EqualTo(rezzer.GetBytes()).And.Length.EqualTo(16));
            Assert.That(RezOriginColumns.StartStringValueFor(group, group.RootPart), Is.EqualTo(Encoding.UTF8.GetBytes("start \U0001F600")));
            foreach (SceneObjectPart child in group.GetParts().Where(p => p != group.RootPart))
            {
                Assert.That(RezOriginColumns.RezzerValueFor(group, child), Is.Null, "every other row is NULL");
                Assert.That(RezOriginColumns.StartStringValueFor(group, child), Is.Null);
            }
        }

        [Test]
        public void AnObjectWithNoOriginWritesNullOnEveryRow()
        {
            SceneObjectGroup group = Group(2);

            foreach (SceneObjectPart part in group.GetParts())
            {
                Assert.That(RezOriginColumns.RezzerValueFor(group, part), Is.Null);
                Assert.That(RezOriginColumns.StartStringValueFor(group, part), Is.Null);
            }
        }

        [Test]
        public void ALoadInstallsTheRootsValuesAndNullOrNothingIsNone()
        {
            SceneObjectGroup source = Group(1);
            UUID rezzer = UUID.Random();
            source.SetRezOrigin(rezzer, "k");
            SceneObjectGroup loaded = Group(1);

            RezOriginColumns.Restore(loaded, RezOriginColumns.RezzerValueFor(source, source.RootPart), RezOriginColumns.StartStringValueFor(source, source.RootPart));
            Assert.That(loaded.RezzerId, Is.EqualTo(rezzer));
            Assert.That(loaded.StartString, Is.EqualTo("k"));

            RezOriginColumns.Restore(loaded, DBNull.Value, DBNull.Value);
            Assert.That(loaded.RezzerId, Is.EqualTo(UUID.Zero));
            Assert.That(loaded.StartString, Is.EqualTo(string.Empty));
            loaded.SetRezOrigin(rezzer, "k");
            RezOriginColumns.Restore(loaded, null, null);
            Assert.That(loaded.RezzerId, Is.EqualTo(UUID.Zero));
            Assert.That(loaded.StartString, Is.EqualTo(string.Empty));
        }

        [Test]
        public void AValueThatFailsACheckIsDroppedAloneAndAZeroKeyIsNoKey()
        {
            SceneObjectGroup loaded = Group(1);
            UUID rezzer = UUID.Random();

            RezOriginColumns.Restore(loaded, new byte[15], Encoding.UTF8.GetBytes("ok"));
            Assert.That(loaded.RezzerId, Is.EqualTo(UUID.Zero), "a key is 16 bytes");
            Assert.That(loaded.StartString, Is.EqualTo("ok"));

            RezOriginColumns.Restore(loaded, rezzer.GetBytes(), new byte[1025]);
            Assert.That(loaded.RezzerId, Is.EqualTo(rezzer));
            Assert.That(loaded.StartString, Is.EqualTo(string.Empty), "1025 bytes is over the limit");

            RezOriginColumns.Restore(loaded, rezzer.GetBytes(), new byte[] { 0xFF, 0xFE });
            Assert.That(loaded.StartString, Is.EqualTo(string.Empty), "not UTF-8");

            RezOriginColumns.Restore(loaded, new byte[16], new byte[0]);
            Assert.That(loaded.RezzerId, Is.EqualTo(UUID.Zero));

            RezOriginColumns.Restore(loaded, "not bytes", 12345);
            Assert.That(loaded.RezzerId, Is.EqualTo(UUID.Zero), "a value of another type is no value");
        }

        [Test]
        public void ADatabaseWithoutTheColumnsIsRefusedWithOneClearMessageThatNamesTheRemedy()
        {
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => RezOriginColumns.RequirePresent(1));

            Assert.That(e.Message, Does.Contain("prims.RezzerKey").And.Contain("prims.StartString").And.Contain("hc-database"));
            Assert.That(e.Message, Does.Contain("developing.md"));
            Assert.That(e.Message, Does.Not.Contain("MySql").And.Not.Contain("   at "), "no driver text, no stack");
            Assert.Throws<InvalidOperationException>(() => RezOriginColumns.RequirePresent(0));
            Assert.DoesNotThrow(() => RezOriginColumns.RequirePresent(2));
        }

        [Test]
        public void ThePresenceQueryAsksTheInformationSchemaForBothColumns()
        {
            Assert.That(RezOriginColumns.PresenceQuery, Does.Contain("information_schema.columns").And.Contain("table_name = 'prims'").And.Contain("'RezzerKey'").And.Contain("'StartString'"));
        }
    }
}
