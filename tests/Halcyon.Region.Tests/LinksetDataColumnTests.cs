using System;
using System.Linq;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The mapping between a group's linkset data and the <c>prims.LinksetData</c> column (handoff brief 105 batch S2-1, ADR scripting/0003 point 10), as far as it can be tested without MySQL: the
    /// column is in the insert's column list, its values block and its update list, last in each; the root's row carries the bytes and every other row is NULL; a stale value on a child's row is
    /// ignored; a NULL or a value that fails a check is an empty store; and a statement is closed when the stores it carries reach 8 MiB. The real store and load, the batch split and the upgrade
    /// are the controller's (the integration tests).
    /// </summary>
    [TestFixture]
    public class LinksetDataColumnTests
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
        public void TheColumnIsLastInTheInsertTheValuesBlockAndTheUpdateList()
        {
            string columns = MySQLDataStore.PrimInsertPrefix.Substring(MySQLDataStore.PrimInsertPrefix.IndexOf('(') + 1);
            columns = columns.Substring(0, columns.IndexOf(')'));
            string[] names = columns.Split(',').Select(c => c.Trim()).ToArray();
            string block = MySQLDataStore.PrimValuesBlock(3).ToString();
            int placeholders = block.Count(c => c == '?');

            Assert.That(names.TakeLast(6).First(), Is.EqualTo("LinksetData"), "followed by the two columns of the rez origin (RezOriginColumnTests) and the three of damage and health (PrimDamageColumnTests)");
            Assert.That(placeholders, Is.EqualTo(names.Length), "one placeholder for each column");
            Assert.That(block.TrimEnd(), Does.Contain("?LinksetData3, ?RezzerKey3, ?StartString3, "), "numbered like the others");
            Assert.That(MySQLDataStore.PrimUpsertSuffix, Does.Contain("LinksetData=VALUES(LinksetData), RezzerKey=VALUES(RezzerKey)"));
            Assert.That(names.Distinct().Count(), Is.EqualTo(names.Length));
        }

        [Test]
        public void OnlyTheRootsRowCarriesTheStore()
        {
            SceneObjectGroup group = Group(3);
            group.LinksetData.Write("k", "v", out _);
            byte[] store = group.LinksetData.ToBytes();

            Assert.That(LinksetDataColumn.ValueFor(group, group.RootPart), Is.EqualTo(store));
            foreach (SceneObjectPart child in group.GetParts().Where(p => p != group.RootPart))
                Assert.That(LinksetDataColumn.ValueFor(group, child), Is.Null, "every other row is NULL");
        }

        [Test]
        public void AnObjectWithoutAStoreWritesNullOnEveryRow()
        {
            SceneObjectGroup group = Group(2);

            foreach (SceneObjectPart part in group.GetParts())
                Assert.That(LinksetDataColumn.ValueFor(group, part), Is.Null);
        }

        [Test]
        public void ALoadInstallsTheRootsValueAndNullOrNothingIsAnEmptyStore()
        {
            SceneObjectGroup source = Group(1);
            source.LinksetData.Write("k", "v", out _);
            SceneObjectGroup loaded = Group(1);

            LinksetDataColumn.Restore(loaded, source.LinksetData.ToBytes());
            Assert.That(loaded.LinksetData.Read("k"), Is.EqualTo("v"));

            LinksetDataColumn.Restore(loaded, DBNull.Value);
            Assert.That(loaded.LinksetData.IsEmpty, Is.True);
            LinksetDataColumn.Restore(loaded, null);
            Assert.That(loaded.LinksetData.IsEmpty, Is.True);
        }

        [Test]
        public void AValueThatFailsACheckLoadsAsAnEmptyStore()
        {
            SceneObjectGroup loaded = Group(1);

            LinksetDataColumn.Restore(loaded, new byte[] { 9, 9, 9 });

            Assert.That(loaded.LinksetData.IsEmpty, Is.True);
        }

        [Test]
        public void ARowThatIsNotTheRootsIsIgnoredOnLoad()
        {
            SceneObjectGroup group = Group(2);
            SceneObjectPart child = group.GetParts().First(p => p != group.RootPart);

            Assert.That(LinksetDataColumn.IsRootRow(child.UUID, group.UUID), Is.False, "a stale value on a row that was a root under another build");
            Assert.That(LinksetDataColumn.IsRootRow(group.RootPart.UUID, group.UUID), Is.True);
        }

        [Test]
        public void ADatabaseWithoutTheColumnIsRefusedWithOneClearMessageThatNamesTheRemedy()
        {
            // a local database that ran the unreleased region upgrade 4 before the column was added to it (AGENTS.md rule 16): the region says so at start and does not fail later in the driver's words
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => LinksetDataColumn.RequirePresent(0));

            Assert.That(e.Message, Does.Contain("prims.LinksetData").And.Contain("region database").And.Contain("hc-database"), "what is missing and what to do");
            Assert.That(e.Message, Does.Contain("developing.md"));
            Assert.That(e.Message, Does.Not.Contain("MySql").And.Not.Contain("IndexOutOfRange").And.Not.Contain("   at "), "no driver text, no stack");
            Assert.That(e.InnerException, Is.Null);
            Assert.DoesNotThrow(() => LinksetDataColumn.RequirePresent(1));
        }

        [Test]
        public void TheCheckAsksTheDatabaseForTheColumnOfPrimsOnce()
        {
            Assert.That(LinksetDataColumn.PresenceQuery, Does.Contain("information_schema.columns").And.Contain("table_schema = DATABASE()").And.Contain("table_name = 'prims'").And.Contain("column_name = 'LinksetData'"));
        }

        [Test]
        public void AStatementIsClosedAtOneHundredTwentyNinePrimsOrEightMebibytesOfStores()
        {
            Assert.That(LinksetDataColumn.MaxStoreBytesPerStatement, Is.EqualTo(8 * 1024 * 1024));
            Assert.That(LinksetDataColumn.StatementIsFull(primsInStatement: 128, storeBytes: 0), Is.False);
            Assert.That(LinksetDataColumn.StatementIsFull(primsInStatement: 129, storeBytes: 0), Is.True, "as before: 129 prims");
            Assert.That(LinksetDataColumn.StatementIsFull(primsInStatement: 2, storeBytes: 8 * 1024 * 1024 - 1), Is.False);
            Assert.That(LinksetDataColumn.StatementIsFull(primsInStatement: 2, storeBytes: 8 * 1024 * 1024), Is.True, "so 128 full stores never make one statement of 32 MiB");
        }
    }
}
